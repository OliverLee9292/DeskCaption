import hashlib
import json
import struct
from pathlib import Path

import pytest

from deskcaption_server import releases
from deskcaption_server.config import Config, ConfigError
from deskcaption_server.invites import Invites, decode
from deskcaption_server.releases import file_version, make_client, publish, published


def program(*version: int, signed: bool = False, resources: bool = True) -> bytes:
    """The smallest file with the headers of a Windows program and a version."""
    info = struct.pack("<IIHHHH", 0xFEEF04BD, 0x10000, version[1], version[0], version[3], version[2])
    fixed = "VS_VERSION_INFO".encode("utf-16-le") + bytes(4) + info if resources else b""
    optional = bytearray(240)
    optional[:2] = b"\x0b\x02"
    if signed:
        struct.pack_into("<II", optional, 112 + 4 * 8, 1000, 500)
    header = b"MZ" + bytes(58) + struct.pack("<I", 64) + b"PE\0\0"
    header += struct.pack("<HHIIIHH", 0x8664, 2, 0, 0, 0, len(optional), 0) + optional
    at = len(header) + 80
    sections = struct.pack("<8sIIII16x", b".text", 0, 0, 0, at) + struct.pack("<8sIIII16x", b".rsrc", 0, 0, len(fixed), at)
    return header + sections + fixed


def file(config: Config) -> Path:
    release = published(config)
    assert release
    return release.exe


@pytest.fixture
def exe(tmp_path: Path) -> Path:
    path = tmp_path / "build" / "DeskCaption.exe"
    path.parent.mkdir()
    path.write_bytes(program(2, 0, 0, 0))
    return path


@pytest.mark.parametrize(("version", "text"), [((2, 0, 0, 0), "2.0.0"), ((1, 0, 11, 5), "1.0.11.5"), ((0, 0, 0, 0), "")])
def test_the_version_is_read_from_the_program(version: tuple[int, ...], text: str) -> None:
    assert file_version(program(*version)) == text


def test_publishing_adds_the_connection_for_1_x_apps(config: Config, exe: Path) -> None:
    assert publish(config, exe).startswith("published version 2.0.0")
    data = file(config).read_bytes()
    assert data.startswith(exe.read_bytes())
    line = data[len(exe.read_bytes()) :]
    assert line[:1] == line[-1:] == b"\n"
    code = decode(line.decode())
    assert code and (code["t"], code["h"]) == ("shared", "127.0.0.1")
    sha256 = hashlib.sha256(data).hexdigest().upper()
    assert json.loads((config.release / "version.json").read_text()) == {
        "version": "2.0.0",
        "sha256": sha256,
        "file": f"DeskCaption-{sha256[:16].lower()}.exe",
    }

    publish(config, file(config))  # again, for instance after signing it
    assert file(config).read_bytes() == data
    publish(config.save(token="new"), file(config))
    renewed = file(config).read_bytes()
    assert renewed.count(b"DESKCAPTION1-") == 1 and renewed != data
    assert len(list(config.release.glob("*.exe"))) == 1  # the old ones are gone


def test_publishing_without_the_connection(config: Config, exe: Path) -> None:
    publish(config, exe)
    assert b"DESKCAPTION1-" in file(config).read_bytes()
    publish(config, file(config), with_invite=False)  # a file that already has it
    assert file(config).read_bytes() == exe.read_bytes()
    publish(config, exe)
    publish(config.save(token=""), file(config))
    assert file(config).read_bytes() == exe.read_bytes()


def test_the_shared_token_never_leaves_unnoticed(config: Config, exe: Path, tmp_path: Path) -> None:
    """Signed after it was published, the file carries the token where it cannot be cut out."""
    publish(config, exe)
    signed = tmp_path / "signed.exe"
    signed.write_bytes(file(config).read_bytes() + b"signature")
    publish(config, signed)
    assert file(config).read_bytes() == signed.read_bytes()
    with pytest.raises(ConfigError, match="original build"):
        make_client(config, tmp_path / "Sales")
    with pytest.raises(ConfigError, match="original build"):
        publish(config, signed, with_invite=False)
    with pytest.raises(ConfigError, match="original build"):
        publish(config.save(token="new"), signed)
    assert not (tmp_path / "Sales").exists() and not Invites(config.data).list()
    make_client(config, tmp_path / "Sales", exe)


def test_an_older_version_is_reported(config: Config, exe: Path) -> None:
    assert "not newer" not in publish(config, exe, "2.0.9")
    assert "not newer" not in publish(config, exe, "2.0.9")
    assert "not newer" not in publish(config, exe, "2.0.10")
    exe.write_bytes(program(2, 0, 0, 0))
    exe.write_bytes(exe.read_bytes() + b"another build")
    assert "not newer than 2.0.10" in publish(config, exe, "2.0.9")


def test_a_release_of_1_x_is_still_served(config: Config) -> None:
    config.release.mkdir()
    (config.release / "version.json").write_text('{"version": "1.0.11", "sha256": "AB"}')
    assert file(config).name == "DeskCaption.exe"
    (config.release / "version.json").write_text('{"version": "1.0.11", "sha256": "AB", "file": "../config.json"}')
    assert file(config).parent == config.release
    (config.release / "version.json").write_text("[]")
    assert published(config) is None


def test_a_signed_program_is_reported(config: Config, exe: Path) -> None:
    exe.write_bytes(program(2, 0, 0, 0, signed=True))
    assert "signature" in publish(config, exe)
    assert "signature" not in publish(config, exe, with_invite=False)


def test_publishing_something_else_is_refused(config: Config, exe: Path, tmp_path: Path) -> None:
    for content in (b"", b"MZ", b"PK" + bytes(100), b"MZ" + bytes(100)):
        exe.write_bytes(content)
        with pytest.raises(ConfigError, match="not a Windows program"):
            publish(config, exe)
    with pytest.raises(ConfigError, match="cannot read"):
        publish(config, tmp_path / "missing.exe")
    exe.write_bytes(program(0, 0, 0, 0, resources=False))
    with pytest.raises(ConfigError, match="--version"):
        publish(config, exe)
    assert "2.1.0" in publish(config, exe, "2.1.0")


def test_a_folder_to_hand_out(config: Config, exe: Path, tmp_path: Path) -> None:
    folder = tmp_path / "Sales"
    with pytest.raises(ConfigError, match="publish an app first"):
        make_client(config, folder)
    publish(config, exe)
    assert '"Sales"' in make_client(config, folder)
    assert (folder / "DeskCaption.exe").read_bytes() == exe.read_bytes()  # without the shared token
    code = decode((folder / "DeskCaption.invite").read_text())
    assert code and Invites(config.data).check(code["t"])
    with pytest.raises(ConfigError, match="already holds"):
        make_client(config, folder)
    make_client(config, tmp_path / "x", exe, "Kim")
    assert [i.name for i in Invites(config.data).list()] == ["Sales", "Kim"]


def test_a_folder_that_cannot_be_written_leaves_no_invite(config: Config, exe: Path, tmp_path: Path) -> None:
    (tmp_path / "file").touch()
    with pytest.raises(OSError):
        make_client(config, tmp_path / "file", exe)
    with pytest.raises(OSError):
        make_client(config, tmp_path / "file" / "Team", exe)
    assert not Invites(config.data).list()


def test_an_invite_that_could_not_be_saved_is_revoked(config: Config, exe: Path, tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> None:
    def full(*_: object, **__: object) -> None:
        raise OSError(28, "No space left on device")

    monkeypatch.setattr(Path, "write_text", full)
    with pytest.raises(OSError, match="No space"):
        make_client(config, tmp_path / "Team", exe)
    assert not Invites(config.data).list()


def test_no_invite_before_setup(tmp_path: Path) -> None:
    with pytest.raises(ConfigError, match="setup"):
        releases.new_invite(Config(path=tmp_path / "config.json"))
