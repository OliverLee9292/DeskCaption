# Design decisions

What was decided, why, and what it costs. Newest last. To change one, open an issue that says which of the reasons no longer holds.

1. [One app, three places where captions are made](#1-one-app-three-places-where-captions-are-made)
2. [C# on .NET Framework 4.8, one exe](#2-c-on-net-framework-48-one-exe)
3. [Models run in programs of their own](#3-models-run-in-programs-of-their-own)
4. [Which models](#4-which-models)
5. [Models are downloaded at the first start, with fixed hashes](#5-models-are-downloaded-at-the-first-start-with-fixed-hashes)
6. [The pause that ends a sentence shrinks](#6-the-pause-that-ends-a-sentence-shrinks)
7. [A certificate of its own and invites, no accounts](#7-a-certificate-of-its-own-and-invites-no-accounts)
8. [Four downloads from one code base](#8-four-downloads-from-one-code-base)
9. [Free for noncommercial use, paid for business use](#9-free-for-noncommercial-use-paid-for-business-use)

## 1. One app, three places where captions are made

**Problem.** PCs differ. Some have a graphics card, many have none, and in an office one PC often has a card that could serve everybody.

**Decision.** The same app makes captions on the PC, with the user's own API key, or on a team server. The choice is made at the first start and
can be changed. The suggestion is always the most private one that the PC can do.

**Cost.** The rules about sentences exist in C# and in Python. Both are tested with the same recording.

## 2. C# on .NET Framework 4.8, one exe

**Problem.** The app has to start on office PCs where people cannot install anything.

**Decision.** .NET Framework 4.8 is part of every supported Windows. The app is one exe of about 2 MB, needs no runtime, no installer and no
administrator rights.

**Alternatives.** .NET 10 would add a runtime of 60 MB or more, or need an installation. Electron and Tauri bring a browser window with them,
which is the hard part of a caption window that must stay on top, let clicks through and keep drawing while others share the screen.

**Cost.** New versions of some libraries do not support it, for example NAudio 3. The speech detector is written in C# in this repository instead of adding a
runtime of many MB for it, and a test compares its answers with those of the original.

## 3. Models run in programs of their own

**Problem.** Graphics drivers hang and crash, and a crash inside the app would take the captions with it.

**Decision.** [llama.cpp](https://github.com/ggml-org/llama.cpp) and [whisper.cpp](https://github.com/ggml-org/whisper.cpp) run as child processes in
their official Windows builds. The app watches them, starts them again after a failure, changes to the processor after repeated failures of the
graphics card, and tells the user. Windows ends them when the app ends, also after a crash.

**Cost.** Some hundred milliseconds at the start, and care that nobody else on the PC can talk to them: a random port, a random key, and a check that
the port belongs to the app's own child.

## 4. Which models

**Problem.** Good captions on an office PC without a graphics card, with licenses that allow use at work, everywhere.

**Decision.**

| | Model | Why |
|---|---|---|
| Speech | Cohere Transcribe 2 Nano (Apache-2.0) | Its cost grows with the length of the sound, while Whisper always works on 30 s. That makes captions on a processor fast enough. It rarely invents text in silence and music. |
| Other languages | Whisper small (MIT) | knows about 100 languages |
| Translation | Hy-MT3 1.8B (Apache-2.0) | made for translation, small enough for a processor |
| Team server | Whisper large-v3-turbo (MIT), Gemma 4 E4B (Apache-2.0) | with a card there is room for a general model that uses the sentences before as context |

Models whose license excludes countries or commercial use were left out, for example Hunyuan-MT-7B (not in the EU, the United Kingdom and South
Korea). [benchmarks.md](benchmarks.md) has measurements that you can repeat.

**Cost.** Support for Cohere Transcribe 2 in llama.cpp is new (December 2026), so Whisper stays as second engine, and every PC runs a test with a recording
before the first caption.

## 5. Models are downloaded at the first start, with fixed hashes

**Problem.** Models are too large for the exe, connections break, company networks inspect traffic, and servers can be replaced.

**Decision.** Address, size and SHA-256 of every file are in the source code. The app never asks for "the latest". A download continues where it
stopped, changes to a second source when the first one fails, and is accepted only with the right hash. Where the file came from does not matter then, so
files can also be brought on a USB stick.

**Cost.** A new model or a new llama.cpp needs a new version of the app. That is wanted: each combination is tested before users get it.

## 6. The pause that ends a sentence shrinks

**Problem.** A short pause limit cuts sentences in two, which makes translations bad. A long one makes captions late.

**Decision.** 0.6 s for sentences up to 6 s, 0.35 s up to 10 s, 0.2 s after that. At 12 s the sentence is cut at its weakest point in the last
70 percent, never at a fixed second, and the rest opens the next one.

**Cost.** When somebody speaks without pauses, the final text and the translation come up to 12 s late. A live line shows the unfinished sentence
meanwhile; with an API key it is off at first, because it multiplies the sound that has to be paid for.

## 7. A certificate of its own and invites, no accounts

**Problem.** A server in an office network has no public name, so no certificate that browsers trust. Nobody wants to install a certificate on every PC
or manage accounts.

**Decision.** The server makes its certificate. An invite carries the server's address, the SHA-256 of the certificate and a random token. For
this address the app accepts that certificate, and otherwise only one that Windows trusts for it: networks that inspect encrypted connections sign
again with a certificate of the company. An invite can be revoked by itself. The server stores the hash of the token.

**Cost.** An invite is as good as a password and must be sent like one. A new address or certificate needs new invites.

## 8. Four downloads from one code base

**Problem.** Somebody who wants captions on one PC and somebody who sets up a server need different things first, and so do people who read English and
people who read Korean. One package for all makes everybody choose.

**Decision.** Every release has four downloads: personal and server, each in English and in Korean. They are built from the same commit. The language is one
word in the file, and the server download holds the app, the server and the documents of its language.

**Alternatives.** Separate repositories or branches for each edition. They drift apart: a fix in one is missing in the others.

**Cost.** Every text exists twice. A check fails when a page or a command is missing in one language.

## 9. Free for noncommercial use, paid for business use

**Problem.** People should be able to use, read and improve DeskCaption for nothing. Companies that work with it should pay for it.

**Decision.** The code is public under the [PolyForm Noncommercial License 1.0.0](../LICENSE), a standard text written by lawyers and used without a change.
The author sells [commercial licenses](../COMMERCIAL.md). Contributions come with [terms](../CLA.md) that allow this. There is no license key and no check, because a
program that promises to send nothing should not report who uses it.

**Alternatives.** MIT and Apache-2.0 let companies use and sell the program for nothing. AGPL-3.0 with a commercial license beside it is open source, but
use inside a company stays free. The Business Source License and the Functional Source License turn into open source licenses after two to four years.
Creative Commons advises against its licenses for software.

**Cost.** This is source available and not open source. Services that are free for open source do not apply: CodeQL and the free certificates of the SignPath
Foundation. Libraries under the GPL cannot be part of the program. Some people contribute only to open source projects.
