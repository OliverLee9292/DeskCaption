import sys
from pathlib import Path
from types import SimpleNamespace
from typing import Any

import pytest

from deskcaption_server import hardware, messages
from deskcaption_server.hardware import Gpu, Hardware, choose

read_gpu = hardware.read_gpu  # the real one; conftest replaces it


def smi(*lines: str, code: int = 0) -> Any:
    return lambda *_, **__: SimpleNamespace(returncode=code, stdout="\n".join(lines) + "\n")


def test_the_card_with_the_most_memory_is_used() -> None:
    found = read_gpu(smi("NVIDIA GeForce RTX 4060, 581.29, 8.9, 8188, 7900", "NVIDIA RTX A6000, 581.29, 8.6, 49140, 48000"))
    assert found == Gpu("NVIDIA RTX A6000", (581, 29), 8.6, 49140, 48000)
    assert found.driver_text == "581.29"


def test_no_usable_answer() -> None:
    def absent(*_: object, **__: object) -> None:
        raise FileNotFoundError

    assert read_gpu(absent) is None
    assert read_gpu(smi("NVIDIA-SMI has failed", code=9)) is None
    assert read_gpu(smi("NVIDIA T4G, [N/A], 8.6, [N/A], 100", "")) is None


@pytest.mark.parametrize(
    ("card", "driver", "compute", "memory", "llama", "speech_compute", "translation"),
    [
        ("RTX 5080", (581, 29), 12.0, 16303, "llama-cuda-13.5", "", "gemma"),
        ("RTX 5080", (572, 16), 12.0, 16303, "llama-vulkan", "", "gemma"),  # CUDA 12.4 does not know this card
        ("RTX 4090", (580,), 8.9, 24564, "llama-cuda-13.5", "", "gemma"),
        ("RTX 3060", (551, 61), 8.6, 12288, "llama-cuda-12.4", "", "gemma"),
        ("RTX 3060", (551, 60), 8.6, 12288, "llama-vulkan", "", "gemma"),
        ("RTX 2080", (591, 1), 7.5, 8192, "llama-cuda-13.5", "", "gemma"),
        ("RTX 2060", (591, 1), 7.5, 6144, "llama-cuda-13.5", "", "hy-mt3"),
        ("GTX 1650", (591, 1), 7.5, 4096, "llama-cuda-13.5", "int8_float16", "hy-mt3"),
        ("GTX 1080", (582, 0), 6.1, 8192, "llama-cuda-12.4", "int8", "gemma"),
    ],
)
def test_what_suits_a_card(
    card: str, driver: tuple[int, ...], compute: float, memory: int, llama: str, speech_compute: str, translation: str
) -> None:
    choice = choose(Hardware(Gpu(card, driver, compute, memory, memory), 32, 16))
    assert (choice.device, choice.speech) == ("cuda", "turbo")
    assert (choice.llama, choice.compute, choice.translation) == (llama, speech_compute, translation)


@pytest.mark.parametrize(
    ("gpu", "why"),
    [
        (None, "No NVIDIA card"),
        (Gpu("GTX 1050", (591, 1), 6.1, 2048, 2000), "too little memory"),
        (Gpu("RTX 3060", (472, 12), 8.6, 12288, 12000), "too old"),
    ],
)
def test_without_a_suitable_card_the_processor_is_used_with_a_warning(gpu: Gpu | None, why: str) -> None:
    choice = choose(Hardware(gpu, 6, 8))
    assert (choice.device, choice.speech, choice.translation, choice.llama) == ("cpu", "small", "hy-mt3", "llama-vulkan")
    assert why in choice.notes[0]
    assert "one or two PCs" in choice.notes[1]
    assert "8 GB is the least" in choice.notes[2]


def test_a_full_card_is_mentioned() -> None:
    choice = choose(Hardware(Gpu("RTX 5080", (595, 40), 12.0, 16303, 444), 64, 20))
    assert "Only 444 of 16303 MB" in choice.notes[0]


def test_this_pc(tmp_path: Path) -> None:
    hw = hardware.read(smi())
    assert hw.memory_gb > 0.5 and hw.cores >= 1
    assert hardware.free_bytes(tmp_path / "not" / "there") > 0
    assert hardware.lan_address().count(".") in (0, 3)
    assert len(messages.windows_language()) == (2 if sys.platform == "win32" else 0)
