# Third-party notices

DeskCaption itself is under the PolyForm Noncommercial License 1.0.0 (file LICENSE), and commercial licenses are sold (file
COMMERCIAL.md). This file lists what other people made. Their licenses stay as they are: neither of the two licenses of
DeskCaption limits what you may do with the parts below.

- Part 1: inside `DeskCaption.exe`
- Part 2: in the source repository, but not in the exe
- Part 3: downloaded by the app or by the server's setup, never shipped by this project

The app shows this file under Settings, About, Licenses.


## 1. Inside DeskCaption.exe

### NAudio.Core 2.2.1 and NAudio.Wasapi 2.2.1

Records the sound the PC plays. https://github.com/naudio/NAudio

```
Copyright 2020 Mark Heath

Permission is hereby granted, free of charge, to any person obtaining a copy of this software
and associated documentation files (the "Software"), to deal in the Software without
restriction, including without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING
BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### Silero VAD

The weights of the 16 kHz model from silero-vad 6.2.3, converted to another file format with
`scripts/convert_silero.py`. They tell speech from other sound. https://github.com/snakers4/silero-vad

```
MIT License

Copyright (c) 2020-present Silero Team

Permission is hereby granted, free of charge, to any person obtaining a copy of this software
and associated documentation files (the "Software"), to deal in the Software without
restriction, including without limitation the rights to use, copy, modify, merge, publish,
distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the
Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or
substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING
BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND
NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM,
DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

### Test sentence from FLEURS

`check_speech.wav`, one spoken English sentence. Setup uses it to check a model or an API key.

- Audio and transcript: FLEURS, Conneau et al. 2022, arXiv:2205.12446,
  https://huggingface.co/datasets/google/fleurs
  revision 70bb2e84b976b7e960aa89f1c648e09c59f894dd, sentence 1802
- Licence: Creative Commons Attribution 4.0 International (CC BY 4.0),
  https://creativecommons.org/licenses/by/4.0/
- The sentences of FLEURS come from FLORES-101, https://huggingface.co/datasets/facebook/flores,
  CC BY-SA 4.0
- Changes: volume adjusted and silence added; the words are unchanged


## 2. In the source repository, not in the exe

- `app/tests/DeskCaption.Core.Tests/Fixtures/speech_en_ko_en.wav` and `.json`: FLEURS sentences 1802
  (English), 1908 (Korean) and 1818 (English), volume adjusted and joined with pauses. Source and
  licence as above.
- `server/deskcaption_server/assets/check_speech.wav`: the same file as in the app.
- `server/deskcaption_server/assets/silero_vad.onnx`: `silero_vad_16k_op15.onnx` from silero-vad 6.2.3,
  unchanged. MIT License, as above.
- `CODE_OF_CONDUCT.md`: adapted from the Contributor Covenant, CC BY-SA 4.0, https://www.contributor-covenant.org
- The text of `LICENSE`: the PolyForm Project, https://polyformproject.org


## 3. Downloaded, not shipped

These files come from their publishers when a user or an administrator asks for them. They are not part
of this repository or of its releases, and they keep their own licences.

### Programs for models on this PC and for the server

- llama.cpp, build b13368. MIT License, Copyright (c) 2023-2026 The ggml authors.
  https://github.com/ggml-org/llama.cpp
  The archive also contains the LLVM OpenMP runtime (`libomp.dll`), Apache License 2.0 with LLVM
  exceptions. Its licence file is kept next to it.
- whisper.cpp 1.9.6, build b5907. MIT License. https://github.com/ggml-org/whisper.cpp
- Microsoft Visual C++ Redistributable, installed only if it is missing and the user agrees.
  Microsoft Software License Terms, shown by its installer.
  https://learn.microsoft.com/cpp/windows/latest-supported-vc-redist
- NVIDIA CUDA runtime libraries, only on a server with an NVIDIA card. NVIDIA CUDA EULA,
  https://docs.nvidia.com/cuda/eula/index.html. Do not redistribute them on their own.
- NSSM 2.24, only when the server is registered as a Windows service. Public domain. https://nssm.cc

### Models for the app

- Cohere Transcribe 2 Nano, by Cohere Labs. Apache License 2.0.
  https://huggingface.co/CohereLabs/cohere-transcribe-2.0-nano
  File conversion: https://huggingface.co/ggml-org/cohere-transcribe-2.0-nano-GGUF
- Cohere Transcribe 2, by Cohere Labs. Apache License 2.0.
  https://huggingface.co/CohereLabs/cohere-transcribe-2.0
  File conversion: https://huggingface.co/ggml-org/cohere-transcribe-2.0-GGUF
- Whisper small, by OpenAI. MIT License. File conversion: https://huggingface.co/ggerganov/whisper.cpp
- Hy-MT3 1.8B, by Tencent. Apache License 2.0. https://huggingface.co/tencent/Hy-MT3-1.8B
- Hy-MT3 7B, by Tencent. Apache License 2.0. https://huggingface.co/tencent/Hy-MT3-7B

### Models for the server

- Whisper large-v3-turbo, by OpenAI. MIT License. https://huggingface.co/openai/whisper-large-v3-turbo
  File conversion: https://huggingface.co/dropbox-dash/faster-whisper-large-v3-turbo
- Whisper small, by OpenAI. MIT License.
  File conversion: https://huggingface.co/Systran/faster-whisper-small
- Gemma 4 E4B, by Google. Apache License 2.0. https://huggingface.co/google/gemma-4-E4B-it
  File conversion: https://huggingface.co/unsloth/gemma-4-E4B-it-GGUF
- Hy-MT3 1.8B, by Tencent, as above.

### Python packages for the server

The exact versions are in `server/requirements.txt`. The ones the server uses directly:

- faster-whisper, CTranslate2: MIT License
- ONNX Runtime: MIT License
- truststore: MIT License
- Starlette, Uvicorn, websockets, HTTPX: BSD 3-Clause License
- NumPy: BSD 3-Clause License, with parts under other permissive licences
- cryptography: Apache License 2.0 or BSD 3-Clause License
- PyAV (`av`, needed by faster-whisper): BSD 3-Clause License. It contains FFmpeg libraries under the
  GNU Lesser General Public License, version 3 or later, and the video encoders x264 and x265 under the
  GNU General Public License, version 2 or later. Whoever passes on an installed server has to follow
  these licences.

### For the measurements in `bench`

- Recordings and sentences of FLEURS, CC BY 4.0, as above. They stay on the PC that measures; the repository has only the results.
- jiwer and sacreBLEU: Apache License 2.0

## Trademarks

DeskCaption is not affiliated with, sponsored by or endorsed by Cohere, DeepL, Google, Groq, Microsoft,
NVIDIA, OpenAI, Anthropic, OpenRouter, Tencent or any other company named here. Their names are used only
to say which software or service is meant.
