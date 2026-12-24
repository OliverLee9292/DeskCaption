"""The translation model runs in llama-server, a separate program that this module starts, watches and stops."""

import asyncio
import contextlib
import logging
import os
import re
import secrets
import socket
import subprocess
import sys
import time
from pathlib import Path
from typing import Any

import httpx

from .messages import tr

log = logging.getLogger("deskcaption")

TESTED_BUILD = 13368  # the options below are known to work from here on
SAFE_SLEEP_BUILD = 12340  # older builds can crash or lose a request while going to sleep (CVE-2026-43631, CVE-2026-43632)
CONTEXT = 2048  # tokens per translation, for the prompt and the answer
LOAD_LIMIT = 600.0  # seconds; 5 GB from a busy hard disk take minutes
ANSWER_LIMIT, ANSWER_LIMIT_PROCESSOR = 30.0, 60.0  # seconds; a caption takes about 1 on a card
WAKE_LIMIT = 180.0  # seconds until the model is back after it slept: 3 from memory, up to 46 measured from a hard disk
PROBE = 0.5  # seconds to wait for an answer while it starts; Windows takes 2 s to say that nobody listens yet
RETRY_AFTER = (1, 2, 5, 15, 30)  # seconds; a card that is restarted too quickly after a crash can stop Windows
STABLE = 600  # seconds of work after which earlier crashes no longer count
EXIT_REASONS = {
    0xC0000135: "a Windows component is missing; install the Visual C++ runtime: https://aka.ms/vc14/vc_redist.x64.exe",
    0xC000001D: "this processor lacks an instruction the program needs",
    0xC0000005: "it crashed, often because of an old graphics driver",
}


class LlamaError(Exception):
    pass


def build_number(exe: Path) -> int:
    """The build of a llama-server program, 0 when it does not say (some other projects ship their own)."""
    try:
        answer = subprocess.run(
            [str(exe), "--version"],
            capture_output=True,
            text=True,
            errors="replace",
            timeout=60,
            stdin=subprocess.DEVNULL,
            env=_environment(exe.parent),
            creationflags=_NO_WINDOW,
        )
    except (OSError, subprocess.SubprocessError):
        return 0
    # "version: 1.2.0-dev (build 13368, commit ...)", in older ones "version: 12340 (commit)"
    found = re.search(r"version: .*\(build (\d+)|version: (\d+) \(", answer.stdout + answer.stderr)
    return int(found[1] or found[2]) if found else 0


class LlamaServer:
    def __init__(
        self,
        exe: Path,
        model: Path,
        log_file: Path,
        *,
        dll_dir: Path | None = None,
        device: str = "",
        parallel: int = 6,
        port: int = 0,
        idle_sec: float = 0,
    ) -> None:
        self.exe, self.model, self.log_file, self.dll_dir = exe, model, log_file, dll_dir or exe.parent
        self.device, self.parallel, self.fixed_port, self.idle_sec = device, parallel, port, idle_sec
        self.proc: subprocess.Popen[bytes] | None = None
        self.answer_limit = ANSWER_LIMIT_PROCESSOR if device == "none" else ANSWER_LIMIT
        self.client = httpx.AsyncClient(timeout=httpx.Timeout(self.answer_limit, connect=1), trust_env=False)  # on this PC: no proxy
        self._loaded = False
        self._build: int | None = None
        self._starting: asyncio.Task[None] | None = None
        self._starts_failed = self._answers_failed = 0
        self._started_at = 0.0
        self._last_used = 0.0
        self.problem = ""  # why the last start failed

    @property
    def running(self) -> bool:
        return self._loaded and self.proc is not None and self.proc.poll() is None

    @property
    def awake(self) -> bool:
        """Best estimate of whether the model is loaded; llama-server unloads it after idle_sec without requests."""
        return self.running and (not self.sleeps or time.monotonic() - self._last_used < 0.95 * self.idle_sec)

    @property
    def sleeps(self) -> bool:
        """Whether it unloads the model at all. On the processor there is nothing to make room for."""
        return bool(self.idle_sec) and self.device != "none" and (self._build or 0) >= SAFE_SLEEP_BUILD

    async def ready(self, once: bool = False) -> None:
        """Returns when the program runs. Starts it if needed, as often as it takes: limit the time from outside. Or once."""
        while not self.running:
            if once and self._starts_failed:
                raise LlamaError(self.problem)
            if self._starting is None or self._starting.done():
                self._starting = asyncio.create_task(self._start())
            await asyncio.shield(self._starting)

    async def post(self, body: dict[str, Any], limit: float = 0) -> dict[str, Any]:
        """One chat completion. If the program died or hangs, it is replaced and asked once more. It hangs when there is no answer in
        limit seconds, or in answer_limit without one."""
        limit = limit or self.answer_limit
        for last_try in (False, True):
            await self.ready()
            asked, hangs = self.proc, False
            try:
                answer = await self.client.post("/v1/chat/completions", json=body, timeout=httpx.Timeout(limit, connect=1))
                if answer.status_code < 500:
                    self._answers_failed = 0
                    self._last_used = time.monotonic()
                    if answer.status_code != 200:
                        raise LlamaError(tr("llama-server refused a request: {}", answer.status_code))
                    result: dict[str, Any] = answer.json()
                    return result
                problem = f"answered {answer.status_code}"
            except httpx.TransportError as e:
                hangs = isinstance(e, httpx.ReadTimeout)
                problem = f"gave no answer in {limit:.0f} s" if hangs else type(e).__name__
            if asked is self.proc:  # otherwise another request has already replaced it
                self._answers_failed += 1
                log.warning("llama-server %s", problem)
                # after a lost graphics card it can stay up and answer errors, so two failures in a row are enough
                if not self.running or hangs or self._answers_failed >= 2 or last_try:
                    await asyncio.to_thread(self._kill)
        raise LlamaError(f"llama-server {problem}")

    async def stop(self) -> None:
        if self._starting:
            self._starting.cancel()
            await asyncio.wait([self._starting])
        await asyncio.to_thread(self._kill)
        await self.client.aclose()

    # ---------------- the process ----------------

    async def _start(self) -> None:
        """One attempt, after the waiting time that earlier failures ask for. Problems go to the log."""
        if self._started_at:  # it was running before
            self._starts_failed = 0 if time.monotonic() - self._started_at > STABLE else self._starts_failed + 1
            self._started_at = 0.0
        if self._starts_failed:
            wait = RETRY_AFTER[min(self._starts_failed, len(RETRY_AFTER)) - 1]
            log.warning("starting llama-server again in %d s", wait)
            await asyncio.sleep(wait)
        begun = time.monotonic()
        try:
            await self._launch()
            self._loaded = True
            self._started_at = self._last_used = time.monotonic()
            self._answers_failed = 0
            log.info("translation model loaded in %.1f s", self._started_at - begun)
        except (LlamaError, OSError) as e:
            self._starts_failed += 1
            self.problem = str(e)
            log.error("llama-server did not start: %s", e)
        finally:
            if not self._loaded:
                await asyncio.to_thread(self._kill)

    async def _launch(self) -> None:
        if self._build is None:
            self._build = await asyncio.to_thread(build_number, self.exe)
            if self._build < TESTED_BUILD:
                log.warning(
                    "%s is not llama.cpp b%d, which this server is tested with; get it with: deskcaption-server setup",
                    self.exe.name,
                    TESTED_BUILD,
                )
        port, key = self.fixed_port or _free_port(), secrets.token_urlsafe(32)
        self.client.base_url = httpx.URL(f"http://127.0.0.1:{port}")
        self.client.headers["Authorization"] = f"Bearer {key}"
        with contextlib.suppress(OSError):  # keeps the log of a crash; missing, or open in another program: then we add to it
            os.replace(self.log_file, self.log_file.with_suffix(".previous.log"))
        self.proc = self._spawn(port, key)
        async with asyncio.timeout(LOAD_LIMIT) as limit:
            with contextlib.suppress(TimeoutError):
                while not await self._answers():
                    code = self.proc.poll()
                    if code is not None:
                        reason = EXIT_REASONS.get(code & 0xFFFFFFFF, f"exit code {code}")
                        raise LlamaError(tr("it ended at once: {}. See {}", reason, self.log_file))
                    await asyncio.sleep(PROBE / 2)
        if limit.expired():
            raise LlamaError(tr("the model was not loaded in {:.0f} s. See {}", LOAD_LIMIT, self.log_file))

    def _spawn(self, port: int, key: str) -> "subprocess.Popen[bytes]":
        with open(self.log_file, "ab") as output:
            proc = subprocess.Popen(
                self._command(port),
                cwd=self.dll_dir,
                env={**_environment(self.dll_dir, self.exe.parent), "LLAMA_API_KEY": key},
                stdin=subprocess.DEVNULL,
                stdout=output,
                stderr=subprocess.STDOUT,
                creationflags=_NO_WINDOW,
            )
        _end_with_us(proc)
        return proc

    async def _answers(self) -> bool:
        """Loaded, and really the program we started: Windows lets two programs listen on one port, and a leftover one would
        not know today's key."""
        try:
            patience = httpx.Timeout(5, connect=PROBE)
            if (await self.client.get("/health", timeout=patience)).status_code != 200:
                return False
            with_key = await self.client.get("/props", timeout=patience)
            without = await self.client.get("/props", timeout=patience, headers={"Authorization": ""})
        except httpx.TransportError:
            return False
        if with_key.status_code != 200 or without.status_code != 401:
            raise LlamaError(tr("another llama-server already uses the port (llm_port)"))
        return True

    def _command(self, port: int) -> list[str]:
        command = [
            str(self.exe),
            "-m",
            str(self.model),
            "--host",
            "127.0.0.1",
            "--port",
            str(port),
            "-np",
            str(self.parallel),
            "-c",
            str(self.parallel * CONTEXT),
            "--jinja",
            "--no-mmproj",
        ]
        command += ["--device", "none", "-ngl", "0"] if self.device == "none" else ["-ngl", "99", "-fa", "on"]
        if self.device not in ("", "none"):
            command += ["--device", self.device, "-sm", "none"]
        build = self._build or 0
        if build >= TESTED_BUILD:
            command += [
                "--no-ui",
                "--no-slots",
                "--offline",
                "--cors-origins",
                "localhost",
                "-cram",
                "0",
                "-lv",
                "2",
            ]  # log warnings and errors
        if self.sleeps:
            command += ["--sleep-idle-seconds", str(int(self.idle_sec))]
        return command

    def _kill(self) -> None:
        self._loaded = False
        if self.proc and self.proc.poll() is None:
            self.proc.terminate()
            try:
                self.proc.wait(timeout=10)
            except subprocess.TimeoutExpired:
                self.proc.kill()


_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def _environment(*dll_dirs: Path) -> dict[str, str]:
    """Without the settings of another llama.cpp on this PC, which would change ours."""
    kept = {k: v for k, v in os.environ.items() if not k.upper().startswith("LLAMA_") and k.upper() != "GGML_BACKEND_PATH"}
    kept["PATH"] = os.pathsep.join([*map(str, dll_dirs), kept.get("PATH", "")])
    return kept


def _free_port() -> int:
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        port: int = s.getsockname()[1]
        return port


_job: int | None = None


def _end_with_us(proc: "subprocess.Popen[bytes]") -> None:
    """Windows: a job object ends the child when this process ends for any reason, so nothing is left on the graphics card.
    Elsewhere the normal stop has to do."""
    global _job
    if sys.platform != "win32":
        return
    import ctypes
    from ctypes import wintypes

    class Limits(ctypes.Structure):  # JOBOBJECT_EXTENDED_LIMIT_INFORMATION; only the flags are used
        _fields_ = (
            ("times", ctypes.c_int64 * 2),
            ("flags", wintypes.DWORD),
            ("sizes", ctypes.c_size_t * 2),
            ("processes", wintypes.DWORD),
            ("affinity", ctypes.c_size_t),
            ("classes", wintypes.DWORD * 2),
            ("io", ctypes.c_uint64 * 6),
            ("memory", ctypes.c_size_t * 4),
        )

    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.CreateJobObjectW.restype = k32.OpenProcess.restype = wintypes.HANDLE
    if _job is None:
        _job = k32.CreateJobObjectW(None, None)
        limits = Limits(flags=0x2000 | 0x400)  # KILL_ON_JOB_CLOSE, DIE_ON_UNHANDLED_EXCEPTION (no error window)
        k32.SetInformationJobObject(wintypes.HANDLE(_job), 9, ctypes.byref(limits), ctypes.sizeof(limits))
    handle = k32.OpenProcess(0x0101, False, proc.pid)  # PROCESS_SET_QUOTA | PROCESS_TERMINATE
    if not k32.AssignProcessToJobObject(wintypes.HANDLE(_job), wintypes.HANDLE(handle)):
        log.warning("llama-server would stay behind after a crash of this server (Windows error %d)", ctypes.get_last_error())
    k32.CloseHandle(wintypes.HANDLE(handle))
