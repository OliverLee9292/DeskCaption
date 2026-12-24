# Privacy

[한국어](PRIVACY.ko.md)

This page describes what version 2.0 of DeskCaption sends and stores. It was written from the source code. The people who write
the app receive nothing: there is no telemetry, no account, no crash report and no server of the project.

In the app, **Settings → About** shows where sound and text go with your present settings.

## Sound

The app takes the sound that Windows plays. By default it listens to the default speaker and changes to another speaker or headset when
only that one plays. If you select one in the settings, it listens to that one as long as it is connected. It never opens the microphone.
While captions are paused, nothing is captured. Sound is processed in memory and never written to disk by the app.

## What is sent

### Captions made on this PC

No sound and no text leaves the PC. The model programs are started by the app. They listen only on 127.0.0.1, on a random port
that needs a random key or path, and they end with the app.

### Captions with your API key

Data goes straight from your PC to the service you chose, over HTTPS, with your key.

| Sent | To | When |
|---|---|---|
| The parts of the sound that contain speech, with up to 0.3 s before them (WAV, 16 kHz, mono), the name of the model and, if you selected one, the spoken language | speech service | at the end of every sentence. With *Show text while someone is still speaking* (off by default), the unfinished sentence is also sent about every 1.5 s. |
| The sentence, up to two sentences before it as context, and the languages | translation service | for every sentence while translation is on |
| A built-in recording of one English sentence, and the texts "Hello." and "Good morning, everyone." | the same services | when you enter a key or change the service |

If translation is off, no text is sent. If speech is recognized on this PC and only translation uses a service, no sound is sent.

What a service does with the data is a matter between you and that service. Its terms can differ between free and paid plans, and some
allow the use of your data for training. Read them before you send other people's speech:
[OpenAI](https://platform.openai.com/docs/guides/your-data), [Groq](https://console.groq.com/docs/your-data),
[OpenRouter](https://openrouter.ai/docs/guides/privacy/data-collection), [Anthropic](https://privacy.claude.com/),
[DeepL](https://www.deepl.com/en/privacy), [Google Gemini](https://ai.google.dev/gemini-api/terms).

If you enter an address of your own, the app accepts unencrypted HTTP only for this PC and for private networks.

### Captions on your team's server

| Sent to that server only | When |
|---|---|
| All sound the PC plays (16 kHz, mono), including pauses and music | while captions run |
| Name of the PC, version of the app, access token, translation on or off, language to translate into | when it connects, and when you change the translation |

The connection is encrypted. The app accepts only the certificate named in the invite, or one that Windows trusts for the same address. The
second case exists for networks that inspect encrypted connections; there, the operator of the network can read the traffic.

The server processes sound in memory and stores neither sound nor text. Its log holds the PC name, the network address, the name of
the invite, the app version and times. The administrator of the server is responsible for it. Details: [docs/en/security.md](docs/en/security.md).

### Downloads and updates

Like every web request, these show your internet address to the other side. The app adds only the name `DeskCaption`.

| Address | Why | When |
|---|---|---|
| github.com | model programs (llama.cpp, whisper.cpp) | setup, when you add a model, and at a start when files are missing or a new version of the app needs a newer model program |
| huggingface.co, else modelscope.cn or www.modelscope.ai | models | the same |
| aka.ms, forwarded to Microsoft's download server | Visual C++ runtime | only if it is missing and you agree |
| api.github.com, then github.com | new version of the app | at most once a day at start; the download only when you choose **Update** |
| your team's server | new version of the app, instead of GitHub | at every start; the download only when you choose **Update** |

GitHub, Hugging Face and ModelScope forward downloads to their own file servers, at present under githubusercontent.com, hf.co, modelscope.cn
and modelscope.ai.

Switch the check for a new version of the app off with **Check for new versions** in the settings. Models and model programs that are needed
and missing are still downloaded. An app that was built without the name of a repository does not ask GitHub for new versions.

## What is stored on your PC

Everything is in `%LOCALAPPDATA%\DeskCaption`. You can select another folder for the models; the model programs always stay here.

| File | Content |
|---|---|
| `settings.json` | your choices, window position, address of the team server. API keys and the server token are encrypted with Windows data protection for your account, so the file is useless on another PC or account. If Windows refuses to encrypt, keys are kept only until the app closes. |
| `settings.json.damaged` | a copy, if the settings could not be read |
| `usage.json` | for each month and service: seconds of speech, characters, requests, estimated cost |
| `app.log`, `app.log.1` | events, times, hardware, errors; 1 MB each. No captions; keys and tokens are masked. Error messages can contain file paths, which include your Windows user name, and the address of your team server. |
| `pending.invite` | an invite that came with the app, readable, until setup is finished |
| `DeskCaption.exe` | the app. A copy prepared by a team can have the address and access token of the team server inside, readable. |
| `models\`, `engines\`, `checks.json` | models, model programs, and how fast they ran in the test |

Windows also gets an entry in the list of installed apps, shortcuts, and an entry for *Start with Windows* if you switch that on.

**Captions** are kept in memory until you close the app. They are written to a file in two cases:

- when you save them;
- when Windows shuts down, or a newer version or the uninstaller closes the app, while 20 or more sentences are not saved. Nobody can answer a
  question at that moment. To switch this off, clear *Ask before closing with many unsaved captions* in the settings.

The file goes to your Documents folder or to the folder you select. If OneDrive or another program backs up that folder, it also gets the
captions. What you copy goes to the Windows clipboard, which can keep a history or synchronize it, depending on your Windows settings.

**Copy diagnostic details** puts versions, hardware, your choices and the last 60 lines of the log on the clipboard. Nothing is sent. Read
the text before you paste it into a public issue.

## Delete everything

Uninstall the app in Windows. This removes the program, the settings, the logs and the downloaded models. Files with captions stay, and so does
Microsoft's Visual C++ runtime, which other programs use too. **Settings → About → Erase everything and set up again** removes settings and keys, and keeps models, logs and `usage.json`.

At an online service, delete your key and, where offered, the stored data on that service's own pages.

## Changes

Changes to what is sent or stored are listed in [CHANGELOG.md](CHANGELOG.md).
