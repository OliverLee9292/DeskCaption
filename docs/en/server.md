# Set up a team server

[한국어](../ko/server.md)

One PC, best with an NVIDIA card, recognizes and translates for everyone in the office. The other PCs run only the small app. This guide takes about an
hour, most of it downloads.

- [What you need](#what-you-need)
- [Install](#install)
- [Start it with Windows](#start-it-with-windows)
- [Hand out the app](#hand-out-the-app)
- [Check from another PC](#check-from-another-pc)
- [Update](#update)
- [Install without internet](#install-without-internet)
- [Uninstall](#uninstall)
- [What was tested](#what-was-tested)

## What you need

| | |
|---|---|
| PC | Windows 10 or 11, or Windows Server 2019 or later (64-bit), always on, with a **fixed address** in your network. The address is part of every invite. |
| Graphics card | NVIDIA with 8 GB or more; 16 GB leaves room for other programs. Driver 580 or newer. Setup also accepts cards from 4 GB on and drivers from 528 on, with slower or simpler parts. |
| Without such a card | Everything runs on the processor. That is enough for one or two PCs, with captions some seconds late. |
| Memory, disk | 16 GB, 20 GB free, best on an SSD |
| Python | 3.11, 3.12 or 3.13 (64-bit). `install.cmd` offers to install it for your account if it is missing; you can also get it from [python.org](https://www.python.org/downloads/windows/). |
| Network | The apps connect to one port, 18443/TCP. Setup needs the internet, the running server does not. |

## Install

1. Download [`DeskCaption-Server-en.zip`](../../../../releases/latest/download/DeskCaption-Server-en.zip). Right-click it, choose **Extract All** and a
   place where it can stay, for example `D:\DeskCaption`. The files do not work inside the ZIP file.
2. Double-click `install.cmd` in the extracted folder. Windows shows *Open File - Security Warning*, because the download is not signed yet: click
   **Run**.

It installs Python if the PC has none, creates `server\.venv`, installs the packages (versions and hashes are fixed in `server\requirements*.txt`) and starts
`deskcaption-server setup`. Setup looks at your hardware, asks for the address and the language to translate into, shows what it will download
and does the rest. Press Enter to take the answer in brackets. The address goes into every invite: ask whoever looks after your network to reserve it for this
PC, because a new address means new invites for everybody.

```
This PC: NVIDIA GeForce RTX 4070, driver 581.29, 11200 of 12282 MB free; 32 GB memory; 16 processor threads
Address the other PCs reach this one at [192.168.0.10]:
Translate into which language? ko Korean, en English, ja Japanese, ...
Language [en]:
Needed (files that are here are checked, which can take a minute):
  Whisper large-v3-turbo (speech): 1.62 GB, license MIT
  Gemma 4 E4B (translation): 4.98 GB, license Apache-2.0
  llama.cpp for CUDA 13.5: 0.66 GB, license MIT; NVIDIA's files: CUDA EULA
Download 7.3 GB to D:\DeskCaption? [Y/n]
```

At the end it recognizes and translates one sentence. Then it asks whether to [start the server with Windows](#start-it-with-windows). After that, you can
[invite people](#hand-out-the-app).

A copy of the source code works too: `scripts\install_server.ps1`, then `scripts\install_service.ps1`. There setup ends with an invite code.

If it stops for any reason, start it again. It continues downloads where they stopped, and keeps the settings, the invites and the certificate.

**Commands** for everything else: open the server's folder in File Explorer, click the address bar, type `powershell` and press Enter. This guide writes
`deskcaption-server` for the program `server\.venv\Scripts\deskcaption-server.exe`. To use the short name in the open window:

```powershell
Set-Alias deskcaption-server .\server\.venv\Scripts\deskcaption-server.exe
```

`install.cmd` hands its options on to setup:

| Option of setup | Meaning |
|---|---|
| `--host`, `--port` | address and port of this server; also changes them later |
| `--language ko` | language to translate into |
| `--processor` | do not use the graphics card (`install.cmd -Processor` also skips NVIDIA's library) |
| `--speech turbo\|small`, `--translation gemma\|hy-mt3`, `--llama ...` | choose instead of setup; see [configuration.md](configuration.md#models) |
| `--from FOLDER` | take the files from a folder, see [below](#install-without-internet) |
| `--yes` | ask nothing and take the suggested answers |
| `--no-test` | do not start the models at the end |
| `--new-certificate` | replace the certificate; every app then needs a new invite |

To try the server in the open window: `deskcaption-server run`. Ctrl+C stops it.

## Start it with Windows

`install.cmd` offers this at the end. To do it later, double-click `install-service.cmd`. Windows asks for administrator rights.

It registers the service `DeskCaption`, which starts with the PC and starts again after an error, and opens the port in Windows Firewall. With
`.\install-service.cmd -FirewallProfile Domain,Private` the port is open only on those kinds of network. The program that runs the service is
[NSSM](https://nssm.cc) 2.24; it is downloaded and accepted only with the known SHA-256. On a PC without internet, name your copy:
`.\install-service.cmd -Nssm C:\folder\nssm.exe`.

It also takes away the access of other users of this PC to the whole folder. The service runs with full rights, so whoever could change a file
here would control the PC. Administrators keep their access, and so does the account that agreed to Windows' question. So sign in with an administrator
account for the setup: if somebody else types an administrator's password for you, your own account cannot open this folder and `invite.cmd` any more.

Wait a minute, then check everything:

```powershell
deskcaption-server doctor
```

It prints one line for each part, and what to do when a part is not right.

## Hand out the app

The app is in the download, `DeskCaption.exe`, and setup has already published it on your server, so the apps update from there. Use one of these
ways to hand it out:

- **A folder.** Double-click `invite.cmd` and type a name. It makes a folder with the app and an invite in `clients\`. Give that person a copy of the
  whole folder; they open the app in it and click **Connect**. The code is already filled in. For a group, use one name for all: everyone with this folder shares the invite. To make
  the folder somewhere else: `deskcaption-server make-client E:\share\Research`.
- **A code per person.** `deskcaption-server invite --name "Kim"` prints a code. Send it with `DeskCaption.exe` from the server's folder. The user opens the app,
  clicks **I have an invite to a team server**, pastes the code and clicks **Connect**.

The app shows the original text first. For translations, users click **Translate** in the caption window or press Ctrl+T.

An invite gives access. Send it the way you send a password. [Revoke it](operations.md#invites) when it is no longer needed.

The exe is not signed, so Windows may show *"Windows protected your PC"* the first time: **More info → Run anyway**. On a PC with Smart App Control it
[does not start](personal.md#if-the-browser-or-windows-stops-the-file). If your organization has a
code-signing certificate, sign the exe and publish that file: `deskcaption-server publish-app signed\DeskCaption.exe`. For folders:
`make-client FOLDER --exe signed\DeskCaption.exe`.

## Check from another PC

1. `Test-NetConnection 192.168.0.10 -Port 18443` must say `TcpTestSucceeded : True`.
2. Start the app and play a video with speech. The caption appears within about a second after each sentence.
3. Click **Translate**. New sentences get their translation below them.

If not: [troubleshooting.md](troubleshooting.md).

## Update

1. Stop the service. In PowerShell as administrator: `Stop-Service DeskCaption`
2. Extract the new download to another place. Copy everything inside its folder `DeskCaption-Server` into the server's folder, the one with `install.cmd`, and agree
   to replace the files. Your settings, invites, certificate and models are not in the download and stay as they are.
3. Double-click `install.cmd` and agree at the end when it asks about starting with Windows. That starts the service again.

Setup downloads only what changed, and publishes the new app. The apps connect again by themselves, and every app asks its user at its next
start whether to update.

**After a new graphics driver,** run `install.cmd` again, and restart the service if setup changed something.

**Back to the version before:** do the same with that version's download. Apps that were updated already keep
working, because the [protocol](../protocol.md) stays compatible.

## Install without internet

On a PC with internet and the same Python version, in the extracted folder:

```powershell
python -m pip --use-feature=truststore download --require-hashes -r server\requirements-setup.txt -r server\requirements.txt -r server\requirements-nvidia.txt -d E:\packages
```

(`--use-feature=truststore` makes older versions of pip use the certificates of Windows, which company networks need.)

On the server:

```powershell
.\install.cmd -Packages E:\packages --from E:\models
```

The first time it installs the packages, then stops and names each missing model file with its address and size. Put these files into `E:\models`
and run the same command again. File names do not matter; setup knows the files by their SHA-256.

Company mirrors work too: set `HF_ENDPOINT` for a mirror of Hugging Face, `HTTPS_PROXY` for a proxy. If your network signs connections with its
own certificate, that certificate must be in the Windows certificate store. It usually is.

## Uninstall

As administrator: `Stop-Service DeskCaption`, `sc.exe delete DeskCaption`, `Remove-NetFirewallRule -DisplayName "DeskCaption 18443"`. Then delete the
folder.

Apps: on each PC, uninstall DeskCaption in Windows under **Installed apps**.

## What was tested

Version 2.0 was tested with real models on Windows 11 with Python 3.11, on the processor and on an NVIDIA RTX 5080 with driver 610. The test suite also
runs with Python 3.12 and 3.13. Measured on the RTX 5080 on 2026-12-24:

| Speech and translation | Graphics memory | From a finished sentence to its translation, middle case (95th percentile) |
|---|---|---|
| `turbo`, `gemma` (the suggestion from 8 GB on) | 6.3 GB | 0.44 s (1.2 s) with 8 PCs at once |
| `turbo` with `int8_float16`, `gemma` | 5.3 GB | 0.30 s (1.1 s) with 4 PCs |
| `turbo`, `gemma` with llama.cpp for Vulkan | 6.0 GB | 0.31 s (0.48 s) with 4 PCs |
| `small`, `hy-mt3` | 3.3 GB | 0.15 s (0.31 s) with 4 PCs |

- **Idle time.** The models leave the card and come back. The translation model then needs 3 seconds when Windows still has the file in memory, and up to
  46 seconds from a hard disk. Put the server's folder on an SSD, or set [`idle_unload_sec`](configuration.md) to `0` when the card has no other work.
- **A translation program that hangs** is noticed after 30 seconds and replaced. In the test no sentence was lost.
- **Not tested:** other cards than the RTX 5080, drivers older than 580 with their own version of llama.cpp, and a card that itself stops answering.

The Windows service is tested from beginning to end on every change of the main branch, on a new Windows Server 2025: it is registered with
`install-service.cmd`, gives captions and translations, starts again after a crash, stops, and is removed as described above. Not covered: the question for
administrator rights, which only a person can answer, and a restart of the PC.

The test at the end of setup shows whether both models work on your PC. If it fails, please [open an issue](../../../../issues) with the message and the last lines of
`server\logs\llm.log`.
