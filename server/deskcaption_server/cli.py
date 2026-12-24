"""The command deskcaption-server."""

import argparse
import logging
import logging.handlers
import os
import sys
from pathlib import Path

from . import __version__, certificates, config, doctor, network, releases, setup
from .catalog import PACKAGES
from .config import Config, ConfigError
from .downloads import DownloadError
from .files import OnlyOne
from .invites import Invites
from .languages import LANGUAGES
from .messages import tr, use

log = logging.getLogger("deskcaption")


def main(arguments: list[str] | None = None) -> int:
    for stream in (sys.stdout, sys.stderr):  # a Korean console cannot show every language; better a "?" than a crash
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(errors="replace", line_buffering=True)
    args = _parser().parse_args(arguments)
    try:
        path = Path(args.config).resolve() if args.config else config.default_path()
        if args.command == "setup":
            return _setup(path, args)
        result: int = args.work(config.load(path), args)
        return result
    except (ConfigError, DownloadError, OSError) as e:
        print(tr("error: {}", e), file=sys.stderr)
        return 1
    except (KeyboardInterrupt, EOFError):
        print(tr("stopped"), file=sys.stderr)
        return 130


def _parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="deskcaption-server", description=tr("Team server of DeskCaption."))
    parser.add_argument(
        "--config", metavar="FILE", help=tr("settings file (default: server/config.json of this copy, or DESKCAPTION_CONFIG)")
    )
    parser.add_argument("--version", action="version", version=__version__)
    commands = parser.add_subparsers(dest="command", required=True, metavar="COMMAND")

    p = commands.add_parser("setup", help=tr("download, configure and test everything; safe to run again"))
    p.add_argument("--host", default="", help=tr("address the other PCs reach this one at"))
    p.add_argument("--port", type=int, default=0)
    p.add_argument("--language", default="", choices=["", *LANGUAGES], metavar="CODE", help=tr("translate into: ") + ", ".join(LANGUAGES))
    p.add_argument("--speech", default="", choices=["turbo", "small"], help=tr("speech model (default: by hardware)"))
    p.add_argument("--translation", default="", choices=["gemma", "hy-mt3"], help=tr("translation model (default: by hardware)"))
    p.add_argument(
        "--llama", default="", choices=[i for i in PACKAGES if i.startswith("llama-")], help=tr("llama.cpp build (default: by hardware)")
    )
    p.add_argument("--processor", action="store_true", help=tr("do not use the graphics card"))
    p.add_argument("--from", dest="folder", type=Path, metavar="FOLDER", help=tr("take the files from here; nothing is downloaded"))
    p.add_argument("--new-certificate", action="store_true", help=tr("replace the certificate; every app then needs a new invite code"))
    p.add_argument("--no-test", action="store_true", help=tr("do not start the models at the end"))
    p.add_argument("--yes", action="store_true", help=tr("ask nothing, take the suggested answers"))

    commands.add_parser("run", help=tr("start the server")).set_defaults(work=_run)
    p = commands.add_parser("doctor", help=tr("check every part"))
    p.add_argument("--no-models", action="store_true", help=tr("do not start the models"))
    p.set_defaults(work=lambda c, a: doctor.doctor(c, not a.no_models))
    p = commands.add_parser("invite", help=tr("print a new invite code"))
    p.add_argument("--name", default="", help=tr("for whom it is; needed to revoke it"))
    p.set_defaults(work=_invite)
    commands.add_parser("invites", help=tr("list the invites")).set_defaults(work=_invites)
    p = commands.add_parser("revoke", help=tr("end an invite and its connections"))
    p.add_argument("name")
    p.set_defaults(work=_revoke)
    p = commands.add_parser("publish-app", help=tr("offer an app build to all apps as an update"))
    p.add_argument("exe", type=Path, nargs="?", help=tr("the app (default: the one that came with this server)"))
    p.add_argument("--version", default="", help=tr("if the file does not say it"))
    p.add_argument("--without-invite", action="store_true", help=tr("do not add the shared token of the settings"))
    p.set_defaults(work=lambda c, a: _say(releases.publish(c, a.exe or c.root / releases.EXE, a.version, not a.without_invite)))
    p = commands.add_parser("make-client", help=tr("make a folder with the app and an invite to hand out"))
    p.add_argument("folder", type=Path)
    p.add_argument("--exe", type=Path, help=tr("the app (default: the published one)"))
    p.add_argument("--name", default="", help=tr("name of the invite (default: the folder's name)"))
    p.set_defaults(work=lambda c, a: _say(releases.make_client(c, a.folder, a.exe, a.name)))
    return parser


def _say(text: str) -> int:
    print(text)
    return 0


def _setup(path: Path, args: argparse.Namespace) -> int:
    import truststore

    truststore.inject_into_ssl()  # before the first connection: company networks sign with a root that only Windows knows
    return setup.setup(
        path,
        setup.Options(
            args.host,
            args.port,
            args.language,
            args.speech,
            args.translation,
            args.llama,
            args.processor,
            args.folder,
            args.yes,
            args.new_certificate,
            not args.no_test,
        ),
    )


def _invite(c: Config, args: argparse.Namespace) -> int:
    name, code = releases.new_invite(c, args.name)
    print(tr('invite "{}" for {}. It gives access, so treat it like a password.', name, c.address), file=sys.stderr)
    return _say(code)


def _invites(c: Config, _: argparse.Namespace) -> int:
    for i in Invites(c.data, c.token).list():
        print(tr("{:30}  created {:22}  last seen {}", i.name, i.created or "-", i.seen or tr("never")))
    return 0


def _revoke(c: Config, args: argparse.Namespace) -> int:
    if not Invites(c.data).revoke(args.name):
        raise ConfigError(
            tr(
                'there is no invite named "{}"; the list: deskcaption-server invites. The shared token is "token" '
                "in the settings: remove it there and restart",
                args.name,
            )
        )
    return _say(tr('"{}" is revoked; a running server ends its connections within seconds', args.name))


def _run(c: Config, _: argparse.Namespace) -> int:
    speech = Path(c.speech_model)
    for path in (c.resolve(c.llama_server), c.resolve(c.llm_model), *([speech] if speech.is_absolute() else [])):
        if not path.exists():
            raise ConfigError(tr("{} does not exist; run: deskcaption-server setup", path))
    if problem := certificates.problem(c.certificate, c.key):
        raise ConfigError(f"{tr(problem)}; {tr(certificates.advice(problem))}")
    with OnlyOne(c.lock, tr("this server is already running"), wait=3):  # a little patience: doctor looks at the lock too
        return _serve(c)


def _serve(c: Config) -> int:
    from .app import create_app

    try:  # now, not after the models are loaded
        listener = network.reserve(c.bind, c.port)
    except OSError:
        why = network.port_problem(c.bind, c.port) or tr("try again")
        raise ConfigError(tr("cannot listen on {}, port {}: {}", c.bind, c.port, why)) from None
    c.logs.mkdir(parents=True, exist_ok=True)
    file = logging.handlers.RotatingFileHandler(c.logs / "server.log", maxBytes=10 << 20, backupCount=3, encoding="utf-8")
    logging.basicConfig(level=logging.WARNING, format="%(asctime)s %(levelname)s %(message)s", handlers=[file, logging.StreamHandler()])
    log.setLevel(logging.INFO)
    use("en")  # from here on it is written to the log
    broken = False

    def on_broken() -> None:
        nonlocal broken
        broken = server.should_exit = True

    server = network.WebServer(create_app(c, on_broken=on_broken), c, listener, on_broken)
    server.run()
    if broken:
        _leave(1)
    return 0 if server.started else 1


def _leave(code: int) -> None:
    """At once: a normal exit waits for the thread of the speech model, which may never come back. The service then starts again."""
    logging.shutdown()
    os._exit(code)
