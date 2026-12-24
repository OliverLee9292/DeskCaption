# Troubleshooting

[한국어](../ko/troubleshooting.md)

On the server, start with `deskcaption-server doctor` ([where to type it](server.md#install)). It names most problems and their fix. The logs are `server\logs\server.log` on the server and
`%LOCALAPPDATA%\DeskCaption\app.log` on the PC.

## The app

### Listening, but no captions

| Cause | Fix |
|---|---|
| The PC is muted | Unmute it. A low volume is enough. |
| The sound plays on another device | The app listens to the default playback device of Windows and changes to another one when only that one plays. If you chose a device under **Settings → Sound**, choose the one you hear, or *Automatic*. |
| Music or silence | Only speech gives captions. |
| The team server has too much to do | Tell whoever runs it: `asr_queue` in `/health` rises. See [configuration.md](configuration.md#where-a-sentence-ends). |

### Captions come late, with models on this PC

| Cause | Fix |
|---|---|
| The PC is too slow for the models | **Settings → Speech and translation**: choose the smaller models, or an API key. **Test again on this PC** measures how fast it is. |
| Another program uses the graphics card | Close it, or choose the processor under **Run on**. |
| Long sentences without a pause | The blue line shows what is being said. The final text and the translation come at the end of the sentence, after 12 s at the latest. |

### The online service refuses

| Cause | Fix |
|---|---|
| The key is wrong or was deleted | Make a new one on the page of the service and enter it under **Settings → Speech and translation**. |
| No credit is left, or a limit is reached | The app says so and opens the page of the service. Free plans often have a limit for a minute or a day. |
| The company network blocks the address | Use models on this PC, or ask your administrator. |

### It keeps connecting to the team server

| Cause | Fix |
|---|---|
| The server does not run | On the server: `Get-Service DeskCaption`, then `server\logs\service.err.log` |
| A firewall | On the PC: `Test-NetConnection 192.168.0.10 -Port 18443` must say `TcpTestSucceeded : True`. Check the rule on the server and the type of its network. Security software of the organization may have its own firewall. |
| The address or certificate of the server changed | The user needs a new invite: `invite.cmd` on the server, with a name that was not used before. |
| *The server is full* | On the server, add `"max_sessions": 12,` after the first `{` in `server\config.json`, then `Restart-Service DeskCaption` in PowerShell as administrator. [All settings](configuration.md#reference) |

### It asks for a new code

The invite was revoked, or the server got new data. Make a new one on the server with `invite.cmd`, under a
name that was not used before, for example `Anna 2`.

### No offer to update

- The server must offer a higher version than the app has. `https://<address>:<port>/app/version` shows it. Setup publishes the app of its download; `deskcaption-server publish-app` does it by hand.
- The app looks when it starts. Close it and open it again.
- `app.log` says why an update was not taken.

### The browser, Windows or a virus scanner stops the file

The app is new and not signed yet. [What to click](personal.md#if-the-browser-or-windows-stops-the-file) in Edge, Chrome and Windows. For a whole
organization, [sign it](server.md#hand-out-the-app) or let your security software allow it.

### "You opened this inside a ZIP file"

Windows takes only the file you open out of a ZIP file, so the app cannot see the invite beside it. Right-click the ZIP file, choose **Extract All**, and open
the app in the extracted folder.

## Setup of the server

| Message | Fix |
|---|---|
| `this PC does not trust the network's certificate` | Your network signs connections with its own certificate, and Windows does not know it. Ask your administrator to install it in the Windows certificate store. |
| `the proxy refused` | `$env:HTTPS_PROXY = "http://user:password@proxy:port"`, then setup again |
| `it sent a web page instead of the file` | The network blocks the download. Use [setup without internet](server.md#install-without-internet). |
| `too many downloads from this network` | Hugging Face limits each address. Setup tries the mirror by itself; or wait and run it again. |
| `another setup is running` | Wait for it. If none is open, look for `deskcaption-server.exe` in the Task Manager. |
| `... is missing; a virus scanner may have removed it` | Allow the folder `runtime\` in the virus scanner and run setup again. |
| pip: `CERTIFICATE_VERIFY_FAILED` | An older pip does not use the certificates of Windows. `install.cmd` takes care of that. For your own commands: `python -m pip --use-feature=truststore ...` |
| `not enough space` | Free some and run setup again. The number includes 2 GB that stay free. |
| `... is damaged` or `does not belong to the certificate` | Restore `server\certs\` from your backup. Without one: `deskcaption-server setup --new-certificate`, then new invites. |
| `the copy may be incomplete` | A model file is smaller than the known one. If you did not put another version there yourself, run the command in the message. |
| `Every user of this PC can change ...` | The service would run this file with full rights. Follow the message; [security.md](security.md#to-do-for-you) explains it. |
| `running scripts is disabled on this system` | Use `install.cmd` and `install-service.cmd`, which do not need this setting. |

## The server

| What you see | Fix |
|---|---|
| `llama-server did not start: ... Visual C++ runtime` | Install https://aka.ms/vc14/vc_redist.x64.exe |
| `llama-server did not start: it crashed` or `exit code ...` | `server\logs\llm.log` has the reason. Update the graphics driver, then `deskcaption-server setup`. If that does not help: `deskcaption-server setup --llama llama-vulkan` |
| `cublas64_12.dll is not found or cannot be loaded` | NVIDIA's library is missing: `server\.venv\Scripts\python.exe -m pip install --require-hashes -r server\requirements-nvidia.txt` |
| `port 18443 cannot be used: another program uses it` | Close it, or run `deskcaption-server setup --port 18444`, then `install-service.cmd`, and make new invites. |
| `this server is still starting, or it runs with an older address, port or certificate` | Wait a minute. If the line stays: `Restart-Service DeskCaption` |
| Captions, but no translation | `server.log` says why. The server tries again with every sentence. |
| Everything is slow when another AI program runs | The graphics memory is full. See [configuration.md](configuration.md#other-programs-on-the-same-card). |
| It does not work with the graphics card at all | `deskcaption-server setup --processor` runs it on the processor for the time being. To go back: `deskcaption-server setup --speech turbo --translation gemma --llama llama-cuda-13.5` |
| `giving up on the speech model` | The graphics card or its driver stopped answering. The service starts the server again by itself. If it happens often, update the driver. |
