"""Gets the test material: sentences of FLEURS, read aloud and written down, in several languages.

  server\\.venv\\Scripts\\python.exe bench\\fetch.py            # 50 clips per language into bench\\data, about 100 MB to transfer

FLEURS is by Google, CC BY 4.0: https://huggingface.co/datasets/google/fleurs. Its sentences are those of FLORES-101 (CC BY-SA 4.0), so the
same number is the same sentence in every language, which gives the references for translation. The commit is fixed, and the clips are
the first ones of the test set, so everybody gets the same.
"""

import argparse
import csv
import io
import os
import struct
import tarfile
import wave
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import httpx
import numpy as np
import truststore

BASE = "https://huggingface.co/datasets/google/fleurs/resolve/70bb2e84b976b7e960aa89f1c648e09c59f894dd/data"
LANGUAGES = {"en": "en_us", "ko": "ko_kr", "ja": "ja_jp", "zh": "cmn_hans_cn"}


class Stream(io.RawIOBase):
    """A download as a file, so that only the beginning of a large archive is transferred."""

    def __init__(self, blocks: object) -> None:
        self.blocks, self.rest = blocks, b""

    def readable(self) -> bool:
        return True

    def readinto(self, target: memoryview) -> int:  # type: ignore[override]
        while not self.rest:
            self.rest = next(self.blocks, None)  # type: ignore[call-overload]
            if self.rest is None:
                self.rest = b""
                return 0
        n = min(len(target), len(self.rest))
        target[:n], self.rest = self.rest[:n], self.rest[n:]
        return n


def pcm(data: bytes) -> bytes:
    """16-bit samples of a clip; FLEURS has 32-bit float."""
    channels, rate, bits = struct.unpack("<HI6xH", data[(at := data.index(b"fmt ") + 10) : at + 14])
    if (channels, rate) != (1, 16000):
        raise ValueError(f"unexpected sound format: {channels} channels, {rate} Hz")
    raw = data[data.index(b"data") + 8 :]
    raw = raw[: len(raw) // (bits // 8) * (bits // 8)]
    return raw if bits == 16 else (np.clip(np.frombuffer(raw, "<f4"), -1, 1) * 32767).astype("<i2").tobytes()


def fetch(language: str, count: int, folder: Path) -> list[tuple[str, str, str, str]]:
    name = LANGUAGES[language]
    with httpx.Client(follow_redirects=True, timeout=60) as client:
        table = client.get(f"{BASE}/{name}/test.tsv").raise_for_status().text
        (folder / f"{language}.sentences.tsv").write_text(table, encoding="utf-8", newline="\n")
        rows = {row[1]: row for row in csv.reader(table.splitlines(), delimiter="\t", quoting=csv.QUOTE_NONE) if len(row) > 2}
        clips = []
        with client.stream("GET", f"{BASE}/{name}/audio/test.tar.gz") as answer:
            answer.raise_for_status()
            with tarfile.open(fileobj=io.BufferedReader(Stream(answer.iter_raw(1 << 18))), mode="r|gz") as archive:
                for member in archive:
                    row = rows.get(os.path.basename(member.name))
                    if not row or not member.isfile():
                        continue
                    path = folder / f"{language}_{len(clips):03d}.wav"
                    with wave.open(str(path), "wb") as w:
                        w.setparams((1, 2, 16000, 0, "NONE", ""))
                        w.writeframes(pcm(archive.extractfile(member).read()))  # type: ignore[union-attr]
                    clips.append((path.name, language, row[0], row[2]))
                    if len(clips) == count:
                        break
    print(f"{language}: {len(clips)} clips")
    return clips


def main() -> None:
    truststore.inject_into_ssl()
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--count", type=int, default=50, help="clips per language")
    parser.add_argument("--languages", nargs="+", choices=LANGUAGES, default=list(LANGUAGES))
    options = parser.parse_args()
    folder = Path(__file__).parent / "data"
    folder.mkdir(exist_ok=True)
    with ThreadPoolExecutor(4) as pool:
        found = [row for rows in pool.map(lambda code: fetch(code, options.count, folder), options.languages) for row in rows]
    (folder / "clips.tsv").write_text("".join("\t".join(row) + "\n" for row in found), encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
