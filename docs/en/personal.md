# DeskCaption for one PC

[한국어](../ko/personal.md)

- [What your PC needs](#what-your-pc-needs)
- [Install](#install)
- [Where captions are made](#where-captions-are-made)
- [How setup chooses, downloads and tests models](#how-setup-chooses-downloads-and-tests-models)
- [Install without internet](#install-without-internet)
- [Languages](#languages)
- [Keyboard](#keyboard)
- [Update, silent install, portable use, uninstall](#update-silent-install-portable-use-uninstall)
- [Known limits](#known-limits)

## What your PC needs

- Windows 10 or 11, 64-bit. .NET Framework 4.8 is part of Windows 11, and of Windows 10 since version 1903.
- No administrator rights, with one exception: models on this PC need Microsoft's Visual C++ runtime. If it is missing, the app installs it
  and Windows asks for permission.

For models on this PC:

| Choice in setup | Speech | Translation | Download | Memory in use |
|---|---|---|---|---|
| Recommended | Cohere Transcribe 2 Nano | Hy-MT3 1.8B | 1.9 GB, without translation 0.5 GB | about 2.7 GB |
| More accurate | Cohere Transcribe 2 | Hy-MT3 7B | 7.4 GB | about 8.7 GB |

- The recommended models run on a graphics card with 4 GB of its own memory, or on the processor of a PC with 4 cores and 12 GB of memory.
  On a slower PC the app warns that captions may lag. Below 5 GB of memory it does not offer models on this PC.
- "More accurate" is meant for graphics cards with 11 GB or more.
- PCs with an ARM processor get model programs of their own. This has not been tested yet.

With an API key or a team server, any PC with Windows 10 or 11 is enough.

## Install

1. Download `DeskCaption-Personal-en.exe` and `SHA256SUMS.txt` from the [latest release](../../../../releases/latest).
2. Check the file. In PowerShell, this must print the value that `SHA256SUMS.txt` has for it:

   ```powershell
   (Get-FileHash .\DeskCaption-Personal-en.exe).Hash.ToLower()
   ```

3. Put it into a folder without other downloaded files and start it there. Releases are not signed yet, so Windows may show
   *Windows protected your PC*. If the value in step 2 was right, choose **More info**, then **Run anyway**. The app installs itself for your
   Windows account only.
4. Choose where captions are made, the spoken language, and the language to translate into.
5. Wait for the download, or enter your API key or invite code. Speech is downloaded first, so captions can start while the translation model
   is still on its way.
6. The app checks everything with a short built-in recording. Then play something.

<img src="../images/setup.en.png" width="520" alt="First page of the setup: captions on this PC or with an API key, and a link for people with an invite to a team server">

The English and the Korean download are the same program. They differ in the language they start with, which you can change under
**Settings → General**.

## Where captions are made

You choose this at the first start and can change it in the settings. You can also mix, for example speech on this PC and translation with DeepL.

### On this PC

Nothing leaves the PC, and there is nothing to pay. The models are downloaded once.

### With your own API key

For PCs that are too slow for models of their own.

| Service | Speech | Translation |
|---|---|---|
| OpenAI, OpenRouter, Groq, or any address that speaks the OpenAI protocol | yes | yes |
| Anthropic, DeepL, Google Gemini | | yes |
| Ollama or LM Studio on your PC | | yes |

The service bills you: about $0.04 to $0.27 for an hour of speech, translation extra (list prices of 2026-12-23). **Settings → About** shows an estimate for
each month. Only the parts of the sound with speech are sent, and sentences to translate. See [PRIVACY.md](../../PRIVACY.md).

### On your team's server

Paste the invite code you got, or start the app from the folder you got; it holds the invite. How to set up such a server: [server.md](server.md).

## How setup chooses, downloads and tests models

- It looks at memory, processor and graphics card. The small set is always the first suggestion. The larger one is offered from a graphics card
  with 10 GB of memory; below 11 GB the app says that it is made for larger cards.
- If the suggested speech model does not know the spoken language, setup takes Whisper small, which knows about 100 languages and runs on
  the processor.
- Files come from github.com and huggingface.co. If Hugging Face cannot be reached, most models are also taken from ModelScope.
- You can pause, close the app or lose the connection. The download continues where it stopped.
- A file is accepted only if its size and SHA-256 are the ones written in the source code.
- The test tries the graphics card first and falls back to the processor. If this PC is too slow, the app says so and offers another way: the
  smaller models if you chose the larger ones, or an API key.

## Install without internet

Also for files you already have.

1. On the download page of setup, choose **Copy the download addresses**.
2. Download these files on another PC and bring them over. If this PC does not have a recent Microsoft Visual C++ runtime, also bring
   <https://aka.ms/vc14/vc_redist.x64.exe> and install it before you go on (needs administrator rights).
3. Choose **Install from files I have** and select them. Names do not matter, because the app recognizes files by their content.

## Languages

| | |
|---|---|
| Speech, recommended models | Arabic, Chinese, Dutch, English, French, German, Greek, Italian, Japanese, Korean, Polish, Portuguese, Spanish, Vietnamese |
| Speech, with Whisper small | about 100. For Hindi, Russian, Thai, Indonesian, Turkish or Ukrainian, select the spoken language in setup and the app uses Whisper. For any other language, choose Whisper small as the speech model in the settings and leave the spoken language on automatic. |
| Translation into | Korean, English, Japanese, Chinese, Spanish, French, German, Italian, Portuguese, Russian, Vietnamese, Thai, Indonesian, Hindi, Arabic, Turkish, Polish, Dutch, Ukrainian |
| Interface | English and Korean |

How good the models are in some of these: [benchmarks.md](../benchmarks.md).

## Keyboard

| Key | |
|---|---|
| Space | pause and resume |
| Ctrl+S, Ctrl+Shift+S | save, save as |
| Ctrl+T | translation on or off |
| Ctrl++, Ctrl+− | larger or smaller text |
| Ctrl+C, Ctrl+A | copy the selection, select everything |
| Page Up, Page Down, Home, End, ↑, ↓ | scroll |
| Ctrl+arrow keys, Ctrl+Shift+arrow keys | move the window, change its size |
| Ctrl+, | settings |
| Tab, Enter | go through the buttons, press one |
| Shift+F10 | menu |

The windows are made for screen readers too. If something is hard to use with yours, please [tell us](../../../../issues).

## Update, silent install, portable use, uninstall

- **Update.** A new version is offered in the window and installed only when you agree. **Settings → General → Check for new versions** switches
  this off.
- **Silent install.** `DeskCaption-Personal-en.exe /S` installs without questions, `DeskCaption.exe /uninstall /S` removes. For the installed
  app, see `%LOCALAPPDATA%\DeskCaption`.
- **Portable.** With the environment variable `DESKCAPTION_HOME`, the app keeps settings and models in that folder and does not install itself.
- **Uninstall** in Windows under **Installed apps**, where it is called DeskCaption. This also deletes the settings and the downloaded models. Captions you saved stay.

## Known limits

- **Your own voice** is not captioned, because the microphone is not used.
- **A muted PC gives no captions.** Windows hands over the sound after the volume control. A low volume is enough.
- **Protected or exclusive sound.** Some players use the sound device alone or play protected (DRM) content. Windows may then give other programs
  silence.
- **One mixed sound.** Everything the PC plays is captioned together. There are no speaker names.
- **Security software.** Smart App Control and some company policies block unsigned programs, including the model programs the app downloads. Do
  not switch them off for this app. Use an API key or a team server, or ask your administrator.

Something does not work? [troubleshooting.md](troubleshooting.md)
