"""Load test: simulated PCs play audio files to the server in real time, as the app does.

  server\\.venv\\Scripts\\python.exe scripts\\loadtest.py 8 120 speech1.wav speech2.mp3 --invite CODE

8 PCs for 120 seconds. Each starts with another file. Make a code with: deskcaption-server invite --name loadtest
Prints the number of messages of each kind and the time from a finished sentence to its translation. Ends with code 1 if a PC
was refused, lost its connection or got no captions. --save FILE keeps the texts for a look at their quality.
"""

import argparse
import asyncio
import contextlib
import hashlib
import json
import ssl
import statistics
import sys
import time
from collections import Counter
from pathlib import Path
from typing import Any

import av
import numpy as np
import websockets

from deskcaption_server.invites import decode

RATE, STEP = 16000, 1600  # 100 ms per message, like the app


def load(file: str) -> np.ndarray:
    """Any audio file, as loud as the app's automatic gain makes it, with a pause at the end."""
    with av.open(file) as container:
        resampler = av.AudioResampler(format="fltp", layout="mono", rate=RATE)
        frames = [part for frame in container.decode(audio=0) for part in resampler.resample(frame)] + resampler.resample(None)
    sound = np.concatenate([frame.to_ndarray()[0] for frame in frames])
    sound = sound * min(1000.0, 0.5 / max(float(np.abs(sound).max()), 1e-5))
    return np.concatenate([sound * 32767, np.zeros(RATE)]).astype("<i2")


class Pc:
    def __init__(self, number: int, options: argparse.Namespace, server: dict[str, Any], sounds: list[np.ndarray]) -> None:
        self.number, self.options, self.server = number, options, server
        self.sound = np.resize(np.concatenate(sounds[number % len(sounds) :] + sounds[: number % len(sounds)]), int(options.seconds * RATE))
        self.counts: Counter[str] = Counter()
        self.finals: dict[int, tuple[str, float]] = {}
        self.pairs: list[dict[str, Any]] = []
        self.problem = ""
        self.answered = asyncio.Event()

    async def run(self) -> None:
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
        context.check_hostname, context.verify_mode = False, ssl.CERT_NONE  # compared with the one in the invite below
        try:
            async with websockets.connect(f"wss://{self.server['h']}:{self.server['p']}/ws", ssl=context, compression=None) as ws:
                certificate = ws.transport.get_extra_info("ssl_object").getpeercert(binary_form=True)
                if hashlib.sha256(certificate).hexdigest().upper() != self.server["c"].upper():
                    raise ConnectionError("this is not the server of the invite code")
                await ws.send(
                    json.dumps(
                        {
                            "type": "hello",
                            "token": self.server["t"],
                            "client": f"loadtest-{self.number}",
                            "app_version": "loadtest",
                            "translate": not self.options.no_translation,
                            "target": self.options.target,
                        }
                    )
                )
                reading = asyncio.create_task(self.read(ws))
                begun = time.monotonic()
                for at in range(0, len(self.sound), STEP):
                    await asyncio.sleep(begun + at / RATE - time.monotonic())
                    await ws.send(self.sound[at : at + STEP].tobytes())
                await ws.send(bytes(2 * RATE))
                await asyncio.sleep(self.options.wait)
                with contextlib.suppress(TimeoutError):
                    await asyncio.wait_for(self.answered.wait(), self.options.patience)
                reading.cancel()
        except (OSError, websockets.WebSocketException) as e:
            self.problem = self.problem or f"{type(e).__name__}: {e}"
        self.problem = self.problem or self.missing()

    def missing(self) -> str:
        if not any(text for text, _ in self.finals.values()):
            return "no captions"
        return "" if self.pairs or self.options.no_translation else "captions, but no translations"

    async def read(self, ws: websockets.ClientConnection) -> None:
        async for raw in ws:
            message = json.loads(raw)
            kind = message["type"]
            self.counts[kind + (f" {message['code']}" if "code" in message else "")] += 1
            if kind == "final":
                self.finals[message["id"]] = message["text"], time.monotonic()
            elif kind == "translation":
                said = [self.finals[i] for i in message["ids"]]
                self.pairs.append(
                    {
                        "text": " ".join(text for text, _ in said),
                        "translation": message["text"],
                        "ms": round((time.monotonic() - said[-1][1]) * 1000),
                    }
                )
            elif kind == "error" and message["code"] != "translate":
                self.problem = message["message"]
            if self.problem or not self.missing():
                self.answered.set()


async def run_all(pcs: list[Pc]) -> None:
    await asyncio.gather(*(pc.run() for pc in pcs))


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("pcs", type=int)
    parser.add_argument("seconds", type=float)
    parser.add_argument("audio", nargs="+")
    parser.add_argument("--invite", required=True, help="invite code, or a file with one")
    parser.add_argument("--target", help="language code (default: the server's)")
    parser.add_argument("--no-translation", action="store_true")
    parser.add_argument("--wait", type=float, default=6, help="seconds to wait for the last answers")
    parser.add_argument("--patience", type=float, default=0, help="seconds to wait for a first answer, on a PC too slow for this many")
    parser.add_argument("--save", type=Path, metavar="FILE")
    options = parser.parse_args()
    server = decode(Path(options.invite).read_text(encoding="utf-8") if Path(options.invite).is_file() else options.invite)
    if not server:
        parser.error("--invite: there is no complete invite code in it")
    sounds = [load(file) for file in options.audio]
    pcs = [Pc(number, options, server, sounds) for number in range(options.pcs)]
    asyncio.run(run_all(pcs))

    for pc in pcs:
        counts = ", ".join(f"{n} {kind}" for kind, n in sorted(pc.counts.items()))
        print(f"PC {pc.number}: {counts}" + (f"  PROBLEM: {pc.problem}" if pc.problem else ""))
    times = [pair["ms"] for pc in pcs for pair in pc.pairs]
    if len(times) > 1:
        percent = statistics.quantiles(times, n=20, method="inclusive")
        print(
            f"finished sentence to translation: median {statistics.median(times):.0f} ms, 95 % within {percent[-1]:.0f} ms, "
            f"longest {max(times)} ms, {len(times)} translations"
        )
    if options.save:
        options.save.write_text(json.dumps([pc.pairs for pc in pcs], ensure_ascii=False, indent=1), encoding="utf-8")
    return any(pc.problem for pc in pcs)


if __name__ == "__main__":
    sys.exit(main())
