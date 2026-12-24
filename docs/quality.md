# Quality bar

What this project has to satisfy before a version is released, and what shows that it does. Most points are checked by a program on every change.
Where people have to look, the table says so. What could not be checked yet is at the [end](#not-checked-yet).

## 1. A new user has captions within five minutes

| Has to be true | Checked by |
|---|---|
| A PC without anything gets from the double click to the first caption in five minutes, with a line of 3 MB/s or faster, by clicking only the suggested buttons | by hand before a release. 2026-12-24: 3 minutes 11 seconds to **Start captions**, of which the download of 0.5 GB took 3 minutes |
| Someone who has never seen it finds the download, gets past the warnings and invites a colleague with the first page and the guides alone | by reading them in that role before a release; no real new user has done it yet |
| Four downloads that say what they are for: personal or server, English or Korean | `scripts/package.ps1` makes them from one commit |
| Every download works right after it was unpacked, also in a folder with spaces and Korean letters | `scripts/test_package.ps1`: draws every window of both apps, installs both servers, sets one up with real models, invites somebody and connects two simulated PCs. It also opens the files as from inside a ZIP file and an update extracted one folder too deep |
| The personal app is one file that installs for one user, and nothing is left when it is removed | `scripts/test_install.ps1`: installs it, starts it, installs over it while it runs, removes it. UI tests go through its setup |
| The server registers as a Windows service, starts again after a crash and can be removed the way the guide says | `scripts/test_service.ps1`: runs `install-service.cmd`, gets captions from the service, ends its programs by force, stops and removes it, and looks for what is left |
| The guide names the buttons that Edge, Chrome and Windows really show for a download without a signature | by hand before a release, with a file downloaded from a draft. 2026-12-24: Edge 159, Chrome 159, Windows 11 and Windows Server 2025, in English and Korean |
| English and Korean are complete, in the app, the commands and the documents | tests: no text of the app or a command lacks one language. `scripts/check_repo.py`: every page has as many headings, table rows and examples in both. People read whether they say the same |
| No dead link inside the repository, no wrong file name | `scripts/check_repo.py`. It does not open links to other websites |

## 2. The quality of the models is measured, not claimed

| Has to be true | Checked by |
|---|---|
| Error rate, translation quality, speed and memory are published with hardware, date and method | [benchmarks.md](benchmarks.md) |
| Anybody can repeat the measurement | public recordings in a fixed version, and the [commands](benchmarks.md#repeat-it-or-add-your-pc) |
| A change of models or rules does not make captions worse or later | by hand, before it is merged: `bench/report.py --against` fails at 3 points or when captions come half as late again |
| Every PC proves that the models work before the first caption | the app and the server recognize and translate a recording at the end of setup |

## 3. It keeps running

| Has to be true | Checked by |
|---|---|
| A crash or a hanging graphics card costs a restart of the model program, not the captions | tests stop, block and break the model programs (`EngineRecoveryTests`, `ChildServerTests`, `test_translation.py`) |
| When there is too much to do, the least important work is dropped first, and the user is told | tests with a clock of their own (`CaptionEngineTests`, `test_speech.py`) |
| A download survives a lost connection, a full disk, a wrong file and a closed app | tests with a server that misbehaves (`DownloadTests`, `test_downloads.py`) |
| Settings of any content never stop the app | property tests with random input (`SettingsPropertyTests`) |
| The server's limits are known | `scripts/loadtest.py`, numbers in [operations.md](en/operations.md#how-many-pcs) |

## 4. Changes are safe

| Has to be true | Checked by |
|---|---|
| Tests run on every change: app, windows, server on Python 3.11, 3.12 and 3.13, downloads | [ci.yml](../.github/workflows/ci.yml) |
| At least 90 % of the lines of the app's core and 95 % of the server are covered | the build fails below that. The windows have tests of their own and no limit |
| No warnings and one format: C# with warnings as errors, the server with strict types | `app/build.ps1`, CSharpier, `mypy`, `ruff` |
| Nothing is released that failed a check | the release begins with everything `ci.yml` does |
| Old apps and new servers understand each other | [protocol.md](protocol.md) only grows; tests keep messages of the past |

## 5. Security and supply chain

| Has to be true | Checked by |
|---|---|
| Threats and what is not protected are written down | [SECURITY.md](../SECURITY.md), [security.md](en/security.md) |
| Every model, program and package is fixed by hash, also the ones that only install others | in the source code; `scripts/check_repo.py` for Python, lock files for NuGet |
| Actions are fixed by commit and have only the rights they need | `scripts/check_repo.py`, zizmor |
| No secrets, no private data, no traces of a developer's PC | gitleaks over the whole history, `scripts/check_repo.py` |
| Known kinds of mistakes are found | every security rule of .NET's code analyzers but one (`app/Directory.Build.props` says why), the security rules of ruff, zizmor for the workflows |
| Everybody can see how well the repository itself is protected | OpenSSF Scorecard measures it every week; it does not stop anything |

## 6. Releases can be trusted

| Has to be true | Checked by |
|---|---|
| A release is built by GitHub from a tag, never on a PC | [release.yml](../.github/workflows/release.yml) |
| Each of the four downloads has a SHA-256 and a build attestation, and the release lists its components (SBOM) | the same |
| The same commit and the same SDK give the same bytes | [ci.yml](../.github/workflows/ci.yml) builds twice in different folders and compares |
| Users see what changed, and a server can go back to the version before | people: [CHANGELOG.md](../CHANGELOG.md), [how to go back](en/server.md#update) |

## 7. The server can be operated by somebody who did not write it

| Has to be true | Checked by |
|---|---|
| One command says what is wrong and what to do | `deskcaption-server doctor`, a test for every problem it knows |
| Monitoring sees delay, lost sentences and errors | [/health and /metrics](en/operations.md#metrics) |
| Access can be given and taken for each person, at once | tests of invites and revoking |
| Backup, update and moving to a new address are described | people: [operations.md](en/operations.md), [server.md](en/server.md#update) |

## 8. The next developer finds their way

| Has to be true | Checked by |
|---|---|
| How it is built, and why | people: [architecture.md](architecture.md), [decisions.md](decisions.md) |
| One command sets up a development PC, one runs all tests | `scripts/setup_dev.ps1`, `app/build.ps1 -Test` |
| How to contribute, and what is expected | people: [CONTRIBUTING.md](../CONTRIBUTING.md) |

## 9. It respects people

| Has to be true | Checked by |
|---|---|
| Nothing leaves the PC without a choice of the user; no telemetry | people: [PRIVACY.md](../PRIVACY.md) lists every address and every file |
| Captions, translations, keys and tokens are in no log | tests search the logs of the app and the server for them |
| Everything can be reached with the keyboard | UI tests go through every window with Tab and press most keys of the [guide](en/personal.md#keyboard) |
| Screen readers can read every part of the windows | UI tests with Axe.Windows |
| Who may use the program for free, and who needs a commercial license, is said before the first caption | the first page of setup and `deskcaption-server setup`; tests look for it. Explained in [COMMERCIAL.md](../COMMERCIAL.md) |
| Models and libraries allow commercial use, and their licenses are shown before the download | people: [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) |

## Not checked yet

Said openly, because nobody should find out by surprise:

- The server on an NVIDIA card with the parts that are new in 2.0 ([list](en/server.md#what-was-tested))
- Accuracy and speed of the server's models on a graphics card: the [benchmarks](benchmarks.md) have them on the processor
- A real PC with an ARM processor and its graphics: tested on a virtual machine without a graphics card
- The Windows service after a restart of the PC, and the click that gives it administrator rights: the rest is tested on every change of the main branch
- The windows with a real screen reader and somebody who needs one
- Releases are not signed with a Windows certificate. With Microsoft's example policy for Smart App Control, Windows blocked the app
- Meetings with several voices, music or bad telephone sound: the benchmark has clear, read sentences
