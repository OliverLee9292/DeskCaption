# Security policy

## Report a weakness

Please report it privately: on this repository's page choose **Security → Report a vulnerability**. Do not open a public issue.
Include the version, what an attacker could do, and how to reproduce it. Please leave out real invite codes, API keys and captions of other
people. You get an answer within a week.

## Supported versions

| Version | Security fixes |
|---|---|
| newest 2.x release | yes |
| older 2.x releases | update to the newest |

## What the project protects, and against whom

### App

| Threat | Protection |
|---|---|
| Somebody replaces a model or a model program on the way or on the download server | Address, size and SHA-256 of every file are written in the source code (`app/src/DeskCaption.Core/Assets/models.json`). A file that differs is discarded. |
| A false update | Updates come over HTTPS from GitHub or from the team server with the known certificate, and must match the SHA-256 given there. They are installed only when the user agrees. If the installed app is signed, the new one must have the same signer. |
| A false team server | The invite contains the SHA-256 of the server's certificate. Besides that one, only a certificate is accepted that Windows trusts for the address. |
| Somebody copies the settings file | API keys and the server token are encrypted with Windows data protection for the user's account. |
| Other programs or web pages use the local model programs | These listen on 127.0.0.1 only, on a random port, with a random key or path that is new at every start. |
| Captions or keys get into logs | Captions are not logged. Keys and tokens are masked. |
| Sound is sent out by mistake | Speech goes to a service only after the user chose one. *About* shows where sound and text go. |

The app runs without administrator rights. It asks for them only to install Microsoft's Visual C++ runtime, after checking that the installer is
signed by Microsoft.

Not protected against:

- Programs that already run under the same Windows account. They can read what the user can, including the keys.
- A copy of the app with a team's connection inside, or an invite file, in the wrong hands. Both hold the access token in readable form.
- The administrator of the team server you join. That server can offer you new versions of the app, and you can only check that they came from it.
  Accept invites only from people you would accept a program from.
- A folder for models that other people can write to. The app compares a model with its SHA-256 when it is downloaded, not at every start. Select
  a folder that only you can change; the default one is.
- Networks that inspect encrypted connections with a certificate that Windows trusts. Their operator can read what the app sends.
- Weaknesses in the models themselves. A model can write wrong or offensive text. The app only shows it and never executes it.

### Team server

It is made for an internal network and not for the open internet. Everybody needs an invite with a random token of 256 bits, of which the server
stores only the hash; an invite can be revoked at once. All connections use TLS. Sound and captions are not stored. The published app can be
downloaded without an invite. [docs/en/security.md](docs/en/security.md) has the details and a list of things to do for administrators.

## The code and its releases

- GitHub Actions build the releases from a tag. Each release has a file with the SHA-256 of every download, a list of the packages it is built from
  (SBOM) and a build attestation. The notes of the release show the command to check it. The same commit gives the same bytes with the same SDK, so you can also build
  the files yourself and compare. [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) names
  everything in the program.
- NuGet and Python packages are fixed by version and hash. The actions in the workflows are fixed by commit.
- Every change is searched for secrets, and checked for known kinds of mistakes: .NET's security analyzers for C#, ruff for Python, zizmor for the
  workflows.
- Releases are not signed with a Windows certificate yet. Compare the SHA-256 before you start the file.
