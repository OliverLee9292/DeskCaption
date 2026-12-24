"""Writes docs\\benchmarks.md from the results, or compares new results with the ones in the repository.

  python bench\\report.py                          # results\\*.json into docs\\benchmarks.md
  python bench\\report.py --against old.json new.json   # ends with code 1 if a model got clearly worse

"Clearly worse" means more than 3 points of error rate or chrF, which is more than the difference between two runs on different hardware,
or live captions that come half as late again and at least 0.3 s later. Both files have to be measured on the same PC.
"""

import argparse
import json
from pathlib import Path
from typing import Any

HERE = Path(__file__).resolve().parent
PAGE = HERE.parent / "docs" / "benchmarks.md"
WORSE = 3.0
LATER, LATER_MS = 1.5, 300
NAMES = {
    "speech-nano": "Cohere Transcribe 2 Nano",
    "speech-large": "Cohere Transcribe 2",
    "speech-whisper": "Whisper small",
    "translate-small": "Hy-MT3 1.8B",
    "translate-large": "Hy-MT3 7B",
    "server-small": "Whisper small (server)",
    "server-turbo": "Whisper large-v3-turbo (server)",
    "server-hy-mt3": "Hy-MT3 1.8B (server)",
    "server-gemma": "Gemma 4 E4B (server)",
}
LANGUAGES = {"en": "English (WER)", "ko": "Korean (CER)", "ja": "Japanese (CER)", "zh": "Chinese (CER)"}
PAIRS = {"en-ko": "English to Korean", "ja-ko": "Japanese to Korean", "zh-ko": "Chinese to Korean", "ko-en": "Korean to English"}

Row = dict[str, Any]


def number(found: Row) -> str:
    return f"{found['value']:.1f} ({found['low']:.1f}–{found['high']:.1f})"


def table(head: list[str], lines: list[list[str]]) -> str:
    return "\n".join("| " + " | ".join(cells) + " |" for cells in [head, ["---"] * len(head), *lines])


def where(result: Row) -> str:
    return "processor" if result["device"] == "cpu" else str(result["device"])


def seconds(ms: float) -> str:
    return f"{ms / 1000:.1f} s" if ms >= 1000 else f"{ms / 1000:.2f} s"


def windows(version: str) -> str:
    """Windows 11 still calls itself 10.0 inside."""
    return f"Windows {'11' if int(version.split('.')[2]) >= 22000 else '10'} (build {version.split('.')[2]})"


def tables(report: Row) -> str:
    pc = report["hardware"]
    results = report["results"]
    graphics = ", ".join(pc["graphics"])
    text = [
        f"### {pc['processor'].replace('(R)', '').replace('(TM)', '')}, {pc['memory_gb']} GB memory\n",
        f"Graphics: {graphics}. {windows(pc['windows'])}. Measured {max(r['date'] for r in results)}.\n",
    ]
    speech = [r for r in results if r["kind"] == "speech"]
    if speech:
        text += [
            "**Speech.** Errors in percent, lower is better. In brackets the 95 % interval.\n",
            table(
                ["Model", "Runs on", *LANGUAGES.values(), "One sentence, median (95th)", "Faster than speech"],
                [
                    [
                        NAMES[r["what"]],
                        where(r),
                        *(number(r["error_rate"][c]) for c in LANGUAGES),
                        f"{seconds(r['median_ms'])} ({seconds(r['p95_ms'])})",
                        f"{r['times_faster_than_speech']:.0f}×",
                    ]
                    for r in speech
                ],
            ),
            "",
        ]
    translation = [r for r in results if r["kind"] == "translation"]
    if translation:
        text += [
            "**Translation.** chrF from 0 to 100, higher is better. In brackets the 95 % interval.\n",
            table(
                ["Model", "Runs on", *PAIRS.values(), "One sentence, median (95th)"],
                [
                    [
                        NAMES[r["what"]],
                        where(r),
                        *(number(r["chrf"][p]) for p in PAIRS),
                        f"{seconds(r['median_ms'])} ({seconds(r['p95_ms'])})",
                    ]
                    for r in translation
                ],
            ),
            "",
        ]
    live = [r for r in results if r["kind"] == "live"]
    if live:
        text += [
            "**Live.** Speech played in real time through the whole app: from the end of a sentence to the text in the window.\n",
            table(
                ["Models", "Runs on", "Text, median (95th)", "Translation, median (95th)", "Memory of the models"],
                [
                    [
                        f"{NAMES[r['speech']]}, {NAMES[r['translation']]}",
                        where(r),
                        *(f"{seconds(r[k]['median_ms'])} ({seconds(r[k]['p95_ms'])})" for k in ("text", "translated")),
                        f"{sum(r['memory_mb'].values()) / 1000:.1f} GB" if r["device"] == "cpu" else "",
                    ]
                    for r in live
                ],
            ),
            "",
        ]
    return "\n".join(text)


def compare(old: Row, new: Row) -> tuple[int, list[str]]:
    """How many numbers both files have, and a line for each that got clearly worse."""
    before = {(r["what"], r["device"]): r for r in old["results"]}
    compared, worse = 0, []
    for r in new["results"]:
        o = before.get((r["what"], r["device"]), {})
        for field, sign in (("error_rate", 1), ("chrf", -1)):
            for part in r.get(field, {}).keys() & o.get(field, {}).keys():
                compared += 1
                was, now = o[field][part]["value"], r[field][part]["value"]
                if sign * (now - was) > WORSE:
                    worse.append(f"{r['what']} on {r['device']}, {part}: {was} before, {now} now")
        for field in {"text", "translated"} & r.keys() & o.keys():
            compared += 1
            was, now = o[field]["median_ms"], r[field]["median_ms"]
            if now > was * LATER and now - was > LATER_MS:
                worse.append(f"{r['what']} on {r['device']}, {field}: after {was} ms before, after {now} ms now")
    return compared, sorted(worse)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--against", nargs=2, type=Path, metavar=("OLD", "NEW"))
    options = parser.parse_args()
    if options.against:
        compared, worse = compare(*(json.loads(p.read_text(encoding="utf-8")) for p in options.against))
        print(
            "\n".join(worse) or f"{compared} numbers compared, nothing got clearly worse"
            if compared
            else "the files have nothing in common"
        )
        return 1 if worse or not compared else 0
    begin, end = "<!-- results -->", "<!-- end of results -->"
    page = PAGE.read_text(encoding="utf-8")
    found = "\n".join(tables(json.loads(p.read_text(encoding="utf-8"))) for p in sorted((HERE / "results").glob("*.json")))
    page = page[: page.index(begin) + len(begin)] + "\n\n" + found.rstrip() + "\n\n" + page[page.index(end) :]
    PAGE.write_text(page, encoding="utf-8", newline="\n")
    print(PAGE)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
