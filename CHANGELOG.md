# Changelog

What users and administrators notice, newest version first. The form is that of [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and
versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html). App and server have the same version number.

## [2.0.0] - Unreleased

The first public release. The numbers start at 2.0.0 because version 1 was a private program.

### The app

- Captions for everything the PC plays, in a window that stays on top, with a translation below every sentence.
- Three places where captions are made: on the PC, with an API key, or on a team server. Speech and translation can run in different places.
- On the PC: setup looks at the hardware, suggests models, downloads them and tests them with a recording. Speech: Cohere Transcribe 2 Nano or
  Cohere Transcribe 2, and Whisper small for other languages. Translation: Hy-MT3 1.8B or 7B. On the graphics card or the processor.
- Downloads can be paused, continue after an interruption, and change to another source. Files can also be installed without internet.
- With an API key: OpenAI, OpenRouter, Groq or another compatible service for speech and translation; Anthropic, DeepL, Google Gemini, Ollama and
  LM Studio for translation. The app counts what it sent each month and estimates the cost.
- Captions can be saved as text, subtitles (SRT) or Markdown.
- 19 languages to translate into, choice of the loudspeaker, text size, start with Windows, hiding the window from screen sharing.
- Keyboard shortcuts for everything, support for screen readers and for the contrast themes of Windows.
- Updates from the GitHub releases, or from the team server. Installs without administrator rights; `/S` installs without questions.

### The server

- One graphics card gives captions and translations to many PCs. Every PC chooses its own language to translate into.
- Setup with a double click, which also installs Python if it is missing, a check of every part (`doctor`), a service that starts with Windows, metrics for monitoring.
- Invites for every person, which can be revoked one by one. `invite.cmd` asks for a name and makes a folder with the app and an invite.
- Runs without an NVIDIA card too, slower.

### Both

- Free for personal and other noncommercial use. Use for a business needs a commercial license, see [COMMERCIAL.md](COMMERCIAL.md).
- An English and a Korean edition of each download, and both languages in every app.
- API keys and access tokens are encrypted with Windows data protection. The server stores only a hash of every invite.
- Every downloaded model and program must have the size and SHA-256 written in the source code.
