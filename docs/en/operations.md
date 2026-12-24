# Daily operation of the server

[한국어](../ko/operations.md)

`deskcaption-server` stands for `server\.venv\Scripts\deskcaption-server.exe`.

## Is everything all right?

```powershell
deskcaption-server doctor
```

```
ok    settings D:\DeskCaption\server\config.json: port 18443, translation into Korean
ok    certificate for 192.168.0.10, 9 years left
ok    this server is running on port 18443
ok    Windows Firewall has the rule "DeskCaption 18443"
ok    invites: 12
ok    speech model: models/whisper-large-v3-turbo
FAIL  llama.cpp: ggml-cuda.dll is missing; a virus scanner may have removed it
      -> deskcaption-server setup
```

It compares the installed files with their known hashes, which takes a minute, and starts both models once unless the server
is running. `--no-models` leaves that out. It ends with code 1 if there is a problem.

## Invites

| Task | Command |
|---|---|
| New invite code | `deskcaption-server invite --name "Kim"` |
| Folder with the app and an invite | double-click `invite.cmd`, or `invite.cmd Anna "Kim Minsu"`; in another place: `deskcaption-server make-client E:\share\Research` |
| Who has one, and when it was last used | `deskcaption-server invites` |
| End one | `deskcaption-server revoke "Kim"` |

None of these needs a restart. Revoking closes the open connections of that invite within seconds; the app then asks for a new code.
The server keeps only a hash of each token, so a code cannot be shown a second time. Make a new one instead.

A shared `token` in `config.json` appears as `shared token`. To end it, remove it from the file and restart.

## Service

`Get-Service DeskCaption` shows whether it runs. As administrator: `Restart-Service DeskCaption`, `Stop-Service DeskCaption`,
`Start-Service DeskCaption`.

The translation program (`llama-server.exe`) belongs to the service. It ends together with it, also after a crash. If only the
translation program fails or gives no answer for 30 s (60 s on the processor), the server starts it again, waits longer after each failure,
and captions continue without translation. If the speech model fails five times in a row or does not come back from one call within 60 s
(5 minutes on the processor), the server ends itself and the service starts a new one.

## Health check

`GET https://<address>:<port>/health` needs no token and shows only numbers:

```json
{"ok": true, "sessions": 3, "asr_queue": 0, "asr_busy_pct": 41.2, "speech_model_on_gpu": true,
 "translation_model_awake": true, "gpu_mem_mib": "6120"}
```

| Field | Meaning |
|---|---|
| `ok` | the speech model is loaded and works. `false`: the server is about to end itself. |
| `sessions` | connected PCs |
| `asr_queue` | speech waiting for recognition; stays near 0 |
| `asr_busy_pct` | share of time spent on recognition since the start |
| `speech_model_on_gpu`, `translation_model_awake` | both leave the card after `idle_unload_sec` without work; on the processor the translation model stays loaded |
| `gpu_mem_mib` | memory in use on the first card, by all programs |

The certificate is self-signed. Let your monitoring accept exactly this one: its SHA-256 is in `server\certs\fingerprint.txt`.

## Metrics

`GET https://<address>:<port>/metrics` gives numbers over time in the text format of [Prometheus](https://prometheus.io), which most monitoring tools
read. It is open on the server PC itself. Other PCs need an invite, because the numbers show how much people use the server: make one with
`deskcaption-server invite --name monitoring` and give its code as the bearer token.

```yaml
scrape_configs:
  - job_name: deskcaption
    scheme: https
    authorization: { credentials_file: deskcaption.invite }          # a file with the invite code
    tls_config: { ca_file: server.crt }                              # a copy of server\certs\server.crt
    static_configs: [{ targets: ["192.168.0.10:18443"] }]
```

| Name, all with `deskcaption_` in front | Meaning, and when to act |
|---|---|
| `up` | 1 while the speech model answers. Alert on 0 |
| `text_delay_seconds` | histogram: from the end of a sentence to its text. Alert when the 95th percentile stays above 3 s |
| `translation_delay_seconds` | the same for its translation |
| `sentences_total{result=...}` | finished sentences: `text`, `nothing` (no words in them), `skipped` (lost, because of an error or too much work). Alert when `skipped` rises |
| `translations_total{result=...}` | `done`, `failed`, `skipped` |
| `speech_seconds_total`, `speech_busy_seconds_total` | how much speech was recognized, and how long the model worked for it |
| `connections`, `connections_limit`, `speech_queue` | how much is going on now |
| `refused_total{reason=...}` | connections with a wrong `token`, or while the server was `full` |
| `translation_model_awake`, `gpu_memory_used_bytes` | what is on the graphics card |

There are no names, addresses or texts in it.

## Logs

| File | Content |
|---|---|
| `server\logs\server.log` | connections (`client=<PC name>@<address> invite=<name> app=<version>`), revoked invites, time per translation (`asr_ms`, `mt_ms`, `final_to_translation_ms`), errors. 10 MB, 3 old ones. |
| `server\logs\llm.log`, `llm.previous.log` | warnings and errors of the translation program, this run and the one before |
| `server\logs\service.err.log` | what the service prints; the place to look when it does not start |

No log contains captions or translations. The app's own log is `%LOCALAPPDATA%\DeskCaption\app.log` on each PC.

## When there is more to do than time

The server drops the least important work first:

1. Finished sentences always go before live lines. Live lines take at most half of the time.
2. When a finished sentence waited for 2 s, live lines stop until all sentences came through quickly for 20 s.
3. When one waited for 5 s, recognition uses its faster setting, and waiting sentences of one PC are recognized together.
4. When more than 60 s of speech of one PC wait, its oldest sentence is dropped. When more than 8 of its sentences wait for
   translation, the oldest stays without one. The app is told.
5. A PC that does not read its messages is disconnected after 200 of them. It connects again by itself.

The limits count per PC, so one PC with a problem does not delay the others.

## How many PCs

One RTX 5080 served 5 PCs with translation at once: 0.66 s from a finished sentence to its translation in the middle case, with speech
recognition busy 45 % of the time. This was measured with the private version before the first public one; version 2.0 has not been measured on a
graphics card yet. `max_sessions` is 8 at first. More numbers are in [benchmarks.md](../benchmarks.md). Measure your own server, with a copy of the source code:

```powershell
deskcaption-server invite --name loadtest
server\.venv\Scripts\python.exe scripts\loadtest.py 8 180 speech1.wav speech2.wav --invite <code>
```

8 simulated PCs play the files for 180 s. Watch `asr_queue` in `/health` at the same time.

## Change something

| Change | Steps | Apps |
|---|---|---|
| Language, times, limits | edit `config.json` or run setup with the option, then restart | nothing |
| Models | `deskcaption-server setup --translation hy-mt3`, or your own file in `llm_model`; restart | nothing |
| Address or port | `deskcaption-server setup --host 192.168.0.11 --port 18444`, `install-service.cmd`, new invites | need a new invite |
| Certificate | `deskcaption-server setup --new-certificate`, restart, new invites | need a new invite |

## Backup

Back up `server\config.json`, `server\certs\` and `server\data\`. A new server with these files is the same server for the apps.
Everything else can be downloaded again. The files give access to your server, so protect the copy.
