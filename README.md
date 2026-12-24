<div align="center">

<img src="docs/images/logo.png" width="96" alt="">

# DeskCaption

**Live captions and translation for everything your Windows PC plays.**<br>
Video calls, webinars, videos. On your own hardware, without an account.

[![ci](../../actions/workflows/ci.yml/badge.svg)](../../actions/workflows/ci.yml)
![Windows 10 and 11](https://img.shields.io/badge/Windows-10%20%7C%2011-2f6fed)
[![License: free for noncommercial use](https://img.shields.io/badge/license-PolyForm%20Noncommercial-2f6fed)](COMMERCIAL.md)

**English** · [한국어](README.ko.md)

<img src="docs/images/demo.en.gif" width="820" alt="A video call. Sentences in Spanish, Japanese, English and Korean appear in the caption window while they are spoken, each followed by its English translation.">

<sub>The real caption window with sample sentences, as fast as on a PC without a graphics card (<a href="docs/benchmarks.md">measured</a>).</sub>

</div>

## Download

Pick one. Every release has the same four files.

| | English | 한국어 |
|---|---|---|
| **For one PC**<br>one small app; models on the PC, or your own API key | [`DeskCaption-Personal-en.exe`](../../releases/latest/download/DeskCaption-Personal-en.exe) | [`DeskCaption-Personal-ko.exe`](../../releases/latest/download/DeskCaption-Personal-ko.exe) |
| **For a team**<br>a server on one PC, best with a graphics card, and the app for everybody | [`DeskCaption-Server-en.zip`](../../releases/latest/download/DeskCaption-Server-en.zip) | [`DeskCaption-Server-ko.zip`](../../releases/latest/download/DeskCaption-Server-ko.zip) |

Windows 10 or 11, 64-bit. The app needs no administrator rights. Hashes are in `SHA256SUMS.txt` next to the files.

**Free for personal and other noncommercial use.** Use for a business needs a [commercial license](COMMERCIAL.md).

## Why DeskCaption

- **Any sound, any app.** It listens to what the PC plays, so it works with Teams, Zoom, a browser or a video player. The microphone is never used.
- **Private.** With models on your PC, no sound and no text leaves it. There is no telemetry and no account. [What is sent and stored](PRIVACY.md)
- **Works without a graphics card.** The recommended models caption and translate on the processor. [Measured numbers](docs/benchmarks.md)
- **Understands 14 languages** with the recommended model, about 100 with Whisper. [Which ones](docs/en/personal.md#languages)
- **Translation below every sentence,** into 19 languages. The original stays visible.
- **Your choice, any time.** Models on the PC, your API key (OpenAI, Groq, OpenRouter, Anthropic, DeepL, Gemini, Ollama, LM Studio), or your team's server.
- **One graphics card for the whole team.** The server gives up to 8 PCs captions at the same time, more if you raise the limit, with invites that you can revoke one by one.
- **Setup that ends with a test.** It looks at the hardware, downloads what suits it, and recognizes a recording before it says that it is ready.
- **Save captions** as text, subtitles (SRT) or Markdown.

## Quick start

### One PC

1. Download the app and start it. It is not signed yet, so Windows may ask: **More info → Run anyway**. [Check the file first](docs/en/personal.md#install)
2. Choose where captions are made and which language to translate into.
3. Play something.

With models on the PC, the first start downloads 0.5 GB for captions, and 1.4 GB more for translation. [Guide for one PC](docs/en/personal.md)

### A team

1. Choose a PC that is always on, best with an NVIDIA card with 8 GB or more. Without one it serves one or two PCs.
2. Install Python on it, unless it has 3.11, 3.12 or 3.13: `winget install Python.Python.3.13`
3. Extract the server download there. Double-click `install.cmd`, then `install-service.cmd`.
4. Give everybody an invite:

   ```powershell
   server\.venv\Scripts\deskcaption-server.exe make-client C:\DeskCaption-for-Anna
   ```

Anna opens the app in that folder and gets captions. [Guide for the server](docs/en/server.md)

> Version 2.0 of the server has been tested with real models on a processor. On a graphics card only its private predecessor has run, for a month.
> Setup tries everything on your card before it finishes. [What was tested](docs/en/server.md#what-was-tested)

## Which way suits you

| | On this PC | Your API key | Team server |
|---|---|---|---|
| **For** | one person, private | PCs too slow for models | a group with one shared graphics card |
| **Leaves the PC** | nothing | speech and sentences, to the service you choose | the sound the PC plays, encrypted, to your server only |
| **Costs** | nothing | about $0.04 to $0.27 for an hour of speech, translation extra | the server PC |
| **Needs** | 4 cores and 12 GB of memory, or a graphics card with 4 GB | an internet connection | one PC that is always on, best with an NVIDIA card, and Python |

## How good and how fast

Measured on an Intel Core Ultra 7 265K **without using its graphics card**, with public recordings ([FLEURS](https://huggingface.co/datasets/google/fleurs)),
through the same code that users run:

| | English | Korean | Japanese | Chinese |
|---|---|---|---|---|
| Speech recognition: errors | 4.5% of words | 2.9% of characters | 5.3% of characters | 9.4% of characters |

| After a sentence ends | Half of the time within | 95% of the time within |
|---|---|---|
| Caption | 0.7 s | 0.9 s |
| Translation | 1.8 s | 3.1 s |

Error rates come from 50 recordings for each language, times from 20 English recordings played in real time and translated into Korean. The two models
together use 2.6 GB of memory. Translation quality is 58 chrF from Korean to English and 36 from English to Korean, on a scale from 0 to 100 on which even
very good translations rarely get more than 60, and those into Korean less. Read the original line when a word matters.

Other models, graphics cards, the method and how to repeat it: [benchmarks.md](docs/benchmarks.md)

## Compared with others

| | DeskCaption | [Windows live captions](https://support.microsoft.com/en-us/windows/use-live-captions-to-better-understand-audio-b52da59c-14b8-4031-aeeb-f6a47e6055df) | [LiveCaptions Translator](https://github.com/SakiRinn/LiveCaptions-Translator) |
|---|---|---|---|
| Works on | Windows 10, 11 | Windows 11 22H2 or later | Windows 11 22H2 or later |
| Speech recognition | open models, on the PC, by API or on your server | Microsoft's, on the PC | that of Windows live captions |
| Translation | into 19 languages, on any PC | into English and Chinese, on Copilot+ PCs | many services and local models |
| Offline | yes | yes | with a local translation model |
| One server for many PCs | yes | no | no |
| Microphone | no | optional | that of Windows live captions |
| Installation | one file | part of Windows | one program, after setting up Windows live captions |

As of December 2026, from the pages linked above. If you need captions only for your own speech or for English on a Copilot+ PC, Windows live captions is
the simpler choice.

## How it works

```mermaid
flowchart LR
  A[Sound the PC plays] --> B[Speech detection] --> C[Sentences] --> D[Speech to text] --> E[Translation] --> F[Caption window]
```

Speech is cut at natural pauses, sooner when a sentence gets long. The models run in
[llama.cpp](https://github.com/ggml-org/llama.cpp) and [whisper.cpp](https://github.com/ggml-org/whisper.cpp), in processes of their own: when a graphics
driver crashes, the model starts again and the app goes on. More in [architecture.md](docs/architecture.md) and [decisions.md](docs/decisions.md).

## Documentation

| | |
|---|---|
| **Use it** | [One PC](docs/en/personal.md) · [Troubleshooting](docs/en/troubleshooting.md) · [Privacy](PRIVACY.md) · [Getting help](SUPPORT.md) |
| **Run a server** | [Set up](docs/en/server.md) · [Configuration](docs/en/configuration.md) · [Operations](docs/en/operations.md) · [Security](docs/en/security.md) |
| **Understand it** | [Architecture](docs/architecture.md) · [Decisions](docs/decisions.md) · [Protocol](docs/protocol.md) · [Benchmarks](docs/benchmarks.md) · [Quality bar](docs/quality.md) |
| **Take part** | [Contributing](CONTRIBUTING.md) · [Changes](CHANGELOG.md) · [Security policy](SECURITY.md) · [Code of conduct](CODE_OF_CONDUCT.md) |

## Good to know

- Your own voice is not captioned, a muted PC gives no captions, and there are no speaker names. [All known limits](docs/en/personal.md#known-limits)
- Caption only conversations you take part in or may listen to. Saving other people's words or sending them to an online service may need their consent.
- Captions and translations are made by AI models and can be wrong. Do not rely on them alone for medical, legal or safety decisions.

## Build it yourself

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force   # only for this window
.\scripts\setup_dev.ps1       # .NET SDK into tools\, the server with its tests into server\.venv
.\app\build.ps1 -Test         # artifacts\DeskCaption.exe
.\scripts\package.ps1         # the four downloads into artifacts\release
```

[CONTRIBUTING.md](CONTRIBUTING.md) has the rest. Bug reports, measurements of other graphics cards and translations of the interface help most.

## License

Copyright (c) 2026 Oliver Lee. The source is available under the [PolyForm Noncommercial License 1.0.0](LICENSE): free for you at home, for schools, charities
and public institutions. Companies, freelancers and everybody else who earns money with it need a commercial license:
[who needs one and how to get it](COMMERCIAL.md).

Models and libraries have their own licenses, all of which allow commercial use: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Product names
belong to their owners; this project is not connected with them.
