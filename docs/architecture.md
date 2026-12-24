# Architecture

How DeskCaption is built, for people who want to change it. Why it is built this way: [decisions.md](decisions.md). How it is checked:
[quality.md](quality.md).

## The whole picture

```mermaid
flowchart LR
  subgraph pc[Every PC: DeskCaption.exe]
    sound[Sound the PC plays<br/>WASAPI loopback] --> convert[16 kHz mono]
    convert --> vad[Speech detection<br/>Silero, in C#]
    vad --> sentence[Sentences<br/>Segmenter]
    sentence --> source{Where?}
    source --> window[Caption window]
  end
  source <-->|HTTP on 127.0.0.1| local[llama.cpp, whisper.cpp<br/>own processes]
  source <-->|HTTPS, your key| api[API service]
  convert -->|WebSocket over TLS| team
  subgraph team[Team server: Python]
    tvad[Speech detection] --> queue[Speech model<br/>faster-whisper]
    queue --> translate[Translation<br/>llama.cpp]
  end
  team -->|text, translation| window
```

With models on the PC and with an API key, the app itself finds the sentences and asks for each of them. With a team server, the app sends the
sound as it is, and the server does the rest.

## From sound to caption

| Step | On the PC | On the server |
|---|---|---|
| Take the sound of the device that is playing, follow a change of device | `Audio/LoopbackSource.cs` | |
| Convert to 16 kHz mono | `Audio/AudioConverter.cs` | |
| Is somebody speaking? One answer every 32 ms | `Audio/SileroVad.cs` | `audio.py` |
| Where does a sentence end? The pause that ends it gets shorter while it grows ([why](decisions.md#6-the-pause-that-ends-a-sentence-shrinks)) | `Audio/Segmenter.cs` | `audio.py` |
| Speech to text. Finished sentences before unfinished ones; when there is too much to do, the least important work is dropped first | `Engine/CaptionEngine.cs`, `Speech/` | `speech.py` |
| Remove what models invent: repeated words, "(applause)" | `Engine/TextRules.cs` | `speech.py` |
| Translate, with the sentences before as context where the model can use them. A sentence without a full stop is translated again with the next one | `Translation/` | `translation.py`, `sessions.py` |
| Keep, show and save | `Engine/Transcript.cs`, `Caption/` | |

The two sides follow the same rules on purpose. Both are tested with the same recording: the detector has to give the same answers, and the sentences the
same limits.

## The app

C# for .NET Framework 4.8, one exe with everything in it.

| Folder in `app/src` | |
|---|---|
| `DeskCaption.Core` | Everything without windows. It can be tested without sound, network, models or a desktop. |
| `DeskCaption.Core/Models` | The list of files ([models.json](../app/src/DeskCaption.Core/Assets/models.json)), downloads that can be interrupted at any point, the folder with the models |
| `DeskCaption.Core/Local` | Hardware, the choice of models, starting and watching the model programs, the test after the download |
| `DeskCaption.Core/Services` | Online services: keys, prices, limits, errors |
| `DeskCaption/Caption` | The caption window (WinForms, drawn by the app itself: it stays smooth with thousands of sentences) |
| `DeskCaption/Ui` | Setup and settings (WPF) |
| `DeskCaption/Installer.cs` | Installs, updates and removes the app without administrator rights |

**Model programs** (`llama-server.exe`, `whisper-server.exe`) are processes of their own. A crash or a hanging graphics driver therefore costs a
restart of that program and never the captions on the screen. Windows ends them together with the app (job object). They listen on 127.0.0.1, on a
free port, with a key that is new at every start.

**Threads.** The sound arrives on its own thread and is never kept waiting. Recognition and translation are tasks with bounded queues. The window
gets finished events and does nothing slow.

## The server

Python 3.11 or newer, Starlette and uvicorn, one process.

| Module | |
|---|---|
| `app.py` | connections, access, `/health`, `/metrics`, updates for the apps |
| `sessions.py` | one connected PC: sentences, order, what is dropped when |
| `speech.py` | the speech model and its queue for all PCs |
| `translation.py`, `llama.py` | the translation program: start, watch, restart, sleep |
| `invites.py`, `certificates.py` | who may connect |
| `setup.py`, `hardware.py`, `catalog.py`, `downloads.py` | setup: what suits this PC, and getting it |
| `doctor.py` | checks an installation and says what to do |
| `cli.py` | the command `deskcaption-server` |
| `messages.py`, `korean.py` | texts of the commands in both languages |

The app and the server speak a small [protocol](protocol.md). New versions only add to it, so old apps work with a new server and the other way
round.

## Files that must stay the same

| | |
|---|---|
| Names of the four downloads | the app looks for them in the latest release |
| `DESKCAPTION1-` invite codes | people have them in their mail |
| `settings.json`, `config.json` | new fields get a default; fields that are not known are kept |
| Port and certificate of a server | they are in every invite |
