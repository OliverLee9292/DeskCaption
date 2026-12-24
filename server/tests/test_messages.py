"""The Korean edition of the server: nothing is left in English, and nothing in the table is out of date."""

import ast
import re
import string
from pathlib import Path

import pytest

import deskcaption_server
from deskcaption_server import certificates, cli, messages
from deskcaption_server.catalog import PACKAGES
from deskcaption_server.korean import KOREAN
from deskcaption_server.languages import LANGUAGES
from deskcaption_server.messages import says_no, tr

from .test_commands import NO_CARD, Desk, desk  # noqa: F401
from .test_config import OLD  # noqa: F401

# texts that reach tr() in a variable
VARIABLE = {
    certificates.MISSING,
    certificates.SETUP,
    certificates.ADVICE,
    "speech model",
    "translation model",
    "{}: {} must be a text, not {!r}",
    "{}: {} must be a number, not {!r}",
    *(language.name for language in LANGUAGES.values()),
    *(package.title for package in PACKAGES.values()),
    *(package.license for package in PACKAGES.values() if " " in package.license),
}


def texts() -> set[str]:
    """Every text that the code gives to tr()."""
    found = set(VARIABLE)
    for path in Path(deskcaption_server.__file__).parent.glob("*.py"):
        for node in ast.walk(ast.parse(path.read_text(encoding="utf-8"))):
            if isinstance(node, ast.Call) and isinstance(node.func, ast.Name) and node.func.id == "tr":
                found |= {str(part.value) for part in ast.walk(node.args[0]) if isinstance(part, ast.Constant) and " " in str(part.value)}
                found |= {str(node.args[0].value)} if isinstance(node.args[0], ast.Constant) else set()
    return found


def placeholders(text: str) -> list[str]:
    """Without the numbers, so a translation can have the values in another order."""
    return sorted(f"!{conversion}:{spec}" for _, name, spec, conversion in string.Formatter().parse(text) if name is not None)


def test_every_text_has_a_korean_one_and_no_other_is_in_the_table() -> None:
    assert texts() - KOREAN.keys() == set()
    assert KOREAN.keys() - texts() == set()


@pytest.mark.parametrize("english", sorted(KOREAN))
def test_a_translation_takes_the_same_values(english: str) -> None:
    korean = KOREAN[english]
    assert placeholders(korean) == placeholders(english)
    # a particle that depends on the value before it, which nobody knows here
    assert not re.search(r"\}'?(은|는|이|가|을|를|와|과|로|으로)(\s|$)", korean)


def test_the_language_comes_from_the_setting_then_the_download_then_windows(monkeypatch: pytest.MonkeyPatch) -> None:
    monkeypatch.setattr(messages, "windows_language", lambda: "ko")
    for value, expected in (("", "ko"), ("en", "en"), ("ko-KR", "ko"), ("fr", "ko")):
        monkeypatch.setenv("DESKCAPTION_LANG", value)
        messages.use("")
        assert messages.language() == expected
    monkeypatch.setattr(messages, "windows_language", lambda: "ja")
    messages.use("")
    assert messages.language() == "en"


@pytest.mark.parametrize("answer", ["n", "No", " ㅜ ", "아니오"])
def test_no_in_both_languages(answer: str) -> None:
    assert says_no(answer) and not says_no("y") and not says_no("")


def test_a_setup_in_korean(desk: Desk) -> None:  # noqa: F811
    messages.use("ko")
    desk.setup(hw=NO_CARD)
    # what stays English: commands, names of files and products, licenses
    commands_and_files = r"deskcaption-server \S+( --name TEXT)?|https?://\S+|[A-Za-z]:\\\S+|/\S+/\S+|DESKCAPTION1-\S+|scripts\\\S+"
    words = set(re.findall(r"\b[A-Za-z]{4,}\b", re.sub(commands_and_files, "", desk.text)))
    assert words <= {"Whisper", "small", "llama", "Vulkan", "NVIDIA", "nvidia", "Apache", "Windows", "invite"} | {"COMMERCIAL", "LICENSE"}
    assert desk.text.startswith("비상업 용도로는 무료입니다")
    assert "서버 설치가 끝났습니다" in desk.text


def test_help_and_errors_in_korean(capsys: pytest.CaptureFixture[str], tmp_path: Path) -> None:
    messages.use("ko")
    with pytest.raises(SystemExit):
        cli.main(["--help"])
    assert "모두의 자막(DeskCaption) 팀 서버" in capsys.readouterr().out
    assert cli.main(["--config", str(tmp_path / "none.json"), "invites"]) == 1
    assert "오류: " in (error := capsys.readouterr().err) and "파일이 없습니다" in error


def test_a_text_without_values_may_hold_braces() -> None:
    assert tr('{"a": 1}') == '{"a": 1}'
