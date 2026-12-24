# Contributing

Bug reports, fixes, tests, translations of the interface and better texts are welcome. For a larger change, please open an issue first, so
that nobody works in vain. Weaknesses in security go to [SECURITY.md](SECURITY.md), questions to [SUPPORT.md](SUPPORT.md).

## Where things are

| Folder | Content |
|---|---|
| `app/src/DeskCaption.Core` | everything without windows: sound, speech detection, recognition, translation, downloads, settings, the connection to a team server |
| `app/src/DeskCaption` | the program: caption window (WinForms), setup and settings (WPF), installation |
| `app/src/DeskCaption/Strings.cs` | every text a user sees, in Korean and English |
| `app/src/DeskCaption.Core/Assets/models.json` | the models and model programs the app downloads |
| `app/tests` | tests of the core, and tests that operate the real program through UI Automation |
| `server` | the team server (Python) and its tests |
| `bench` | measures accuracy and speed with public recordings, see [benchmarks.md](docs/benchmarks.md) |
| `packaging` | the files that only the server download has |
| `scripts` | set up a development PC, build and test the four downloads, install the server, load test, checks of the repository |
| `docs` | guides in English and Korean, and the pages for developers |

Start with [architecture.md](docs/architecture.md). Why things are the way they are is in [decisions.md](docs/decisions.md), and what a change has to hold up to
is in [quality.md](docs/quality.md).

The app is C# for .NET Framework 4.8, because every supported Windows has it. The project builds with the .NET SDK 10.

## Set up

You need Windows 10 or 11, Git, and Python 3.11, 3.12 or 3.13.

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force   # only for this window
.\scripts\setup_dev.ps1
```

If `python` starts another version, name the right one: `.\scripts\setup_dev.ps1 -Python C:\Python313\python.exe`.

This puts the .NET SDK into `tools\dotnet` and the server with its tools into `server\.venv`. It needs no administrator rights and changes
nothing else on your PC. For the app alone, a .NET 10 SDK of your own is enough, 10.0.400 or later.

## Build and test the app

```powershell
.\app\build.ps1 -Test          # program in artifacts\, results and coverage in artifacts\tests
.\scripts\app_selftest.ps1     # pictures of every window in artifacts\selftest
```

The tests need no sound, network, models or graphics card. They use folders of their own and leave an installed DeskCaption alone. Where there is
a desktop, windows appear for some seconds. After a change to a window, look at the pictures in both languages.

Some tests are off by default. They run in `.\app\build.ps1 -Test` when these environment variables are set:

| Variable | Test |
|---|---|
| `DESKCAPTION_TEST_STORE` | the folder in which an app keeps the recommended models (`models` and `engines` are in it): recognizes and translates with them, and moves them to another folder while captions run |
| `DESKCAPTION_TEST_DOWNLOAD=1` | together with the variable above: downloads a model program from its real address, also in place of a damaged one |
| `DESKCAPTION_TEST_SERVER` | the settings file of a server for tests, made with `deskcaption-server --config <file> setup`: joins it with an invite, gets captions, translations and an update, and loses access when the invite is revoked. The test publishes this build on that server, so never name a server that people use |
| `DESKCAPTION_TEST_SOUND=1` | on a PC with sound and a desktop: opens the real sound device and hides the window from screen sharing |
| `DESKCAPTION_PICTURES` | a folder: draws the pictures for the README into it. `scripts/make_pictures.py demo <folder>` makes `docs/images` from them |

To try the program by hand without touching an installed one, give it a folder of its own:

```powershell
$env:DESKCAPTION_HOME = "$env:TEMP\deskcaption-try"
.\artifacts\DeskCaption.exe
```

## Test the server

```powershell
cd server
.\.venv\Scripts\python.exe -m ruff check . ..\scripts ..\bench
.\.venv\Scripts\python.exe -m ruff format . ..\scripts ..\bench
.\.venv\Scripts\python.exe -m mypy
.\.venv\Scripts\python.exe -m pytest --cov
```

These need no graphics card and no models. How to run a real server is in the [guide for the server](docs/en/server.md), and how to measure one in
[operations.md](docs/en/operations.md#how-many-pcs).

## Build and test the downloads

```powershell
.\scripts\package.ps1                          # the four downloads and SHA256SUMS.txt in artifacts\release
.\scripts\test_package.ps1                     # unpacks each one, draws every window, installs both servers
.\scripts\test_package.ps1 -Download           # also gets the models, runs the Korean server and connects two simulated PCs to it
# the same, then registers that server as a Windows service, lets it crash and removes it; as administrator, in a virtual machine
.\scripts\test_package.ps1 -Download -Service
.\scripts\test_install.ps1                     # installs, starts and removes the personal app; only on a PC that does not use it
```

## Check the repository

```powershell
python scripts\check_repo.py
```

It finds broken links, guides whose English and Korean versions differ in structure, version numbers that do not agree, downloads and actions that are
not fixed, and private data. GitHub runs it for every pull request.

## Change a model

Measure before and after with [`bench`](docs/benchmarks.md#when-a-model-changes) and put the results into the pull request. `python bench\report.py --against old new`
says whether the new one is worse in a language.

## Rules for changes

- **Privacy first.** No telemetry. Never write captions, sound, keys or tokens to a log. If a change sends or stores something new, say so in
  the pull request, in [PRIVACY.md](PRIVACY.md) and in the app.
- **Downloads are fixed.** A new or changed file needs its size and SHA-256 in the source code, and its license in
  [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Models and packages need a license that allows commercial use, and nothing under the GPL or AGPL
  goes into the program or the downloads.
- **One small program.** The app stays a single file that installs without administrator rights. A new package needs a good reason.
- **Both languages.** New texts go into `Strings.cs`, and changes of the guides into `docs/en` and `docs/ko`. If you know only one language, write that
  and mark the other in the pull request.
- **Everybody can use it.** Everything works with the keyboard and with a screen reader; the UI tests check this.
- **Old and new fit together.** The [protocol](docs/protocol.md) may get new fields and messages. Existing ones do not change.
- **Style.** Short, simple code. Comments are in plain English and say why, not what. No warnings. `tools\dotnet\dotnet.exe csharpier format app` formats
  the C# code, `ruff format` the Python code, and GitHub checks that it was done.
- **Tests.** A fix comes with a test that fails without it. A new function comes with tests.
- **Packages.** `packages.lock.json` and `requirements*.txt` hold versions with hashes. Commit them together with a change of packages. After a new
  version in a `.csproj`, run `tools\dotnet\dotnet.exe restore --force-evaluate` in every folder with a `packages.lock.json`. The first lines of each
  `requirements*.txt` have the command that writes it; `--upgrade` takes the newest versions. Take a version that is at least a week old.
- Add a line to the top section of [CHANGELOG.md](CHANGELOG.md) if users or administrators notice the change.

## No secrets, no private data

Do not commit API keys, invite codes, `config.json`, certificates, names, internal addresses or recordings of real people. This also counts for
test data, pictures and logs. Every pull request is searched for secrets. If one got in, make it invalid at once; deleting it from the history is not
enough.

## Sign your commits off: the contributor terms

DeskCaption is free for noncommercial use and sold for business use, so every contribution comes with the [contributor terms](CLA.md): you keep your
copyright, and the maintainer may license your contribution to others, also for money. With `git commit -s` you add a line
`Signed-off-by: Name <address>` and accept them. The address can be the private one that GitHub gives you. If you used an AI tool, check the result as if somebody else had
written it. You answer for it.

## Pull requests

Keep one pull request to one subject. Describe what changes for the user and how you tested it. The checks on GitHub must pass before a
review.

## Releases (maintainers)

1. In `CHANGELOG.md`, change `## [X.Y.Z] - Unreleased` to the date.
2. Set the version in `app/Directory.Build.props` and `server/deskcaption_server/__init__.py`.
3. Push a tag `vX.Y.Z`. GitHub Actions run every check of `ci.yml`, build the four downloads, install them, and prepare a draft release with
   `SHA256SUMS.txt`, the lists of components (SBOM), a signed attestation and the section of the changelog.
4. Get the four files from the draft. Start both apps and one server on a PC, then publish the draft. Apps offer the update from then on.
