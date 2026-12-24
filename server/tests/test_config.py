import json
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from typing import Any

import pytest

from deskcaption_server import certificates, config
from deskcaption_server.config import Config, ConfigError
from deskcaption_server.invites import SHARED, Invites, decode, encode

# config.json as version 1.x wrote it
OLD = {
    "host_ip": "192.168.0.10",
    "port": 18443,
    "llm_port": 18190,
    "token": "shared",
    "max_sessions": 8,
    "whisper_model": "models/whisper-large-v3-turbo",
    "speech_device": "cuda",
    "llama_server": "C:/llama/llama-server.exe",
    "llama_dll_dir": "C:/llama/dlls",
    "llm_device": "CUDA0",
    "llm_model": "models/gemma-4-E4B-it-Q4_K_M.gguf",
    "target_language": "Korean",
    "target_language_code": "ko",
    "pause_sec": 0.6,
    "max_utt_sec": 12,
    "interim_sec": 1.0,
    "merge_window_sec": 4.0,
    "idle_unload_sec": 600,
    "translation_style": "Use polite formal style (합니다체).",
    "an_old_setting": [1, 2],
}


def written(folder: Path, content: Any) -> Path:
    path = folder / "config.json"
    path.write_text(content if isinstance(content, str) else json.dumps(content), encoding="utf-8")
    return path


def test_the_settings_of_1_x_keep_working(tmp_path: Path) -> None:
    c = config.load(written(tmp_path, OLD))
    assert (c.host_ip, c.token, c.llm_port, c.max_utt_sec) == ("192.168.0.10", "shared", 18190, 12.0)
    assert (c.language.code, c.language.name, c.language.style) == ("ko", "Korean", OLD["translation_style"])
    saved = config.load(c.save(llama_dll_dir=None, port=18444).path)
    assert saved.port == 18444
    assert json.loads(saved.path.read_text(encoding="utf-8")) == {**{k: v for k, v in OLD.items() if k != "llama_dll_dir"}, "port": 18444}


def test_defaults_and_a_byte_order_mark(tmp_path: Path) -> None:
    c = config.load(written(tmp_path, '\ufeff{"target_language_code": "ja"}'))
    assert c.language.style == "Use polite style (です/ます)."
    assert (c.port, c.bind, c.pause_sec) == (18443, "0.0.0.0", 0.6)


def test_a_language_that_is_not_in_the_list_needs_a_name(tmp_path: Path) -> None:
    with pytest.raises(ConfigError, match="target_language"):
        config.load(written(tmp_path, {"target_language_code": "fi"}))
    assert config.load(written(tmp_path, {"target_language_code": "fi", "target_language": "Finnish"})).language.name == "Finnish"


@pytest.mark.parametrize(
    ("content", "problem"),
    [
        ("{", "cannot be read"),
        ("[]", "one JSON object"),
        ({"port": "18443"}, "port must be a number"),
        ({"port": 0}, "port numbers"),
        ({"port": True}, "must be a number"),
        ({"max_sessions": 1.5}, "must be a number"),
        ({"token": 5}, "token must be a text"),
        ({"host_ip": "192.168.0"}, "host_ip"),
        ({"host_ip": "a b"}, "host_ip"),
        ({"speech_device": "gpu"}, "cuda or cpu"),
        ({"max_sessions": 0}, "at least 1"),
        ({"max_utt_sec": 60}, "2 to 28"),
        ({"interim_sec": -1}, "negative"),
    ],
)
def test_mistakes_are_named(tmp_path: Path, content: Any, problem: str) -> None:
    with pytest.raises(ConfigError, match=problem):
        config.load(written(tmp_path, content))


def test_a_missing_file_says_what_to_do(tmp_path: Path) -> None:
    with pytest.raises(ConfigError, match="deskcaption-server setup"):
        config.load(tmp_path / "config.json")


def test_folders(tmp_path: Path) -> None:
    assert Config(path=tmp_path / "server" / "config.json").root == tmp_path
    c = Config(path=tmp_path / "config.json", log_dir="my logs")
    assert c.resolve("models/x") == tmp_path / "models" / "x"
    assert c.logs == tmp_path / "my logs"
    assert c.speech_model == str(tmp_path / "models/whisper-large-v3-turbo")
    assert Config(path=c.path, whisper_model="small").speech_model == "small"
    assert Config(path=c.path, host_ip="fd00::1").address == "[fd00::1]:18443"


def test_where_the_settings_are(monkeypatch: pytest.MonkeyPatch, tmp_path: Path) -> None:
    assert config.default_path().parts[-2:] == ("server", "config.json")
    monkeypatch.setenv("DESKCAPTION_CONFIG", str(tmp_path / "x.json"))
    assert config.default_path() == (tmp_path / "x.json").resolve()
    monkeypatch.delenv("DESKCAPTION_CONFIG")
    monkeypatch.setattr(config, "__file__", str(tmp_path / "site-packages" / "deskcaption_server" / "config.py"))
    with pytest.raises(ConfigError, match="DESKCAPTION_CONFIG"):
        config.default_path()


# ---------------- certificate ----------------


@pytest.mark.parametrize(("host", "other"), [("192.168.0.10", "192.168.0.11"), ("caption.example", "example"), ("fd00::1", "fd00::2")])
def test_a_certificate_names_the_address(tmp_path: Path, host: str, other: str) -> None:
    c = Config(path=tmp_path / "config.json")
    certificates.create(host, c.certificate, c.key)
    first = certificates.fingerprint(c.certificate)
    assert (c.certificate.parent / "fingerprint.txt").read_text() == first
    assert len(first) == 64 and first == first.upper()
    assert certificates.names_host(c.certificate, host) and certificates.names_host(c.certificate, "127.0.0.1")
    assert not certificates.names_host(c.certificate, other)
    assert certificates.days_left(c.certificate) > 3600
    certificates.create(host, c.certificate, c.key)
    assert certificates.fingerprint(c.certificate) != first


def test_a_certificate_that_cannot_be_used_is_explained(tmp_path: Path) -> None:
    c = Config(path=tmp_path / "config.json")
    assert certificates.problem(c.certificate, c.key) == certificates.MISSING
    with pytest.raises(ConfigError, match="setup"):
        certificates.fingerprint(c.certificate)
    certificates.create("127.0.0.1", c.certificate, c.key)
    assert certificates.problem(c.certificate, c.key) == ""
    right, key = c.certificate.read_bytes(), c.key.read_bytes()
    certificates.create("127.0.0.1", c.certificate, c.key)
    c.key.write_bytes(key)
    assert "does not belong" in certificates.problem(c.certificate, c.key)
    c.key.write_text("garbage")
    assert "server.key is damaged" in certificates.problem(c.certificate, c.key)
    for damage in (b"", right[:200]):
        c.certificate.write_bytes(damage)
        assert "server.crt is damaged" in certificates.problem(c.certificate, c.key)
        with pytest.raises(ConfigError, match="--new-certificate"):
            certificates.fingerprint(c.certificate)
    c.certificate.unlink()
    c.certificate.mkdir()
    assert "cannot be read" in certificates.problem(c.certificate, c.key)
    with pytest.raises(ConfigError, match="cannot be read"):
        certificates.fingerprint(c.certificate)
    c.certificate.rmdir()
    c.certificate.write_bytes(right)
    c.key.unlink()
    c.key.mkdir()
    assert "server.key cannot be read" in certificates.problem(c.certificate, c.key)


# ---------------- invites ----------------


def test_an_invite_code_carries_the_connection() -> None:
    c = Config(path=Path("config.json"), host_ip="192.168.0.10", server_name="연구팀")
    code = encode(c, "secret", "AB" * 32)
    assert code.startswith("DESKCAPTION1-")
    assert decode(f"Paste this: {code[:30]}\r\n {code[30:]} \u200b") == {
        "h": "192.168.0.10",
        "p": 18443,
        "t": "secret",
        "c": "AB" * 32,
        "n": "연구팀",
    }
    for around in ("Hi {} Best regards", "a-1 {}\r\n12345678 -abcdef01", "DESKCAPTION1-old {} DESKCAPTION1-", "{}한글"):
        assert (decode(around.format(code)) or {}).get("t") == "secret"
    assert decode(code[:-1] + ("0" if code[-1] != "0" else "1")) is None
    assert decode("nothing") is None
    c.server_name = ""
    assert "n" not in (decode(encode(c, "secret", "AB" * 32)) or {"n": 1})


def test_the_code_is_the_one_the_app_reads() -> None:
    """Made by the app's own InviteCode.Encode, so both sides must change together."""
    c = Config(path=Path("config.json"), host_ip="192.168.0.10", server_name="Research team")
    assert encode(c, "token-1", "0123456789ABCDEF" * 4) == APP_CODE


APP_CODE = (
    "DESKCAPTION1-eyJoIjoiMTkyLjE2OC4wLjEwIiwicCI6MTg0NDMsInQiOiJ0b2tlbi0xIiwiYyI6IjAxMjM0NTY3ODlBQkNERUYwMTIzNDU2Nzg5"
    "QUJDREVGMDEyMzQ1Njc4OUFCQ0RFRjAxMjM0NTY3ODlBQkNERUYiLCJuIjoiUmVzZWFyY2ggdGVhbSJ9-e0c87477"
)


def test_tokens_are_stored_as_hashes_and_can_be_revoked(tmp_path: Path) -> None:
    server, command = Invites(tmp_path, "shared"), Invites(tmp_path, "shared")
    name, token = command.create("  Kim   Lee ")
    assert name == "Kim Lee"
    assert len(token) >= 43  # 256 bits
    assert token not in (tmp_path / "invites.json").read_text(encoding="utf-8")
    assert server.check(token) is None
    server.reload()
    key = server.check(token)
    assert key and server.name(key) == "Kim Lee"
    assert server.name(server.check("shared") or "") == SHARED
    assert server.name("?") == "?"
    server.seen(key)
    assert [bool(i.seen) for i in Invites(tmp_path, "shared").list()] == [False, True]
    assert command.revoke("Kim Lee") and not command.revoke("Kim Lee")
    server.reload()
    assert not server.allows(key)
    (tmp_path / "invites.json").unlink()
    server.reload()
    assert [i.name for i in server.list()] == [SHARED]


def test_names_of_invites(tmp_path: Path) -> None:
    invites = Invites(tmp_path)
    assert [invites.create()[0] for _ in range(2)] == ["invite 1", "invite 2"]
    for taken in ("invite 1", SHARED):
        with pytest.raises(ConfigError, match="already"):
            invites.create(taken)


def test_commands_at_the_same_time_lose_nothing(tmp_path: Path) -> None:
    def work(i: int) -> str:
        invites = Invites(tmp_path)
        if i == 0:
            assert invites.revoke("old")
        return invites.create(f"p{i}")[1]

    Invites(tmp_path).create("old")
    with ThreadPoolExecutor(8) as pool:
        tokens = list(pool.map(work, range(8)))
    now = Invites(tmp_path)
    assert all(map(now.check, tokens))
    assert sorted(i.name for i in now.list()) == [f"p{i}" for i in range(8)]


def test_a_command_uses_the_newest_list(tmp_path: Path) -> None:
    first, second = Invites(tmp_path), Invites(tmp_path)
    first.create("Kim")
    with pytest.raises(ConfigError, match="already"):
        second.create("Kim")


def test_damaged_lists(tmp_path: Path) -> None:
    (tmp_path / "last_seen.json").write_text("[")
    (tmp_path / "invites.json").write_text("{}")
    with pytest.raises(ConfigError, match="damaged"):
        Invites(tmp_path)
    (tmp_path / "invites.json").unlink()
    invites = Invites(tmp_path, "shared")
    assert invites.list()[0].seen == ""
    (tmp_path / "last_seen.json").unlink()
    (tmp_path / "last_seen.json").mkdir()
    invites.seen(invites.check("shared") or "")  # cannot be written; not a reason to stop
