# DeskCaption Server

Live captions and translation for a team: this PC does the work, and every other PC only runs the small DeskCaption app.

Free for noncommercial use. A company needs a [commercial license](COMMERCIAL.md).

## What you need

- 64-bit Windows 10 or 11, or Windows Server 2019 or later, always on, with a fixed address in your network
- An NVIDIA card with 8 GB or more for a team. Without one, the server runs on the processor and suits one or two PCs
- Python 3.11, 3.12 or 3.13. `install.cmd` offers to install it if it is missing
- 16 GB of memory, 20 GB of disk space, and internet for the first setup

## Set it up

1. Extract the whole ZIP file and put this folder where it can stay, for example `D:\DeskCaption`.
2. Double-click `install.cmd`. It installs the server, downloads the models that suit this PC and tests them.
   Press Enter where the answer in brackets is right. The address of this PC goes into every invite: ask whoever looks after your network to keep it the same.
3. Agree when it asks about starting with Windows. The server then starts with the PC, and its port is open in the firewall. To do this later, double-click
   `install-service.cmd`.

The first time you open one of these files, Windows may say that it protected your PC, because the download is not signed yet: **More info → Run anyway**.

## Connect the team

Double-click `invite.cmd` and type a name, for example Anna. It makes a folder with the app and an invite in `clients\`. Give Anna a copy of the whole
folder. Anna opens `DeskCaption.exe` in it and clicks **Connect**. For translations, Anna clicks **Translate** in the caption window.

To end the invite later, open this folder in File Explorer, click the address bar, type `powershell`, press Enter, and type:

```
server\.venv\Scripts\deskcaption-server.exe revoke Anna
```

## If something is wrong

```
server\.venv\Scripts\deskcaption-server.exe doctor
```

typed in the same way, checks every part and says what to do. More in [docs/en/server.md](docs/en/server.md), [docs/en/operations.md](docs/en/operations.md) and
[docs/en/troubleshooting.md](docs/en/troubleshooting.md).

## Update

1. Stop the server. In PowerShell as administrator: `Stop-Service DeskCaption`
2. Extract the new download to another place, and copy everything inside its folder `DeskCaption-Server` into this folder. Agree to replace the files. Settings,
   certificate, invites and models stay.
3. Double-click `install.cmd` and agree at the end when it asks about starting with Windows. That starts the server again.

The app in the download is offered to everybody as an update.
