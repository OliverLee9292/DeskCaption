"""Measures accuracy, speed and memory of the models on this PC and writes them to bench\\results.

  py = server\\.venv\\Scripts\\python.exe
  py -m pip install --require-hashes -r bench\\requirements.txt
  py bench\\fetch.py                                                       # the test material, once
  py bench\\run.py speech-nano translate-small live --name my-pc           # on the processor
  py bench\\run.py speech-nano translate-small live --name my-pc --device "NVIDIA GeForce RTX 4070"
  py bench\\report.py                                                      # results\\*.json into docs\\benchmarks.md

The app's models (speech-nano, speech-large, speech-whisper, translate-small, translate-large) run in DeskCaption.Bench.exe, which is the
app without its windows; missing models are downloaded into --store. The server's (server-small, server-turbo, server-hy-mt3, server-gemma)
need a server that is set up in this copy, or --server with the settings file of another one.
"""

import argparse
import asyncio
import csv
import datetime
import json
import platform
import subprocess
import time
import wave
from collections.abc import Iterable, Sequence
from pathlib import Path
from typing import Any

import score

HERE = Path(__file__).resolve().parent
DATA, OUT = HERE / "data", HERE / "data" / "out"
BENCH = HERE.parent / "app" / "bench" / "DeskCaption.Bench" / "bin" / "Release" / "net48" / "DeskCaption.Bench.exe"
PAIRS = [("en", "ko"), ("ja", "ko"), ("zh", "ko"), ("ko", "en")]
SENTENCES, LIVE_CLIPS = 100, 20

Row = dict[str, Any]


def table(path: Path) -> list[list[str]]:
    with open(path, encoding="utf-8", newline="") as f:
        return list(csv.reader(f, delimiter="\t", quoting=csv.QUOTE_NONE))


def rows(path: Path) -> list[Row]:
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]


def write(path: Path, lines: list[Row]) -> None:
    path.write_text("".join(json.dumps(line, ensure_ascii=False) + "\n" for line in lines), encoding="utf-8", newline="\n")


def write_table(path: Path, lines: Iterable[Sequence[str]]) -> None:
    path.write_text("".join("\t".join(line) + "\n" for line in lines), encoding="utf-8", newline="\n")


def sentences(source: str, target: str) -> list[tuple[str, str, str]]:
    """Number, text and reference translation of the first sentences that both languages have."""
    texts = [{row[0]: row[2] for row in reversed(table(DATA / f"{code}.sentences.tsv"))} for code in (source, target)]
    both = sorted(texts[0].keys() & texts[1].keys(), key=int)
    return [(number, texts[0][number], texts[1][number]) for number in both[:SENTENCES]]


# ---------------- the app's models ----------------


def app(*arguments: object) -> None:
    if not BENCH.exists():
        raise SystemExit("build the measuring program first: dotnet build -c Release app\\bench\\DeskCaption.Bench")
    subprocess.run([str(BENCH), *map(str, arguments)], check=True)


# ---------------- the server's models ----------------


def server_speech(model: str, options: argparse.Namespace, out: Path) -> None:
    from deskcaption_server.audio import from_pcm
    from deskcaption_server.catalog import PACKAGES
    from deskcaption_server.selftest import spoken_sentence
    from deskcaption_server.speech import WhisperEngine

    folder = Path(options.server_models or HERE.parent / "models") / Path(PACKAGES[model].path).name
    engine = WhisperEngine(str(folder), "cpu" if options.device == "cpu" else "cuda")
    engine.load()
    engine.transcribe(spoken_sentence(), "en", True)
    lines = []
    for name, language, _, _ in table(DATA / "clips.tsv"):
        with wave.open(str(DATA / name)) as w:
            sound = from_pcm(w.readframes(w.getnframes()))
        begun = time.monotonic()
        text = engine.transcribe(sound, language, True).text
        lines.append(
            {
                "clip": name,
                "language": language,
                "seconds": len(sound) / 16000,
                "ms": round((time.monotonic() - begun) * 1000),
                "text": text,
            }
        )
    write(out, lines)


async def server_translation(model: str, options: argparse.Namespace, work: list[tuple[str, str, Path]]) -> None:
    from deskcaption_server.catalog import PACKAGES
    from deskcaption_server.languages import LANGUAGES
    from deskcaption_server.llama import LlamaServer
    from deskcaption_server.translation import Translator

    program = options.llama_server or next((HERE.parent / "runtime").glob("llama-*/llama-server.exe"))
    server = LlamaServer(
        Path(program),
        Path(options.server_models or HERE.parent / "models") / PACKAGES[model].files[0].name,
        OUT / "llm.log",
        device="none" if options.device == "cpu" else "",
        parallel=1,
    )
    translator = Translator(server)
    try:
        await translator.translate("Hello.", "", LANGUAGES["ko"])
        for source, target, out in work:
            lines = []
            for number, text, _ in sentences(source, target):
                begun = time.monotonic()
                answer = await translator.translate(text, "", LANGUAGES[target])
                lines.append({"sentence": number, "ms": round((time.monotonic() - begun) * 1000), "text": answer})
            write(out, lines)
    finally:
        await translator.stop()


# ---------------- results ----------------


def times(found: list[Row]) -> Row:
    ms = [row["ms"] for row in found]
    return {"median_ms": round(score.percentile(ms, 50)), "p95_ms": round(score.percentile(ms, 95)), "count": len(ms)}


def memory(found: list[Row]) -> Row:
    return {row["model"]: row["memory_mb"] for row in found if "memory_mb" in row}


def speech(model: str, options: argparse.Namespace) -> Row:
    out = OUT / f"{options.name}.{model}.{options.device_file}.speech.jsonl"
    if model.startswith("server-"):
        server_speech(model.removeprefix("server-"), options, out)
    else:
        app("speech", options.store, options.device, model, DATA / "clips.tsv", out)
    found = rows(out)
    clips = [row for row in found if "clip" in row]
    references = {row[0]: row[3] for row in table(DATA / "clips.tsv")}
    by_language = {
        code: score.error_rate([(references[r["clip"]], r["text"]) for r in clips if r["language"] == code], code)
        for code in dict.fromkeys(r["language"] for r in clips)
    }
    return {
        "kind": "speech",
        "error_rate": by_language,
        **times(clips),
        "memory_mb": memory(found),
        "times_faster_than_speech": round(sum(r["seconds"] for r in clips) / (sum(r["ms"] for r in clips) / 1000), 1),
    }


def translation(model: str, options: argparse.Namespace) -> Row:
    work = [(source, target, OUT / f"{options.name}.{model}.{options.device_file}.{source}-{target}.jsonl") for source, target in PAIRS]
    if model.startswith("server-"):
        asyncio.run(server_translation(model.removeprefix("server-"), options, work))
    else:
        for source, target, out in work:
            listed = OUT / f"{source}-{target}.tsv"
            write_table(listed, ((n, source, text) for n, text, _ in sentences(source, target)))
            app("translate", options.store, options.device, model, listed, target, out)
    result: Row = {"kind": "translation", "chrf": {}}
    everything: list[Row] = []
    for source, target, out in work:
        found = rows(out)
        everything += found
        answers = {row["sentence"]: row["text"] for row in found if "sentence" in row}
        result["chrf"][f"{source}-{target}"] = score.chrf([(reference, answers[n]) for n, _, reference in sentences(source, target)])
    return {**result, **times([r for r in everything if "ms" in r]), "memory_mb": memory(everything)}


def live(options: argparse.Namespace) -> Row:
    clips = OUT.parent / "live.tsv"
    write_table(clips, [row for row in table(DATA / "clips.tsv") if row[1] == "en"][:LIVE_CLIPS])
    out = OUT / f"{options.name}.live.{options.device_file}.jsonl"
    app("live", options.store, options.device, options.live_speech, options.live_translation, clips, "ko", out)
    found = rows(out)
    return {
        "kind": "live",
        "speech": options.live_speech,
        "translation": options.live_translation,
        "memory_mb": memory(found),
        "text": times([r for r in found if r.get("kind") == "text"]),
        "translated": times([r for r in found if r.get("kind") == "translation"]),
        "notices": sorted({r["code"] for r in found if r.get("kind") == "notice"}),
    }


def hardware() -> Row:
    ask = """$p = Get-CimInstance Win32_Processor; $s = Get-CimInstance Win32_ComputerSystem
        @{ processor = $p.Name.Trim(); cores = $p.NumberOfCores; memory_gb = [math]::Round($s.TotalPhysicalMemory / 1GB)
           graphics = @(Get-CimInstance Win32_VideoController | ForEach-Object Name) } | ConvertTo-Json"""
    answer = subprocess.run(["powershell", "-NoProfile", "-Command", ask], capture_output=True, text=True, check=True)
    return {**json.loads(answer.stdout), "windows": platform.version()}


def measure(what: str, options: argparse.Namespace) -> Row:
    if what == "live":
        return live(options)
    return speech(what, options) if what.startswith("speech-") or what in ("server-small", "server-turbo") else translation(what, options)


def whole(path: str) -> Path:
    """The programs that are started run in folders of their own."""
    return Path(path).resolve()


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("what", nargs="+", help="model names, and live")
    parser.add_argument("--name", required=True, help="of this PC, for the file with the results")
    parser.add_argument("--device", default="cpu", help="cpu, or the name of a graphics card (a wrong name lists them)")
    parser.add_argument("--store", type=whole, default=DATA / "store", help="folder with the app's models")
    parser.add_argument("--server-models", type=whole, help="folder with the server's models (default: models of this copy)")
    parser.add_argument("--llama-server", type=whole, help="program for the server's translation model (default: the one in runtime)")
    parser.add_argument("--live-speech", default="speech-nano")
    parser.add_argument("--live-translation", default="translate-small")
    options = parser.parse_args()
    options.device_file = "".join(c if c.isalnum() else "-" for c in options.device)
    OUT.mkdir(parents=True, exist_ok=True)
    path = HERE / "results" / f"{options.name}.json"
    report: Row = json.loads(path.read_text(encoding="utf-8")) if path.exists() else {"results": []}
    for what in options.what:
        result = {"what": what, "device": options.device, "date": datetime.date.today().isoformat(), **measure(what, options)}
        report = {
            "hardware": hardware(),
            "material": "FLEURS test set, commit 70bb2e8, first clips of each language",
            "results": [r for r in report["results"] if (r["what"], r["device"]) != (what, options.device)] + [result],
        }
        path.parent.mkdir(exist_ok=True)
        path.write_text(json.dumps(report, ensure_ascii=False, indent=1) + "\n", encoding="utf-8", newline="\n")
        print(json.dumps(result, ensure_ascii=False))


if __name__ == "__main__":
    main()
