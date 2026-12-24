"""The comparison that decides whether a new model or a new version got worse."""

import json
import subprocess
import sys
from pathlib import Path
from typing import Any

REPORT = Path(__file__).parents[2] / "bench" / "report.py"


def results(wer: float = 5.0, chrf: float = 40.0, text_ms: int = 300, device: str = "cpu") -> dict[str, Any]:
    return {
        "results": [
            {"what": "speech-nano", "kind": "speech", "device": device, "error_rate": {"en": {"value": wer}}},
            {"what": "translate-small", "kind": "translation", "device": device, "chrf": {"en-ko": {"value": chrf}}},
            {"what": "live", "kind": "live", "device": device, "text": {"median_ms": text_ms}, "translated": {"median_ms": 1400}},
        ]
    }


def compare(folder: Path, old: dict[str, Any], new: dict[str, Any]) -> tuple[int, list[str]]:
    files = [folder / "old.json", folder / "new.json"]
    for file, content in zip(files, (old, new), strict=True):
        file.write_text(json.dumps(content), encoding="utf-8")
    done = subprocess.run([sys.executable, REPORT, "--against", *files], capture_output=True, text=True, check=False)
    assert not done.stderr
    return done.returncode, done.stdout.splitlines()


def test_small_differences_are_not_worse(tmp_path: Path) -> None:
    code, lines = compare(tmp_path, results(), results(wer=7.9, chrf=37.1, text_ms=590))
    assert (code, lines) == (0, ["4 numbers compared, nothing got clearly worse"])


def test_better_is_not_worse(tmp_path: Path) -> None:
    assert compare(tmp_path, results(), results(wer=1.0, chrf=60.0, text_ms=100))[0] == 0


def test_more_errors_worse_translation_and_later_text_are_named(tmp_path: Path) -> None:
    code, lines = compare(tmp_path, results(), results(wer=8.1, chrf=36.9, text_ms=700))
    assert code == 1
    assert lines == [
        "live on cpu, text: after 300 ms before, after 700 ms now",
        "speech-nano on cpu, en: 5.0 before, 8.1 now",
        "translate-small on cpu, en-ko: 40.0 before, 36.9 now",
    ]


def test_nothing_to_compare_is_a_failure(tmp_path: Path) -> None:
    code, lines = compare(tmp_path, results(), results(device="Intel(R) Graphics"))
    assert (code, lines) == (1, ["the files have nothing in common"])
