"""Writes the Silero VAD 16 kHz weights that the Windows app embeds (app/src/DeskCaption.Core/Assets).

usage: python scripts/convert_silero.py        (needs the packages silero-vad 6.2.3 and torch)

The weights come from silero_vad.jit, the model the package runs. The package also ships silero_vad_16k.safetensors, but in
silero-vad 6.2.3 that file holds the weights of another version and gives different probabilities.
"""

import json
import struct
from importlib.metadata import version
from pathlib import Path

import silero_vad
import torch

OUT = Path(__file__).resolve().parent.parent / "app/src/DeskCaption.Core/Assets/silero_vad_16k.safetensors"
NAMES = {
    "stft_conv.weight": "stft.forward_basis_buffer",
    "final_conv.weight": "decoder.decoder.2.weight",
    "final_conv.bias": "decoder.decoder.2.bias",
}
NAMES.update({f"lstm_cell.{n}": f"decoder.rnn.{n}" for n in ("weight_ih", "weight_hh", "bias_ih", "bias_hh")})
NAMES.update({f"conv{i + 1}.{n}": f"encoder.{i}.reparam_conv.{n}" for i in range(4) for n in ("weight", "bias")})

state = torch.jit.load(str(Path(silero_vad.__file__).parent / "data/silero_vad.jit"), map_location="cpu").state_dict()
header, blobs, pos = {"__metadata__": {"source": f"silero-vad {version('silero-vad')} (MIT)", "license": "MIT"}}, [], 0
for name, source in NAMES.items():
    a = state[f"_model.{source}"].numpy().astype("<f4")
    raw = a.tobytes()
    header[name] = {"dtype": "F32", "shape": list(a.shape), "data_offsets": [pos, pos + len(raw)]}
    blobs.append(raw)
    pos += len(raw)
head = json.dumps(header, separators=(",", ":")).encode()
head += b" " * (-len(head) % 8)
OUT.write_bytes(struct.pack("<Q", len(head)) + head + b"".join(blobs))
print(OUT, OUT.stat().st_size)
