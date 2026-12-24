"""The commands, on a PC with nothing installed: downloads and models are stand-ins."""

import json
import re
import socket
import subprocess
import sys
from collections.abc import Callable
from pathlib import Path
from types import SimpleNamespace
from typing import Any

import pytest

from deskcaption_server import catalog, certificates, cli, doctor, hardware, selftest, setup
from deskcaption_server.catalog import File, Package
from deskcaption_server.config import Config, ConfigError, load
from deskcaption_server.downloads import DownloadError
from deskcaption_server.files import OnlyOne, is_locked
from deskcaption_server.hardware import Gpu, Hardware
from deskcaption_server.invites import Invites, decode
from deskcaption_server.languages import LANGUAGES
from deskcaption_server.releases import published
from deskcaption_server.setup import Options
from deskcaption_server.speech import Transcript

from .conftest import FakeEngine, FakeLlama
from .test_config import OLD
from .test_releases import program

CARD = Hardware(Gpu("RTX 5080", (581, 29), 12.0, 16303, 15000), 64, 20, windows=True)
NO_CARD = Hardware(None, 16, 8, windows=True)
YES = Options(host="192.168.0.10", yes=True, test=False)


class FakeDownloader:
    """Every package is one small file that needs no network."""

    folder: Path | None = None

    def __init__(self) -> None:
        self.installed: list[str] = []

    def missing(self, package: Package, root: Path) -> list[File]:
        return [] if (root / package.path).exists() else list(package.files)

    def install(self, package: Package, root: Path) -> None:
        if not (root / package.path).exists():
            self.installed.append(package.id)
            (root / package.path).parent.mkdir(parents=True, exist_ok=True)
            (root / package.path).touch()

    def find(self, file: File) -> Path | None:
        return None


class Desk:
    """Someone who runs setup and answers its questions."""

    def __init__(self, path: Path) -> None:
        self.path, self.downloader = path, FakeDownloader()
        self.answers: dict[str, list[str]] = {}  # to questions that start like this, in order; then only Enter
        self.said: list[str] = []
        self.asked: list[str] = []

    def ask(self, question: str) -> str:
        self.asked.append(question)
        answers = next((answers for start, answers in self.answers.items() if question.startswith(start)), [])
        return answers.pop(0) if answers else ""

    def setup(self, options: Options = YES, hw: Hardware = CARD) -> Config:
        self.said.clear()
        self.asked.clear()
        self.code = setup.setup(self.path, options, self.ask, self.said.append, hw, self.downloader)  # type: ignore[arg-type]
        return load(self.path)

    @property
    def text(self) -> str:
        return "\n".join(self.said)


@pytest.fixture
def desk(tmp_path: Path, monkeypatch: pytest.MonkeyPatch) -> Desk:
    monkeypatch.setattr(setup, "require_space", lambda *_: None)
    monkeypatch.setattr(hardware, "lan_address", lambda: "192.168.0.10")
    monkeypatch.setattr(setup, "windows_language", lambda: "ko")
    sizes = catalog._sizes  # the empty files of FakeDownloader count as complete
    monkeypatch.setattr(catalog, "_sizes", lambda package, root: [(file, size) for file, size in sizes(package, root) if size])
    return Desk(tmp_path / "server" / "config.json")


# ---------------- setup ----------------


def test_a_first_setup_with_a_card(desk: Desk) -> None:
    c = desk.setup(Options(test=False))
    assert [q.split()[0] for q in desk.asked] == ["Address", "Language", "Download"]
    assert desk.downloader.installed == ["turbo", "gemma", "llama-cuda-13.5"]
    assert json.loads(desk.path.read_text(encoding="utf-8")) == {
        "host_ip": "192.168.0.10",
        "target_language_code": "ko",
        "port": 18443,
        "whisper_model": "models/whisper-large-v3-turbo",
        "speech_device": "cuda",
        "llm_model": "models/gemma-4-E4B-it-Q4_K_M.gguf",
        "llama_server": "runtime/llama-b13368-cuda-13.5/llama-server.exe",
        "suggested": "turbo gemma llama-cuda-13.5",
    }
    assert certificates.names_host(c.certificate, "192.168.0.10")
    code = decode(desk.text)
    assert code and Invites(c.data).check(code["t"])
    assert code["c"] == certificates.fingerprint(c.certificate)
    assert "commercial license" in desk.said[0] and "RTX 5080, driver 581.29" in desk.said[1]


def test_the_download_names_the_files_to_double_click(desk: Desk) -> None:
    root = desk.path.parent.parent
    for name in ("install-service.cmd", "invite.cmd"):
        (root / name).touch()
    c = desk.setup(Options(test=False))
    assert "invite.cmd" in desk.text and "install-service.cmd" in desk.text and ".ps1" not in desk.text
    assert not Invites(c.data).list()  # everybody gets one of their own
    desk.setup(Options(port=18444, yes=True, test=False))
    assert "Run install-service.cmd again" in desk.text


def test_answers_are_used(desk: Desk) -> None:
    desk.answers = {"Address": ["caption.example"], "Language": ["JA"]}
    c = desk.setup(Options(test=False))
    assert (c.host_ip, c.target_language_code) == ("caption.example", "ja")


def test_the_questions_say_how_to_answer(desk: Desk) -> None:
    desk.setup(Options(test=False))
    assert "Enter takes the answer in brackets" in desk.text


def test_a_wrong_answer_is_asked_again(desk: Desk) -> None:
    desk.answers = {"Address": ["http://192.168.0.10", "192.168.0", "192.168.0.12"], "Language": ["xx", "yy", "de"]}
    c = desk.setup(Options(test=False))
    assert (c.host_ip, c.target_language_code) == ("192.168.0.12", "de")
    assert '"http://192.168.0.10" is not an address' in desk.text and '"yy" is not in the list' in desk.text


def test_saying_no_changes_nothing(desk: Desk) -> None:
    desk.answers = {"Download": ["n"]}
    with pytest.raises(ConfigError, match="does not exist"):
        desk.setup(Options(test=False))
    assert desk.code == 1
    assert not desk.downloader.installed


def test_a_second_setup_keeps_everything_and_asks_nothing(desk: Desk) -> None:
    first = desk.setup()
    files = {p: p.read_bytes() for p in first.folder.rglob("*") if p.is_file()}
    assert desk.setup(Options(test=False)) == first
    assert not desk.asked
    assert {p: p.read_bytes() for p in first.folder.rglob("*") if p.is_file()} == files
    assert decode(desk.text) is None  # the invite is shown once


def test_changes_by_options(desk: Desk) -> None:
    first = certificates.fingerprint(desk.setup().certificate)
    c = desk.setup(Options(host="192.168.0.11", port=18444, language="de", speech="small", yes=True, test=False))
    assert (c.host_ip, c.port, c.target_language_code, c.whisper_model) == ("192.168.0.11", 18444, "de", "models/whisper-small")
    assert certificates.fingerprint(c.certificate) != first
    assert "new invite code now" in desk.text
    second = certificates.fingerprint(c.certificate)
    c = desk.setup(Options(new_certificate=True, yes=True, test=False))
    assert certificates.fingerprint(c.certificate) != second


def test_without_a_card(desk: Desk) -> None:
    c = desk.setup(hw=NO_CARD)
    assert desk.downloader.installed == ["small", "hy-mt3", "llama-vulkan"]
    assert (c.speech_device, c.llm_device, c.llm_parallel) == ("cpu", "none", 2)
    assert "one or two PCs" in desk.text


def test_a_card_that_does_not_work_can_be_left_out_and_used_later(desk: Desk) -> None:
    desk.setup()
    c = desk.setup(Options(processor=True, yes=True, test=False))
    assert (c.speech_device, c.llm_device, c.whisper_model) == ("cpu", "none", "models/whisper-small")
    assert "as you asked" in desk.text
    assert desk.setup(Options(processor=True, yes=True, test=False)) == c
    c = desk.setup(Options(speech="turbo", translation="gemma", llama="llama-cuda-13.5", yes=True, test=False))
    assert (c.speech_device, c.llm_device, c.llm_parallel) == ("cuda", "", 6)


OLD_DRIVER, SOME_DRIVER, NEW_DRIVER = (
    Hardware(Gpu("RTX 4070", driver, 8.9, 12282, 11000), 64, 20, windows=True) for driver in ((520, 61), (546, 33), (595, 40))
)


@pytest.mark.parametrize(
    ("old", "before", "asked"),
    [
        (OLD_DRIVER, "small hy-mt3 llama-vulkan", ["turbo", "gemma", "llama-cuda-13.5"]),
        (SOME_DRIVER, "turbo gemma llama-vulkan", ["llama-cuda-13.5"]),
    ],
)
def test_after_a_driver_update_setup_offers_what_is_better(desk: Desk, old: Hardware, before: str, asked: list[str]) -> None:
    c = desk.setup(hw=old)
    assert c.raw["suggested"] == before
    assert "run setup again" in desk.text
    desk.downloader.installed.clear()
    desk.answers = {"Change": ["n"]}
    c = desk.setup(Options(test=False), NEW_DRIVER)
    assert not desk.downloader.installed
    command = next(line for line in desk.said if line.startswith("To do it later"))
    assert all(part in command for part in asked)
    assert desk.setup(Options(test=False), NEW_DRIVER) == c and not desk.asked  # asked once

    c.save(suggested=before)
    c = desk.setup(YES, NEW_DRIVER)
    assert desk.downloader.installed == asked
    assert (c.speech_device, c.llm_device, c.llm_parallel) == ("cuda", "", 6)
    assert c.llama_server.startswith("runtime/llama-b13368-cuda-13.5")


def test_what_the_administrator_chose_is_not_changed_by_a_driver_update(desk: Desk) -> None:
    desk.setup(Options(host="192.168.0.10", processor=True, yes=True, test=False), SOME_DRIVER)
    assert desk.setup(YES, NEW_DRIVER).speech_device == "cpu"
    c = desk.setup(Options(speech="turbo", translation="hy-mt3", llama="llama-vulkan", yes=True, test=False), SOME_DRIVER)
    c = desk.setup(YES, NEW_DRIVER)
    assert (c.llm_model, c.llama_server) == ("models/Hy-MT3-1.8B-Q4_K_M.gguf", "runtime/llama-b13368-cuda-13.5/llama-server.exe")
    assert desk.setup(YES, NO_CARD).speech_device == "cuda"  # nvidia-smi may only have failed this time


def test_a_change_of_the_port_is_told_to_the_users(desk: Desk) -> None:
    desk.setup()
    assert "new invite code now" not in desk.text
    desk.setup(Options(port=18444, yes=True, test=False))
    assert "new invite code now" in desk.text and "DeskCaption 18443" in desk.text and "install_service.ps1" in desk.text
    desk.setup()
    assert "new invite code now" not in desk.text


def test_a_damaged_certificate_stops_setup_unless_it_is_replaced(desk: Desk) -> None:
    c = desk.setup()
    c.certificate.write_text("")
    with pytest.raises(ConfigError, match="--new-certificate"):
        desk.setup()
    desk.setup(Options(new_certificate=True, yes=True, test=False))
    assert "new invite code now" in desk.text
    c.key.unlink()
    desk.setup()
    assert "new invite code now" in desk.text


def test_from_1_x(desk: Desk, monkeypatch: pytest.MonkeyPatch) -> None:
    """The administrator's own models, the token, the address and the certificate stay; the old llama.cpp is replaced."""
    monkeypatch.setattr(setup, "build_number", lambda exe: 9000)
    c = Config(path=desk.path).save(**{**OLD, "llama_server": "llama/llama-server.exe"})
    for file in ("models/whisper-large-v3-turbo/model.bin", "models/gemma-4-E4B-it-Q4_K_M.gguf", "llama/llama-server.exe"):
        c.resolve(file).parent.mkdir(parents=True, exist_ok=True)
        c.resolve(file).write_bytes(b"mine")
    certificates.create("192.168.0.10", c.certificate, c.key)
    before = certificates.fingerprint(c.certificate)
    new = desk.setup(Options(yes=True, test=False))
    assert desk.downloader.installed == ["llama-cuda-13.5"]
    assert (new.token, new.host_ip, new.llm_device, new.llama_dll_dir, new.raw["an_old_setting"]) == (
        "shared",
        "192.168.0.10",
        "CUDA0",
        "",
        [1, 2],
    )
    assert certificates.fingerprint(new.certificate) == before


def test_a_speech_model_given_by_name_stays(desk: Desk) -> None:
    Config(path=desk.path).save(whisper_model="medium")
    c = desk.setup()
    assert c.whisper_model == "medium"
    assert desk.downloader.installed == ["gemma", "llama-cuda-13.5"]
    assert "medium, which faster-whisper keeps" in lines(c, test_models=False)[1]


def test_other_systems_bring_their_own_llama_cpp(desk: Desk) -> None:
    other = Hardware(CARD.gpu, 64, 20, windows=False)
    with pytest.raises(ConfigError, match="llama_server"):
        desk.setup(hw=other)
    desk.path.parent.mkdir(exist_ok=True)
    desk.path.write_text(json.dumps({"llama_server": str(desk.path)}))
    assert desk.setup(hw=other).llama_server == str(desk.path)
    assert desk.downloader.installed == ["turbo", "gemma"]


@pytest.mark.parametrize("options", [Options(host="192.168.0", yes=True), Options(yes=True, language="xx")])
def test_wrong_options(desk: Desk, options: Options) -> None:
    with pytest.raises(ConfigError, match="is not"):
        desk.setup(options)


def test_no_address_found(desk: Desk, monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(hardware, "lan_address", lambda: "")
    with pytest.raises(ConfigError, match="--host"):
        desk.setup(Options(yes=True))


def test_offline_setup_lists_what_is_missing(desk: Desk, tmp_path: Path) -> None:
    desk.downloader.folder = tmp_path
    with pytest.raises(DownloadError, match=r"gemma-4-E4B-it-Q4_K_M.gguf  4,977,171,584 B  https://"):
        desk.setup()


def test_the_app_that_came_with_the_server_is_published(desk: Desk) -> None:
    app = desk.path.parent.parent / "DeskCaption.exe"
    app.parent.mkdir(parents=True, exist_ok=True)
    app.write_bytes(program(2, 0, 0, 0))
    c = desk.setup()
    first = published(c)
    assert first and first.version == "2.0.0" and first.exe.read_bytes() == app.read_bytes()
    assert "is published" in desk.text
    for version, now in (((1, 9, 0, 0), "2.0.0"), ((2, 1, 0, 0), "2.1.0")):  # a newer one the administrator published stays
        app.write_bytes(program(*version))
        assert (release := published(desk.setup())) and release.version == now
    assert cli.main(["--config", str(desk.path), "publish-app"]) == 0  # without a file: the same one


# ---------------- the test of the models ----------------


@pytest.fixture
def models(monkeypatch: pytest.MonkeyPatch) -> SimpleNamespace:
    engine, llama = FakeEngine(), FakeLlama()
    engine.answers = [Transcript("The internet combines elements of both mass and interpersonal communication", "en")] * 2
    m = SimpleNamespace(engine=engine, llama=llama, translation="인터넷은 결합합니다.")

    async def post(body: Any, limit: float = 0) -> Any:
        if isinstance(m.translation, Exception):
            raise m.translation
        return {"choices": [{"message": {"content": m.translation}}]}

    llama.post = post  # type: ignore[method-assign]
    for module in (setup, doctor):
        monkeypatch.setattr(module, "WhisperEngine", lambda *_: engine)
        monkeypatch.setattr(module, "new_llama", lambda config: llama)
        monkeypatch.setattr(module, "server_state", lambda config: "")
    return m


def test_setup_tests_the_models(desk: Desk, models: SimpleNamespace) -> None:
    desk.setup(Options(yes=True))
    assert re.search(r"6 s of speech recognized in \d", desk.text)
    assert 'became "인터넷은 결합합니다."' in desk.text
    assert models.llama.stopped


@pytest.mark.parametrize(
    ("change", "problem"),
    [
        (lambda m: m.engine.answers.insert(0, Transcript("!!!!", "en")), 'heard "!!!!"'),
        (lambda m: m.engine.answers.insert(0, RuntimeError("cublas64_12.dll")), "speech model does not work.*cublas"),
        (lambda m: setattr(m, "translation", "The Internet"), "which is not Korean"),
        (lambda m: setattr(m, "translation", RuntimeError("gone")), "translation model does not work .gone."),
    ],
)
def test_a_model_that_does_not_work_is_reported(desk: Desk, models: SimpleNamespace, change: Callable[[Any], None], problem: str) -> None:
    change(models)
    with pytest.raises(ConfigError, match=problem) as e:
        desk.setup(Options(yes=True))
    assert "--processor" in str(e.value)


def test_the_advice_fits_the_problem(desk: Desk, models: SimpleNamespace) -> None:
    models.translation = RuntimeError("gone")
    with pytest.raises(ConfigError) as e:
        desk.setup(Options(yes=True), NO_CARD)
    assert "--processor" not in str(e.value) and "llm.log" in str(e.value)  # it is on the processor already
    c = load(desk.path)
    c.resolve(c.llm_model).write_bytes(b"half")
    with pytest.raises(ConfigError, match="deskcaption-server setup --translation hy-mt3"):
        desk.setup(Options(yes=True), NO_CARD)


def test_the_models_are_not_started_when_they_run_or_do_not_fit(
    desk: Desk, models: SimpleNamespace, monkeypatch: pytest.MonkeyPatch
) -> None:
    desk.setup(Options(yes=True), Hardware(Gpu("RTX 5080", (595, 40), 12.0, 16303, 444), 64, 20, windows=True))
    assert "444 MB are free" in desk.text
    monkeypatch.setattr(setup, "server_state", lambda config: "running" if config.port == 18443 else "")
    for options in (Options(yes=True), Options(port=18444, yes=True, test=False)):  # the server still has the old port
        desk.setup(options)
        assert "Restart it" in desk.text
    assert not models.engine.calls


@pytest.mark.parametrize(
    ("code", "answer", "right"),
    [
        ("ja", "インターネット", True),
        ("ja", "Internet", False),
        ("de", "Das Internet verbindet.", True),
        ("de", selftest.SPOKEN, False),
        ("de", "", False),
        ("en", "Hello. Let us begin.", True),
        ("en", "안녕하세요", False),
    ],
)
def test_whether_an_answer_is_in_the_language(code: str, answer: str, right: bool) -> None:
    assert selftest._is_in(answer, LANGUAGES[code], selftest.SPOKEN) is right


# ---------------- doctor ----------------


def lines(config: Config, **options: Any) -> tuple[int, str]:
    said: list[str] = []
    return doctor.doctor(config, say=said.append, **options), "\n".join(said)


def free_port() -> int:
    with socket.create_server(("127.0.0.1", 0)) as s:
        return int(s.getsockname()[1])


@pytest.fixture
def installed(desk: Desk, models: SimpleNamespace, monkeypatch: pytest.MonkeyPatch) -> Config:
    monkeypatch.setattr(doctor, "damaged", lambda folder: "")
    monkeypatch.setattr(doctor, "is_file", lambda path, file: True)
    monkeypatch.setattr("subprocess.run", lambda *a, **k: SimpleNamespace(returncode=0, stdout="", stderr=""))
    return desk.setup(Options(host="127.0.0.1", port=free_port(), yes=True, test=False), NO_CARD)


def test_doctor_when_all_is_well(installed: Config) -> None:
    code, text = lines(installed)
    assert code == 0, text
    assert "FAIL" not in text and "warn" not in text, text
    assert "speech recognized" in text and "became" in text


def test_doctor_names_each_problem_with_a_fix(installed: Config, monkeypatch: pytest.MonkeyPatch, models: SimpleNamespace) -> None:
    monkeypatch.setattr("subprocess.run", lambda *a, **k: SimpleNamespace(returncode=1, stdout="", stderr=""))
    monkeypatch.setattr(doctor, "is_file", lambda path, file: False)
    monkeypatch.setattr(doctor, "damaged", lambda folder: "ggml.dll is missing; a virus scanner may have removed it")
    c = installed.save(host_ip="192.0.2.7", speech_device="cuda")
    Invites(c.data).revoke("invite 1")
    with socket.create_server(("0.0.0.0", c.port)):
        code, text = lines(c)
    assert code == 1
    for part in (
        "does not name 192.0.2.7",
        "not an address of this PC",
        "another program uses it",
        "nobody can connect yet",
        "model.bin",
        "not the expected content",
        "ggml.dll is missing",
        "nvidia-smi finds none",
        "models were not started",
    ):
        assert part in text
    assert text.count("->") >= 8
    c.resolve(c.llm_model).unlink()
    c.key.unlink()
    assert "does not exist" in lines(c)[1] and "there is no certificate" in lines(c)[1]


def test_doctor_about_the_card(installed: Config, monkeypatch: pytest.MonkeyPatch) -> None:
    c = installed.save(speech_device="cuda")
    monkeypatch.setattr(hardware, "read_gpu", lambda: Gpu("RTX 5080", (595, 40), 12.0, 16303, 444))
    assert "only 444 of 16303 MB" in lines(c)[1]
    monkeypatch.setattr(doctor, "server_state", lambda config: "running")
    text = lines(c)[1]
    assert "this server is running" in text and "not started a second time" in text
    monkeypatch.setattr(doctor, "server_state", lambda config: "other")
    text = lines(c)[1]
    assert "Restart-Service" in text and "not started a second time" in text and "FAIL" not in text


def test_doctor_about_a_damaged_certificate_or_model(installed: Config) -> None:
    c = installed
    key = c.key.read_bytes()
    c.resolve(c.llm_model).write_bytes(b"half")
    code, text = lines(c)
    assert "warn  translation model" in text and "setup --translation hy-mt3" in text
    for path, content in ((c.key, b"garbage"), (c.certificate, b"")):
        path.write_bytes(content)
        code, text = lines(c)
        assert code == 1 and f"{path} is damaged" in text and "--new-certificate" in text and "invites: 1" in text
    c.key.write_bytes(key)


def test_doctor_about_models_that_fail_and_an_old_certificate(
    installed: Config, models: SimpleNamespace, monkeypatch: pytest.MonkeyPatch
) -> None:
    assert "--no-models" in lines(installed, test_models=False)[1]
    models.engine.answers = [RuntimeError("no memory")]
    models.translation = RuntimeError("gone")
    monkeypatch.setattr(certificates, "days_left", lambda path: 30)
    c = installed.save(llama_server=str(installed.path))
    code, text = lines(c)
    assert code == 1
    assert "2 problems to fix" in text and "ends in 30 days" in text and "is not build 13368" in text and "your own" in text


# ---------------- the command line ----------------


@pytest.fixture
def run(config: Config, capsys: pytest.CaptureFixture[str]) -> Callable[..., tuple[int, str, str]]:
    def command(*arguments: str) -> tuple[int, str, str]:
        code = cli.main(["--config", str(config.path), *arguments])
        out = capsys.readouterr()
        return code, out.out, out.err

    return command


Run = Callable[..., tuple[int, str, str]]


def test_invite_commands(run: Run, config: Config) -> None:
    code, out, err = run("invite", "--name", "Kim")
    found = decode(out)
    assert code == 0 and found and out.strip().startswith("DESKCAPTION1-")  # only the code, so it can be piped
    assert 'invite "Kim" for 127.0.0.1:18443' in err
    Invites(config.data).seen(Invites(config.data).check(found["t"]) or "")
    listed = run("invites")[1]
    assert re.search(r"shared token +created - +last seen never", listed)
    assert re.search(r"Kim +created 20.* UTC +last seen 20", listed)
    assert run("revoke", "Kim")[0] == 0
    code, _, err = run("revoke", "Kim")
    assert code == 1 and err.startswith("error: there is no invite")


def test_app_commands(run: Run, config: Config, tmp_path: Path) -> None:
    exe = tmp_path / "DeskCaption.exe"
    exe.write_bytes(program(2, 0, 0, 0))
    assert "2.0.0" in run("publish-app", str(exe))[1]
    assert "2.1.0" in run("publish-app", str(exe), "--version", "2.1.0", "--without-invite")[1]
    assert "is ready" in run("make-client", str(tmp_path / "Kim"))[1]


def test_setup_and_doctor_commands(run: Run, monkeypatch: pytest.MonkeyPatch, config: Config) -> None:
    seen: list[Any] = []
    monkeypatch.setattr("truststore.inject_into_ssl", lambda: seen.append("trust"))

    def note(*arguments: Any) -> int:
        seen.append(arguments)
        return 0

    monkeypatch.setattr(setup, "setup", note)
    monkeypatch.setattr(doctor, "doctor", note)
    assert run("setup", "--host", "192.168.0.10", "--language", "ja", "--from", "usb", "--yes", "--no-test")[0] == 0
    assert run("doctor", "--no-models")[0] == 0
    options = Options(host="192.168.0.10", language="ja", folder=Path("usb"), yes=True, test=False)
    assert seen == ["trust", (config.path, options), (config, False)]


def test_run(run: Run, monkeypatch: pytest.MonkeyPatch, config: Config) -> None:
    code, _, err = run("run")
    assert code == 1 and "deskcaption-server setup" in err
    for path in (config.llama_server, config.llm_model, config.whisper_model):
        config.resolve(path).parent.mkdir(parents=True, exist_ok=True)
        config.resolve(path).touch()
    with socket.create_server(("127.0.0.1", 0)) as other:
        config.save(port=other.getsockname()[1])
        code, _, err = run("run")
        assert code == 1 and "cannot listen on 127.0.0.1" in err and "another program uses it" in err
    key = config.key.read_bytes()
    config.key.write_bytes(b"")
    code, _, err = run("run")
    assert code == 1 and "server.key is damaged" in err
    config.key.write_bytes(key)
    config.save(port=free_port())
    monkeypatch.setattr("time.sleep", lambda seconds: None)
    monkeypatch.setattr("time.monotonic", iter(range(10**9)).__next__)
    with OnlyOne(config.lock, ""):
        code, _, err = run("run")
        assert code == 1 and "already running" in err
    monkeypatch.undo()
    left: list[int] = []
    outcomes: list[Any] = [lambda s: None, lambda s: s.config.app.state.server.recognizer.on_broken(), KeyboardInterrupt()]

    def serve(server: Any) -> None:
        server.started = True
        outcome = outcomes.pop(0)
        if isinstance(outcome, BaseException):
            raise outcome
        outcome(server)
        assert server.listener.getsockname()[0] == "127.0.0.1" and is_locked(config.lock)
        server.listener.close()

    monkeypatch.setattr("uvicorn.Server.run", serve)
    monkeypatch.setattr("logging.basicConfig", lambda **_: None)
    monkeypatch.setattr("os._exit", left.append)
    assert run("run")[0] == 0
    run("run")
    assert left == [1]  # Windows then starts it again
    assert run("run")[0] == 130


def test_mistakes_have_short_messages(capsys: pytest.CaptureFixture[str], tmp_path: Path) -> None:
    assert cli.main(["--config", str(tmp_path / "none.json"), "invites"]) == 1
    assert capsys.readouterr().err.startswith("error: ")
    with pytest.raises(SystemExit):
        cli.main([])


def test_a_file_that_cannot_be_written_is_a_short_message_too(run: Run, tmp_path: Path) -> None:
    exe = tmp_path / "DeskCaption.exe"
    exe.write_bytes(program(2, 0, 0, 0))
    code, _, err = run("make-client", str(exe / "Team"), "--exe", str(exe))
    assert code == 1 and err.startswith("error: ") and err.count("\n") == 1


def test_a_stuck_model_ends_the_process(config: Config) -> None:
    """Python waits for its threads at the end, and this one never comes back."""
    script = f"""
import sys, time
sys.path.insert(0, {str(Path(__file__).parents[1])!r})
from pathlib import Path
from tests.conftest import FakeEngine, FakeLlama
from deskcaption_server import app, cli
engine, create = FakeEngine(), app.create_app
engine.limit, engine.transcribe = 0.1, lambda *_: time.sleep(60)
def create_app(config, **options):
    made = create(config, engine=engine, llama=FakeLlama(), **options)
    start = made.state.server.start
    async def start_and_speak():
        await start()
        made.state.server.recognizer.submit_final("pc", [0.0] * 16000, None, print)
    made.state.server.start = start_and_speak
    return made
app.create_app = create_app
sys.exit(cli.main(["--config", {str(config.path)!r}, "run"]))
"""
    for path in (config.llama_server, config.llm_model, config.whisper_model):
        config.resolve(path).parent.mkdir(parents=True, exist_ok=True)
        config.resolve(path).touch()
    config.save(port=free_port())
    ended = subprocess.run([sys.executable, "-X", "utf8", "-c", script], capture_output=True, text=True, timeout=15)
    assert ended.returncode == 1, ended.stderr
    assert "giving up on the speech model: no answer in" in ended.stderr
