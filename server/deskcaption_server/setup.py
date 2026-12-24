"""deskcaption-server setup: from a fresh copy of the repository to a tested server. Safe to run again at any time."""

import asyncio
from collections.abc import Callable
from dataclasses import dataclass, replace
from pathlib import Path

from . import certificates, hardware
from .app import new_llama
from .catalog import PACKAGES, Package, package_of
from .config import Config, ConfigError, is_address, load
from .downloads import Downloader, DownloadError, remaining, require_space
from .files import OnlyOne
from .hardware import Choice, Hardware
from .invites import Invites
from .languages import LANGUAGES
from .llama import TESTED_BUILD, build_number
from .messages import says_no, tr, windows_language
from .releases import EXE, file_version, new_invite, numbers, publish, published
from .selftest import SelfTestError, advice, check_speech, check_translation, server_state
from .speech import WhisperEngine

Say = Callable[[str], None]
Ask = Callable[[str], str]
Settings = dict[str, str | int | None]
PARTS = {"speech": "whisper_model", "translation": "llm_model", "llama": "llama_server"}  # option of setup: its setting


@dataclass
class Options:
    host: str = ""
    port: int = 0
    language: str = ""
    speech: str = ""  # package ids; "" = keep what is there, or choose by hardware
    translation: str = ""
    llama: str = ""
    processor: bool = False
    folder: Path | None = None  # --from
    yes: bool = False
    new_certificate: bool = False
    test: bool = True


def setup(
    path: Path, options: Options, ask: Ask = input, say: Say = print, hw: Hardware | None = None, downloader: Downloader | None = None
) -> int:
    with OnlyOne(path.parent / "data" / "setup.lock", tr("another setup is running; wait until it is done")):
        first_time = not path.exists()
        config = before = Config(path=path) if first_time else load(path)
        problem = certificates.problem(config.certificate, config.key)
        if problem and problem != certificates.MISSING and not options.new_certificate:
            raise ConfigError(f"{problem}; {tr(certificates.ADVICE)}")
        running = server_state(config)  # now: it goes on with the old port and certificate
        hw = hw or hardware.read()
        say(
            tr(
                "DeskCaption is free for noncommercial use. Use for a business needs a commercial license, see COMMERCIAL.md. "
                "By continuing you accept the license in the file LICENSE."
            )
        )
        say(_describe(hw))

        # everything is asked first, so the long part can run alone
        if options.yes:
            ask = _take_the_suggestion
        settings: Settings = {"host_ip": _host(config, options, ask, say), **_language(config, options, ask, say, first_time)}
        suits = hardware.choose(hw)
        options = _with_better_parts(config, suits, options, ask, say)
        choice = _choose(hw, options)
        models, packages = _packages(config, options, choice, hw)
        if options.port or first_time:
            settings["port"] = options.port or config.port
        for note in choice.notes if first_time or models else ():
            say(tr("Note: {}", note))
        downloader = downloader or Downloader(options.folder, say)
        if not _agreed(packages, downloader, config.root, ask, say):
            return 1

        config = config.save(**settings, **models, suggested=" ".join(_parts(suits).values()))
        _connection(config, before, options.new_certificate, say)
        for package in packages:
            downloader.install(package, config.root)
        if running:
            say(
                tr(
                    "The server is running, so the models were not started a second time. Restart it to use changed settings: "
                    "Restart-Service DeskCaption"
                )
            )
        elif options.test:
            _test(config, hw, say)
        _publish(config, say)
        _next_steps(config, say)
        return 0


def _take_the_suggestion(question: str) -> str:
    return ""


def _choose(hw: Hardware, options: Options) -> Choice:
    if options.processor and hw.gpu:
        choice = hardware.choose(Hardware(None, hw.memory_gb, hw.cores))
        choice.notes[0] = tr("The graphics card is not used, as you asked.")
        return choice
    return hardware.choose(hw)


DOCTOR = r"server\.venv\Scripts\deskcaption-server.exe doctor"


def _describe(hw: Hardware) -> str:
    card = tr("no NVIDIA card")
    if gpu := hw.gpu:
        card = tr("{}, driver {}, {} of {} MB free", gpu.name, gpu.driver_text, gpu.free_mb, gpu.total_mb)
    return tr("This PC: {}; {:.0f} GB memory; {} processor threads", card, hw.memory_gb, hw.cores)


def _host(config: Config, options: Options, ask: Ask, say: Say) -> str:
    host = options.host or config.host_ip
    found = "" if host else hardware.lan_address()
    if options.yes:
        host = host or found
    if not host and not options.yes:
        say(tr("The address of this PC goes into every invite, so it has to stay the same. Enter takes the answer in brackets."))
    while not host and not options.yes:
        answer = ask(tr("Address the other PCs reach this one at") + (f" [{found}]: " if found else ": ")).strip() or found
        if is_address(answer):
            return answer
        say(tr('"{}" is not an address. It looks like 192.168.0.10 or caption.example', answer))
    if not is_address(host):
        raise ConfigError(tr('"{}" is not an address; give one with --host 192.168.0.10', host))
    return host


def _language(config: Config, options: Options, ask: Ask, say: Say, first_time: bool) -> Settings:
    code = options.language
    if not code and first_time:
        usual = windows_language()
        usual = usual if usual in LANGUAGES else "en"
        say(tr("Translate into which language?") + "\n  " + ", ".join(f"{code} {tr(known.name)}" for code, known in LANGUAGES.items()))
        question = tr("Language [{}]: ", usual)
        while (code := ask(question).strip().lower() or usual) not in LANGUAGES:
            say(tr('"{}" is not in the list', code))
    if not code or (code == config.target_language_code and not first_time):
        return {}
    if code not in LANGUAGES:
        raise ConfigError(tr('"{}" is not in the list: {}', code, ", ".join(LANGUAGES)))
    return {"target_language_code": code, "target_language": None, "translation_style": None}


def _parts(choice: Choice) -> dict[str, str]:
    return {"speech": choice.speech, "translation": choice.translation, "llama": choice.llama}


def _with_better_parts(config: Config, suits: Choice, options: Options, ask: Ask, say: Say) -> Options:
    """After a new driver or card, other parts can suit this PC than at the last setup. Offers them in place of those that setup
    chose then; what the administrator chose stays."""
    last = dict(zip(PARTS, str(config.raw.get("suggested", "")).split(), strict=False))
    changes = {
        part: new
        for part, new in _parts(suits).items()
        if last.get(part, new) != new
        and not getattr(options, part)
        and last[part] in PACKAGES
        and PACKAGES[last[part]].path == config.raw.get(PARTS[part])
    }
    by_choice_on_processor = config.speech_device == "cpu" and "speech" not in changes
    if not changes or suits.device == "cpu" or options.processor or by_choice_on_processor:
        return options
    say(tr("This PC can now use: ") + "; ".join(tr(PACKAGES[new].title) for new in changes.values()))
    if says_no(ask(tr("Change to that? [Y/n] "))):
        say(tr("To do it later: deskcaption-server setup ") + " ".join(f"--{part} {new}" for part, new in changes.items()))
        return options
    for part, new in changes.items():
        options = replace(options, **{part: new})  # type: ignore[arg-type]
    return options


def _packages(config: Config, options: Options, choice: Choice, hw: Hardware) -> tuple[Settings, list[Package]]:
    """The settings to change, and the packages to have. The administrator's own files stay; only an old llama.cpp is replaced."""
    settings: Settings = {}
    packages: list[Package] = []

    def new(key: str, current: str, asked: str, suggested: str, own_file_is_fine: bool, usable: bool = True) -> bool:
        """Decides about one setting. True if it now names another package."""
        ours = package_of(current, config.root)
        if not asked and key in config.raw and usable and (ours or own_file_is_fine):
            packages.extend([ours] if ours else [])
            return False
        packages.append(PACKAGES[asked or suggested])
        settings[key] = packages[-1].path
        return True

    to_processor = options.processor and config.speech_device != "cpu"
    speech = Path(config.speech_model)
    here = speech.exists() or not speech.is_absolute()  # a name: faster-whisper has it in its own folder
    if new("whisper_model", config.whisper_model, options.speech, choice.speech, here, not to_processor):
        settings |= {"speech_device": choice.device, "speech_compute": choice.compute or None}
    new("llm_model", config.llm_model, options.translation, choice.translation, config.resolve(config.llm_model).exists(), not to_processor)
    if not hw.windows:
        if not config.resolve(config.llama_server).exists():
            raise ConfigError(
                tr(
                    "setup has llama.cpp for Windows only. Build or download b{} yourself and name its program in {}: "
                    '{{"llama_server": "/opt/llama/llama-server"}}. Then run setup again',
                    TESTED_BUILD,
                    config.path,
                )
            )
        return settings, packages
    program = config.resolve(config.llama_server)
    if new("llama_server", config.llama_server, options.llama, choice.llama, program.exists() and build_number(program) == TESTED_BUILD):
        settings["llama_dll_dir"] = None
    if choice.device == "cpu" and settings:
        settings |= {"llm_device": "none", "llm_parallel": choice.parallel}
    elif "speech_device" in settings and config.llm_device == "none":
        settings |= {"llm_device": None, "llm_parallel": None}
    return settings, packages


def _agreed(packages: list[Package], downloader: Downloader, root: Path, ask: Ask, say: Say) -> bool:
    say(tr("Needed (files that are here are checked, which can take a minute):"))
    missing = []
    for package in packages:
        files = downloader.missing(package, root)
        missing += files
        say(
            "  "
            + tr("{}: {:.2f} GB, license {}", tr(package.title), package.size / 1e9, tr(package.license))
            + ("" if files else " " + tr("(already here)"))
        )
    if not missing:
        return True
    if downloader.folder and (absent := [f for f in missing if not downloader.find(f)]):
        raise DownloadError(
            "\n".join([tr("these files are not in {}:", downloader.folder), *(f"  {f.name}  {f.size:,} B  {f.urls[0]}" for f in absent)])
        )
    require_space(root, packages, missing)
    size = remaining(root, packages, missing) / 1e9
    return bool(downloader.folder) or not says_no(ask(tr("Download {:.1f} GB to {}? [Y/n] ", size, root)))


def _connection(config: Config, before: Config, renew: bool, say: Say) -> None:
    """Makes the certificate if needed, and tells when the codes that were handed out do not work any more."""
    changed = config.certificate.exists() and (config.host_ip, config.port) != (before.host_ip, before.port)
    usable = config.certificate.exists() and config.key.exists() and not renew
    if not usable or not certificates.names_host(config.certificate, config.host_ip):
        changed = config.certificate.exists()
        certificates.create(config.host_ip, config.certificate, config.key)
        say(tr("new certificate for {}", config.host_ip))
    if changed:
        say(tr("Every app needs a new invite code now: the old codes name the old address, port or certificate."))
    if changed and config.port != before.port:
        say(
            tr(
                "Run {} again to open the new port in the firewall. To close the old one, as administrator: "
                'Remove-NetFirewallRule -DisplayName "DeskCaption {}"',
                _service_file(config),
                before.port,
            )
        )


def _test(config: Config, hw: Hardware, say: Say) -> None:
    needed = hardware.memory_needed(config.speech_compute, config.llm_model)
    if config.speech_device == "cuda" and hw.gpu and hw.gpu.free_mb < needed:
        say(
            tr(
                "The models were not tested: they need about {} MB graphics memory and {} MB are free. Free some, then run: {}",
                needed,
                hw.gpu.free_mb,
                DOCTOR,
            )
        )
        return
    model = "speech model"
    say(tr("testing the speech model"))
    try:
        say("  " + check_speech(WhisperEngine(config.speech_model, config.speech_device, config.speech_compute)))
        model = "translation model"
        say(tr("testing the translation model"))
        say("  " + asyncio.run(check_translation(config, new_llama(config))))
    except Exception as e:
        what = str(e) if isinstance(e, SelfTestError) else tr("the {} does not work ({}: {})", tr(model), type(e).__name__, e)
        what_to_do = advice(config, "whisper_model" if model == "speech model" else "llm_model")
        raise ConfigError(what + "\n" + tr("What to do: {}", what_to_do)) from e


def _publish(config: Config, say: Say) -> None:
    """The server download has the app in it, so the first setup, and the one after an update of the server, offers it to the team."""
    app, now = config.root / EXE, published(config)
    if app.is_file() and (now is None or numbers(file_version(app.read_bytes())) > numbers(now.version)):
        publish(config, app)
        say(tr("The app for the team is published: every app offers it as an update."))


def _service_file(config: Config) -> str:
    """In the download there are files to double-click; a copy of the source code has only the scripts."""
    return "install-service.cmd" if (config.root / "install-service.cmd").is_file() else r"scripts\install_service.ps1"


def _next_steps(config: Config, say: Say) -> None:
    say("\n" + tr("The server is set up for https://{}. Settings: {}", config.address, config.path) + "\n\n" + tr("Next:"))
    if (config.root / "invite.cmd").is_file():
        say(f"  {'install-service.cmd':22}  {tr('start it with Windows and open the firewall')}")
        say(f"  {'invite.cmd':22}  {tr('invite somebody: makes a folder with the app to hand out')}")
        say("\n" + tr("To check everything:") + "  " + DOCTOR)
        return
    for command, purpose in (
        ("deskcaption-server run", tr("start it in this window")),
        (r"scripts\install_service.ps1", tr("or: start it with Windows and open the firewall (as administrator)")),
        ("deskcaption-server invite --name TEXT", tr("another invite code")),
        ("deskcaption-server doctor", tr("check everything")),
    ):
        say(f"  {command:37}  {purpose}")
    if not Invites(config.data).list():
        name, code = new_invite(config)
        say("\n" + tr('Invite code "{}" for the app. It gives access, so treat it like a password:', name) + f"\n\n{code}")
