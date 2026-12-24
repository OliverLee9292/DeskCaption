"""One known sentence through each model. A list of hardware cannot tell whether a driver works, and some give wrong text
without any error."""

import contextlib
import difflib
import hashlib
import re
import socket
import ssl
import time
import wave
from pathlib import Path

from . import certificates
from .audio import RATE, Samples, from_pcm
from .catalog import cut_short
from .config import Config
from .files import is_locked
from .languages import Language
from .llama import LlamaServer
from .messages import tr
from .speech import Engine
from .translation import Translator

SPOKEN = "The Internet combines elements of both mass and interpersonal communication."
# letters that prove the answer is in the target language, where its script differs from English
_SCRIPTS = {"ko": "가-힣", "ja": "぀-ヿ", "zh": "一-鿿", "ru": "Ѐ-ӿ", "uk": "Ѐ-ӿ", "th": "฀-๿", "hi": "ऀ-ॿ", "ar": "؀-ۿ"}


class SelfTestError(Exception):
    pass


def server_state(config: Config) -> str:
    """ "running"; "other" when the server of this folder runs but does not answer with the port and certificate of the settings,
    because it is still starting or they were changed since; "" when it does not run."""
    # without a certificate nothing of ours can answer, and whatever listens there is left alone
    ours = "" if certificates.problem(config.certificate, config.key) else certificates.fingerprint(config.certificate)
    if ours and _certificate_on_port(config) == ours:
        return "running"
    return "other" if is_locked(config.lock) else ""


def _certificate_on_port(config: Config) -> str:
    context = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    context.check_hostname, context.verify_mode = False, ssl.CERT_NONE  # the hash is compared below
    address = "127.0.0.1" if config.bind in ("0.0.0.0", "::", "") else config.bind  # noqa: S104
    with contextlib.suppress(OSError), socket.create_connection((address, config.port), 3) as s, context.wrap_socket(s) as tls:
        return hashlib.sha256(tls.getpeercert(binary_form=True) or b"").hexdigest().upper()
    return ""


def spoken_sentence() -> Samples:
    with wave.open(str(Path(__file__).parent / "assets" / "check_speech.wav")) as w:
        return from_pcm(w.readframes(w.getnframes()))


def check_speech(engine: Engine) -> str:
    """Loads the model and recognizes the sentence. Returns a line for the administrator."""
    audio = spoken_sentence()
    engine.load()
    begun = time.monotonic()
    text = engine.transcribe(audio, None, True).text
    took = time.monotonic() - begun
    if difflib.SequenceMatcher(None, _letters(SPOKEN), _letters(text), autojunk=False).ratio() < 0.8:
        raise SelfTestError(tr('the speech model heard "{}" instead of "{}"', text, SPOKEN))
    return tr("{:.0f} s of speech recognized in {:.1f} s", len(audio) / RATE, took)


async def check_translation(config: Config, server: LlamaServer) -> str:
    target = config.language
    source = SPOKEN if target.code != "en" else "안녕하세요. 오늘 회의를 시작하겠습니다."
    translator = Translator(server)
    try:
        await server.ready(once=True)
        begun = time.monotonic()
        text = await translator.translate(source, "", target)
        took = time.monotonic() - begun
    except Exception as e:
        raise SelfTestError(tr("the translation model does not work ({}); see {}", e or type(e).__name__, server.log_file)) from e
    finally:
        await translator.stop()
    if not _is_in(text, target, source):
        raise SelfTestError(tr('the translation model answered "{}", which is not {}', text, tr(target.name)))
    return tr('"{}" became "{}" in {:.1f} s', source, text, took)


def advice(config: Config, model: str) -> str:
    """What to try when this model, whisper_model or llm_model in the settings, does not work."""
    speech = model == "whisper_model"
    if short := cut_short(config.whisper_model if speech else config.llm_model, config.root):
        return short
    look = "" if speech else tr("read {}; ", config.logs / "llm.log")
    if (config.speech_device == "cpu") if speech else (config.llm_device == "none"):
        return look + tr("run deskcaption-server setup, which checks the files; the graphics card is not used")
    return look + tr("update the graphics driver, or: deskcaption-server setup --processor")


def _is_in(text: str, target: Language, source: str) -> bool:
    if script := _SCRIPTS.get(target.code):
        return bool(re.search(f"[{script}]", text))
    return bool(text) and _letters(text) != _letters(source) and not re.search("[가-힣]", text)


def _letters(text: str) -> str:
    return re.sub(r"\W", "", text).lower()
