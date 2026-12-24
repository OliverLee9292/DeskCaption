"""What this PC has, and which models and programs suit it."""

import os
import shutil
import socket
import subprocess
import sys
from collections.abc import Callable
from dataclasses import dataclass, field
from pathlib import Path
from typing import Any

from .messages import tr


@dataclass(frozen=True)
class Gpu:
    name: str
    driver: tuple[int, ...]
    compute: float  # CUDA compute capability: 6 Pascal, 7.5 Turing, 8.6 RTX 30, 8.9 RTX 40, 12 RTX 50
    total_mb: int
    free_mb: int

    @property
    def driver_text(self) -> str:
        return ".".join(map(str, self.driver))


@dataclass(frozen=True)
class Hardware:
    gpu: Gpu | None
    memory_gb: float
    cores: int
    windows: bool = os.name == "nt"


@dataclass
class Choice:
    speech: str  # package ids, see catalog.py
    translation: str
    llama: str
    device: str = "cuda"  # or "cpu", for both models
    compute: str = ""  # speech_compute in the settings
    parallel: int = 6
    notes: list[str] = field(default_factory=list)  # for the administrator


def read(run: Callable[..., Any] = subprocess.run) -> Hardware:
    return Hardware(read_gpu(run), _memory_gb(), os.cpu_count() or 1)


def read_gpu(run: Callable[..., Any] = subprocess.run) -> Gpu | None:
    """The NVIDIA card with the most memory, from nvidia-smi, which comes with the driver."""
    query = "name,driver_version,compute_cap,memory.total,memory.free"
    try:
        answer = run(["nvidia-smi", f"--query-gpu={query}", "--format=csv,noheader,nounits"], capture_output=True, text=True, timeout=20)
    except (OSError, subprocess.SubprocessError):
        return None
    cards = []
    for line in answer.stdout.splitlines() if answer.returncode == 0 else []:
        try:
            name, driver, compute, total, free = (part.strip() for part in line.rsplit(",", 4))
            cards.append(Gpu(name, tuple(int(n) for n in driver.split(".")), float(compute), int(total), int(free)))
        except ValueError:  # "[N/A]" for a card that is switched off or shared out
            continue
    return max(cards, key=lambda card: card.total_mb, default=None)


def choose(hw: Hardware) -> Choice:
    """A suggestion from the hardware list; the test at the end of setup decides whether it works."""
    gpu = hw.gpu
    if gpu and gpu.driver < (528,):
        return _processor(hw, tr("The driver of the {} is too old for speech recognition. Update it and run setup again.", gpu.name))
    if gpu and gpu.total_mb < 3500:
        return _processor(hw, tr("The {} has too little memory ({} MB) for both models.", gpu.name, gpu.total_mb))
    if not gpu:
        return _processor(hw, tr("No NVIDIA card was found (nvidia-smi gives no answer). Cards of other makers are not used by setup."))

    notes = []
    if gpu.driver >= (580,) and gpu.compute >= 7.5:
        llama = "llama-cuda-13.5"
    elif gpu.driver >= (551, 61) and gpu.compute < 10:
        llama = "llama-cuda-12.4"
    else:  # the CUDA 12.4 program does not know RTX 50 cards
        llama = "llama-vulkan"
        notes.append(
            tr("Translation uses Vulkan because of the graphics driver. Driver 580 or newer is faster; run setup again after an update.")
        )
    choice = Choice("turbo", "gemma" if gpu.total_mb >= 7500 else "hy-mt3", llama, notes=notes)
    if gpu.compute < 7:
        choice.compute = "int8"  # these cards are slow with the smaller number formats
    elif gpu.total_mb < 5500:
        choice.compute = "int8_float16"
    needed = memory_needed(choice.compute, choice.translation)
    if gpu.free_mb < needed:
        notes.append(
            tr(
                "Only {} of {} MB graphics memory are free and the models need about {}. Close other programs that use the card, "
                "or captions will be very slow.",
                gpu.free_mb,
                gpu.total_mb,
                needed,
            )
        )
    return choice


def _processor(hw: Hardware, why: str) -> Choice:
    notes = [
        why,
        tr(
            "Everything runs on the processor. That is enough for one or two PCs, with captions some seconds late and simpler "
            "models. For a team, use a PC with an NVIDIA card with 8 GB or more."
        ),
    ]
    if hw.memory_gb < 7.5:
        notes.append(tr("This PC has {:.0f} GB of memory; 8 GB is the least.", hw.memory_gb))
    return Choice("small", "hy-mt3", "llama-vulkan", device="cpu", parallel=2, notes=notes)


def memory_needed(speech_compute: str, translation_model: str) -> int:
    """MB on the graphics card. Measured: 6302 for turbo and Gemma, 5274 with int8, 3316 for small and Hy-MT3."""
    return (1600 if "int8" in speech_compute else 2400) + (1900 if "hy-mt" in translation_model.lower() else 3900)


def free_bytes(folder: Path) -> int:
    while not folder.exists():
        folder = folder.parent
    return shutil.disk_usage(folder).free


def lan_address() -> str:
    """The address of the network card that leads out of this PC. Connecting a UDP socket sends nothing."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        try:
            s.connect(("192.0.2.1", 9))
            return str(s.getsockname()[0])
        except OSError:
            return ""


def _memory_gb() -> float:
    if sys.platform != "win32":
        return os.sysconf("SC_PAGE_SIZE") * os.sysconf("SC_PHYS_PAGES") / 2**30
    import ctypes

    class Status(ctypes.Structure):  # MEMORYSTATUSEX
        _fields_ = (("length", ctypes.c_uint32), ("load", ctypes.c_uint32), ("total", ctypes.c_uint64), ("others", ctypes.c_uint64 * 6))

    status = Status(length=ctypes.sizeof(Status))
    ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status))
    return float(status.total) / 2**30
