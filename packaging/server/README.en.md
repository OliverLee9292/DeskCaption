# DeskCaption Server

Live captions and translation for a team: this PC does the work, and every other PC only runs the small DeskCaption app.

Free for noncommercial use. A company needs a [commercial license](COMMERCIAL.md).

## What you need

- 64-bit Windows 10 or 11, or Windows Server 2019 or later, always on, with a fixed address in your network
- An NVIDIA card with 8 GB or more for a team. Without one, the server runs on the processor and suits one or two PCs
- Python 3.11, 3.12 or 3.13: `winget install Python.Python.3.13`
- 16 GB of memory, 20 GB of disk space, and internet for the first setup

## Set it up

1. Put this folder where it can stay, for example `D:\DeskCaption`.
2. Double-click `install.cmd`. It installs the server, downloads the models that suit this PC, tests them, and shows an **invite code**.
3. Double-click `install-service.cmd`. From now on the server starts with Windows, and its port is open in the firewall.

## Connect the team

Give everyone an invite. One command makes a folder with the app and an invite in it, ready to hand out:

```
server\.venv\Scripts\deskcaption-server.exe make-client C:\DeskCaption-for-Anna
```

Anna opens `DeskCaption.exe` in that folder and gets captions. To end the invite later: `deskcaption-server.exe revoke DeskCaption-for-Anna`.

## If something is wrong

```
server\.venv\Scripts\deskcaption-server.exe doctor
```

checks every part and says what to do. More in [docs/en/server.md](docs/en/server.md), [docs/en/operations.md](docs/en/operations.md) and
[docs/en/troubleshooting.md](docs/en/troubleshooting.md).

## Update

1. Stop the server. In PowerShell as administrator: `Stop-Service DeskCaption`
2. Extract the new download over this folder. Settings, certificate, invites and models stay.
3. Double-click `install.cmd`, then `install-service.cmd`, which starts the server again.

The app in the download is offered to everybody as an update.
