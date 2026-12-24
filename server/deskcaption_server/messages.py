"""What the commands say, in the administrator's language. The code holds the English text; korean.py has the Korean one for each.
The running server writes its log in English whatever the language: a log is read by whoever helps. The apps have their own words."""

import os
import sys
from pathlib import Path

from .korean import KOREAN

TABLES: dict[str, dict[str, str]] = {"en": {}, "ko": KOREAN}
_language = ""


def language() -> str:
    """DESKCAPTION_LANG, else the language of the download this copy came from (server/edition.txt), else the one of Windows."""
    global _language
    if not _language:
        edition = Path(__file__).resolve().parent.parent / "edition.txt"
        choices = [
            os.environ.get("DESKCAPTION_LANG", ""),
            edition.read_text(encoding="ascii") if edition.is_file() else "",
            windows_language(),
        ]
        _language = next((c for c in (choice.strip().lower()[:2] for choice in choices) if c in TABLES), "en")
    return _language


def use(code: str) -> None:
    """This language from now on; "" to choose again."""
    global _language
    _language = code


def tr(text: str, *values: object) -> str:
    text = TABLES[language()].get(text, text)
    return text.format(*values) if values else text


def windows_language() -> str:
    """Two-letter code of the language Windows is shown in; "" elsewhere."""
    if sys.platform != "win32":
        return ""
    import ctypes
    import locale

    return locale.windows_locale.get(ctypes.windll.kernel32.GetUserDefaultUILanguage(), "")[:2]


def says_no(answer: str) -> bool:
    """To a question with [Y/n]. ㅜ is the n key of a keyboard that is set to Korean."""
    return answer.strip().lower() in ("n", "no", "ㅜ", "아니오", "아니요")
