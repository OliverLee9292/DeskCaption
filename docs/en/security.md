# Security of the server

[한국어](../ko/security.md)

The server is made for an internal network that you trust. It protects the connection and limits who can use it. It is not made for the open
internet: do not forward its port. How the whole project is protected, and against whom: [SECURITY.md](../../SECURITY.md).

## Where the data goes

| Data | |
|---|---|
| Sound | from the PC to the server over TLS, processed in memory, never stored |
| Captions, translations | back to the same PC. Never in the server's files or logs. The app writes them to disk when the user saves them, and by itself when Windows shuts down, or a newer version or the uninstaller closes the app, while 20 or more sentences are not saved ([how to switch that off](../../PRIVACY.md#what-is-stored-on-your-pc)). |
| Log of the server | PC name, address, name of the invite, app version, times. No text. |
| Internet | setup downloads files. The running server connects to nothing outside. |

## Who can connect

- **Certificate.** The server makes its own certificate. An invite contains its SHA-256, by which the app knows it, so nothing has to be installed on the
  PCs. The app also accepts a certificate that Windows trusts for the server's address. That is for networks that inspect encrypted connections:
  they sign them again with a certificate that the organization put on its PCs. Any other PC cannot pretend to be the server.
- **Invites.** Each one has its own random token of 256 bits. The server stores the SHA-256 of the token, never the token. `revoke`
  ends an invite and its open connections within seconds.
- **Strangers.** A connection has 10 s for the TLS handshake, 10 s for a complete request and 10 s for a hello of at most 4 KB. One address can
  have 30 connections in addition to `max_sessions`, all addresses together 300; more are closed at once. After 10 wrong tokens within a
  minute an address waits 5 s for each answer; right tokens from the same address go on working. A download that stands still ends after 60 s.
  `/health` shows numbers only, no names, addresses or versions; `/metrics` has more numbers and needs an invite from other PCs. Somebody in your
  network who wants to disturb the server can still do so by keeping many addresses busy.

**The published app is open to everyone who reaches the port,** because an app that lost its access must still be able to update. It contains no
access of its own. The exception is a shared `token` in the settings: `publish-app` writes it into the published file, unless you add
`--without-invite`. Leave `token` out of the settings and use invites.

## Files

- Setup accepts a downloaded file only if its SHA-256 is the one in the source code (`server/deskcaption_server/catalog.py`). Python packages are pinned
  by hash too (`server/requirements*.txt`).
- The app installs an update only if its SHA-256 matches the one from the server with the known certificate, and only after its user agrees.
- `llama-server` listens on 127.0.0.1 only and answers only to a random key that is new at every start. Its web page and its internet access are off.

## To do for you

- Limit the firewall rule to your own networks:
  `Set-NetFirewallRule -DisplayName "DeskCaption 18443" -RemoteAddress 192.168.0.0/16`, or `install-service.cmd -FirewallProfile Domain,Private`.
- Keep other users of the server PC out of the whole folder, not only out of the settings and keys: the service runs the programs in it with full
  rights, so whoever can change them controls the PC. A new folder on a second drive is usually open to every user. `install-service.cmd`
  closes it, and stops if Python itself lies in an open folder. If you start the server in another way, do it yourself, as administrator:

  ```powershell
  icacls D:\DeskCaption /inheritance:r /grant "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F" "${env:USERNAME}:(OI)(CI)F"
  ```

  The two numbers are Administrators and SYSTEM in every language of Windows. `(OI)(CI)` passes the rights on to the files; without it nobody could
  open them any more. The way back: `icacls D:\DeskCaption /reset /T`.
- Never publish `server\config.json`, `server\certs\` and `server\data\`; `.gitignore` leaves them out.
- Treat invite codes, `DeskCaption.invite` and folders from `make-client` like passwords.
- The service runs as LocalSystem. A separate account with fewer rights should work too (not tested). It must be able to read the folder and Python, and
  to write to `server\`. After `install-service.cmd`: `icacls D:\DeskCaption /grant "<account>:(OI)(CI)RX"`,
  `icacls D:\DeskCaption\server /grant "<account>:(OI)(CI)M"`, `runtime\nssm.exe set DeskCaption ObjectName <account> <password>`.
- Sign the app if your organization has a certificate for it ([how](server.md#hand-out-the-app)).

To report a weakness, see [SECURITY.md](../../SECURITY.md).
