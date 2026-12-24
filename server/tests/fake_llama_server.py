"""Behaves like llama-server where our code depends on it. The last argument says what goes wrong:
ok, crash (at the start), other (does not know our key), dies (at the first request), errors (after the first request),
hangs (gives no answer in the first process, a second one works; the name of a file for this goes before it),
slow (takes a second for the first answer, as a model that is read from a hard disk again)."""

import json
import os
import sys
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

port, behavior = int(sys.argv[sys.argv.index("--port") + 1]), sys.argv[-1]
key = f"Bearer {os.environ['LLAMA_API_KEY']}"
asked = 0
hanging = behavior == "hangs" and not os.path.exists(sys.argv[-2])
if hanging:
    open(sys.argv[-2], "w").close()


class Handler(BaseHTTPRequestHandler):
    def answer(self, code: int, body: object) -> None:
        data = json.dumps(body).encode()
        self.send_response(code)
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_GET(self) -> None:
        known = self.headers.get("Authorization") == key or behavior == "other"
        self.answer(200 if known or self.path == "/health" else 401, {})

    def do_POST(self) -> None:
        global asked
        asked += 1
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if behavior == "dies" or body.get("die"):
            os._exit(3)
        if hanging:
            time.sleep(60)
        if behavior == "slow" and asked == 1:
            time.sleep(1)
        if behavior == "errors" and asked > 1:
            self.answer(500, {})
        elif body.get("bad"):
            self.answer(400, {})
        else:
            self.answer(200, {"choices": [{"message": {"content": f"{os.getpid()}"}}]})

    def log_message(self, *_: object) -> None:
        pass


if behavior == "crash":
    sys.exit(7)
ThreadingHTTPServer(("127.0.0.1", port), Handler).serve_forever()
