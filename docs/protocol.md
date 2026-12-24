# Protocol between app and server

One WebSocket over TLS for each PC: `wss://<address>:<port>/ws`. The server signs its certificate itself; the client knows
it by the SHA-256 it got with the invite. `scripts/loadtest.py` is a small complete client.

Compatible changes only add fields and messages. Ignore what you do not know.

## Client to server

1. Within 10 s, one JSON text message of at most 4,096 characters:

   ```json
   {"type": "hello", "token": "<token>", "client": "<PC name>", "app_version": "2.0.0", "translate": false, "target": "ko"}
   ```

   | Field | |
   |---|---|
   | `token` | from the invite |
   | `client`, `app_version` | for the server's log |
   | `translate` | `true` if it is missing |
   | `target` | optional language code from the [list](en/configuration.md#languages). Missing or unknown: the server's own language. |

2. Then binary messages with sound: 16 kHz, one channel, signed 16-bit, little-endian. The app sends 100 ms (1,600 samples) at a time.
   It sends silence too, because a pause ends a sentence. At most 1 MiB for one message.

3. At any time, to switch translation or change its language. Both fields are optional; what is missing stays as it is, except that an
   unknown `target` changes nothing:

   ```json
   {"type": "mode", "translate": true, "target": "ja"}
   ```

## Server to client

JSON text messages.

| Message | Meaning |
|---|---|
| `{"type":"ready","server_version":"2.0.0","target":"ko"}` | Accepted; send sound. `target` is the language in use. |
| `{"type":"interim","id":7,"text":"..."}` | The sentence in progress. It replaces the previous one. Not sent when the server has too much to do. |
| `{"type":"final","id":7,"text":"...","lang":"en","seconds":3.2,"ago":1.1}` | The finished sentence. An empty `text` means there was nothing to say; remove the live line. `lang` is `null` until the server is sure of the language. `seconds` is the length of the sentence without the pause after it, `ago` how long ago its last word ended, for the times in saved subtitles. |
| `{"type":"translation","ids":[6,7],"text":"...","same":false,"seq":12}` | Translation of one or more finished sentences. Several `ids`: they belong together, show the text once, at the first. A higher `seq` replaces earlier translations of the same sentences. `same: true`: the speech was in the target language already, and `text` is the original. |
| `{"type":"notice","code":"loading","what":"translation"}` | The translation model is being loaded, some seconds. `ready` follows, whether it worked or not. Sound sent meanwhile is kept. Only while translation is on. |
| `{"type":"notice","code":"skipped","what":"speech"}` | The sentence before it was lost, because of an error or because too much was waiting. |
| `{"type":"notice","code":"skipped","what":"translation"}` | One sentence stays without a translation, because too much was waiting. |
| `{"type":"error","code":"translate","message":"..."}` | The translation model did not answer. Captions continue. |
| `{"type":"error","code":"auth","message":"..."}` | Wrong token, or the invite was revoked. The connection is closed. Do not try again with this token. After 10 wrong tokens from one address within a minute, this answer comes 5 s later. |
| `{"type":"error","code":"busy","message":"..."}` | The server is full. The connection is closed. Try again later. |

## Close codes

| Code | Reason |
|---|---|
| 4000 | no valid hello in time |
| 4001 | `auth` |
| 4002 | `busy` |
| 4008 | the client did not read its messages |
| 1009 | a message was larger than 1 MiB |

A client that lost its connection waits a little longer before each new attempt, up to 15 s.

The server also closes a connection without a word when the TLS handshake or a complete request takes longer than 10 s, and when one address
has more than 30 connections in addition to `max_sessions`.

## Plain requests

No token is needed, except for `/metrics`.

| Address | Answer |
|---|---|
| `GET /health` | numbers for monitoring, see [operations.md](en/operations.md#health-check) |
| `GET /metrics` | numbers over time for Prometheus. From other PCs with an invite code as bearer token, see [operations.md](en/operations.md#metrics) |
| `GET /app/version` | `{"version":"2.0.0","sha256":"<hex>"}` of the published app, `{"version":"0"}` if there is none |
| `GET /app/download` | the published `DeskCaption.exe`, or 404. Ends when the client takes nothing for 60 s. |

## Invite code

One line that carries everything an app needs: `DESKCAPTION1-<body>-<check>`

- `<body>`: base64url without `=` of the JSON `{"h": address, "p": port, "t": token, "c": SHA-256 of the certificate, "n": server name}`.
  `n` is optional.
- `<check>`: the first 8 hex digits of the SHA-256 of `<body>`.

A reader removes spaces and line breaks, because messengers add them, and finds the code anywhere in the text. The next word may then
stick to the code, so the reader tries each `-xxxxxxxx` after the prefix and takes the one that is the right check. The app also reads it from
`DeskCaption.invite` next to the exe, and from the end of the exe itself.
