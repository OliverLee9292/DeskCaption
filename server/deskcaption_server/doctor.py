"""deskcaption-server doctor: one line per part of the server, and what to do when a part is not right."""

import asyncio
import os
import subprocess
from collections.abc import Callable, Iterator

from . import certificates, hardware
from .app import new_llama
from .catalog import cut_short, package_of
from .config import Config
from .downloads import damaged, is_file
from .invites import Invites
from .llama import TESTED_BUILD, build_number
from .messages import tr
from .network import port_problem
from .selftest import advice, check_speech, check_translation, server_state
from .speech import WhisperEngine

Line = tuple[str, str, str]  # "ok", "warn" or "FAIL"; what was found; what to do


def doctor(config: Config, test_models: bool = True, say: Callable[[str], None] = print) -> int:
    failed = 0
    for state, found, fix in _checks(config, test_models):
        failed += state == "FAIL"
        say(f"{state:4}  {found}" + (f"\n      -> {fix}" if fix else ""))
    say(tr("everything needed is in place") if not failed else tr("1 problem to fix") if failed == 1 else tr("{} problems to fix", failed))
    return 1 if failed else 0


def _checks(config: Config, test_models: bool) -> Iterator[Line]:
    yield "ok", tr("settings {}: port {}, translation into {}", config.path, config.port, tr(config.language.name)), ""
    yield from _certificate(config)
    running = server_state(config)
    yield from _network(config, running)
    invites = Invites(config.data, config.token).list()
    if invites:
        yield "ok", tr("invites: {}", len(invites)), ""
    else:
        yield "warn", tr("nobody can connect yet"), "deskcaption-server invite --name TEXT"

    files_ok = True
    for what, path in (
        (tr("speech model"), config.whisper_model),
        (tr("translation model"), config.llm_model),
        ("llama.cpp", config.llama_server),
    ):
        if path == config.speech_model:  # a name instead of a folder
            yield "ok", tr("{}: {}, which faster-whisper keeps in its own folder", what, path), ""
        elif short := cut_short(path, config.root):
            yield "warn", tr("{}: {} is not the file that setup installs", what, path), short
        elif problem := _damage(config, path):
            files_ok = False
            yield "FAIL", f"{what}: {problem}", "deskcaption-server setup"
        else:
            yield "ok", f"{what}: {path}" + ("" if package_of(path, config.root) else tr(" (your own, not compared with a known file)")), ""
    program = config.llama_server
    if files_ok and package_of(program, config.root) is None and build_number(config.resolve(program)) != TESTED_BUILD:
        yield "warn", tr("llama-server is not build {}, the tested one", TESTED_BUILD), "deskcaption-server setup"

    card_ok = True
    for state, found, fix in _graphics(config, running):
        card_ok &= state == "ok"
        yield state, found, fix
    if running:
        yield "ok", tr("the models are in use by the running server and were not started a second time"), ""
    elif not test_models or not files_ok or not card_ok:
        yield (
            "warn",
            tr("the models were not started"),
            tr("fix the points above") if test_models else tr("leave out --no-models to start them"),
        )
    else:
        yield from _models(config)


def _certificate(config: Config) -> Iterator[Line]:
    if problem := certificates.problem(config.certificate, config.key):
        yield "FAIL", tr(problem), tr(certificates.advice(problem))
    elif not certificates.names_host(config.certificate, config.host_ip):
        yield "FAIL", tr("the certificate does not name {}", config.host_ip), tr("deskcaption-server setup (then new invites)")
    elif (days := certificates.days_left(config.certificate)) < 60:
        yield "warn", tr("the certificate ends in {} days", days), tr("deskcaption-server setup --new-certificate (then new invites)")
    else:
        yield "ok", tr("certificate for {}, {} years left", config.host_ip, days // 365), ""


def _network(config: Config, running: str) -> Iterator[Line]:
    if port_problem(config.host_ip, 0):
        yield (
            "warn",
            tr("{} is not an address of this PC", config.host_ip),
            tr("right if a router forwards it here; otherwise: deskcaption-server setup --host ADDRESS (then new invites)"),
        )
    if running == "running":
        yield "ok", tr("this server is running on port {}", config.port), ""
    elif running:
        yield (
            "warn",
            tr("this server is still starting, or it runs with an older address, port or certificate"),
            tr("wait a minute; if this line stays: Restart-Service DeskCaption"),
        )
    elif problem := port_problem(config.bind, config.port):
        yield (
            "FAIL",
            tr("port {} cannot be used: {}", config.port, problem),
            tr("close that program, or: deskcaption-server setup --port 18444 (then new invites)"),
        )
    else:
        yield "ok", tr("port {} is free", config.port), ""
    if os.name == "nt":
        rule = subprocess.run(["netsh", "advfirewall", "firewall", "show", "rule", f"name=DeskCaption {config.port}"], capture_output=True)
        if rule.returncode == 0:
            yield "ok", tr('Windows Firewall has the rule "DeskCaption {}"', config.port), ""
        else:
            yield (
                "warn",
                tr("Windows Firewall has no rule for port {}, so other PCs may not get through", config.port),
                tr("scripts\\install_service.ps1 as administrator, or let your security software allow the port"),
            )


def _damage(config: Config, path: str) -> str:
    """What is wrong with the files a setting names, "" if nothing."""
    package, target = package_of(path, config.root), config.resolve(path)
    if not target.exists():
        return tr("{} does not exist", target)
    if package is None:
        return ""
    if package.unpack:
        return damaged(target.parent)
    wrong = [f.name for f in package.files if not is_file(config.root / package.folder / f.name, f)]
    return tr("{}: not the expected content", ", ".join(wrong)) if wrong else ""


def _graphics(config: Config, running: str) -> Iterator[Line]:
    if config.speech_device == "cpu" and config.llm_device == "none":
        yield "ok", tr("everything runs on the processor, which suits one or two PCs"), ""
        return
    gpu = hardware.read_gpu()
    if not gpu:
        yield (
            "FAIL",
            tr("the settings want an NVIDIA card, but nvidia-smi finds none"),
            tr("install the driver, or: deskcaption-server setup --processor"),
        )
    elif not running and gpu.free_mb < hardware.memory_needed(config.speech_compute, config.llm_model):
        yield (
            "warn",
            tr("{}: only {} of {} MB graphics memory are free", gpu.name, gpu.free_mb, gpu.total_mb),
            tr("close other programs that use the card; captions become very slow when it is full"),
        )
    else:
        yield "ok", tr("{}, driver {}, {} of {} MB free", gpu.name, gpu.driver_text, gpu.free_mb, gpu.total_mb), ""


def _models(config: Config) -> Iterator[Line]:
    try:
        yield "ok", check_speech(WhisperEngine(config.speech_model, config.speech_device, config.speech_compute)), ""
    except Exception as e:
        yield "FAIL", tr("speech model: {}", e), advice(config, "whisper_model")
    try:
        yield "ok", asyncio.run(check_translation(config, new_llama(config))), ""
    except Exception as e:
        yield "FAIL", str(e), advice(config, "llm_model")
