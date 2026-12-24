"""Translation prompts, and waiting for a model that sleeps."""

import asyncio
import logging
import re
import time
from collections.abc import Callable
from pathlib import Path
from typing import Any

from .languages import Language
from .llama import LOAD_LIMIT, WAKE_LIMIT, LlamaServer

log = logging.getLogger("deskcaption")

READY_LIMIT = 60.0  # seconds a sentence waits for a model that is starting; then the app is told
_THINKING = re.compile(r"<think>.*?(</think>|$)", re.DOTALL | re.IGNORECASE)


def request_body(model: str, text: str, context: str, target: Language) -> dict[str, Any]:
    """The request for one sentence. The app uses the same wording (TranslationPrompt.cs)."""
    if model.lower().startswith("hy-mt"):  # trained on this wording; takes no system message and no context
        if target.code == "ko":  # without a style its Korean changes between polite and casual endings from sentence to sentence
            prompt = (
                "Please translate the following text into Korean. Note that the translation style must strictly conform to "
                f"[polite spoken Korean, sentences end in -습니다 or -요]:\n\n{text}"
            )
        else:
            prompt = (
                f"Translate the following text into {target.name}. Note that you should only output the translated result "
                f"without any additional explanation:\n\n{text}"
            )
        return {"messages": [{"role": "user", "content": prompt}], "temperature": 0, "repeat_penalty": 1.05, "max_tokens": 400}
    system = (
        f"Translate the user's text, a live speech transcript, into natural {target.name}. {target.style} ".replace("  ", " ")
        + "Translate faithfully without adding or omitting content. Keep numbers, units, codes and product names as they are. "
        f"Output only the {target.name} translation."
    )
    user = f"Context, earlier sentences (do not translate):\n{context}\n\nTranslate into {target.name}:\n{text}" if context else text
    return {
        "messages": [{"role": "system", "content": system}, {"role": "user", "content": user}],
        "temperature": 0.2,
        "max_tokens": 400,
        "chat_template_kwargs": {"enable_thinking": False},
    }


def clean(answer: str, original: str) -> str:
    """Takes away what models add around the translation although asked not to."""
    text = " ".join(_THINKING.sub("", answer).split())
    if _quoted(text) and not _quoted(original.strip()):
        text = text[1:-1].strip()
    return text


def _quoted(text: str) -> bool:
    return len(text) > 2 and text[0] + text[-1] in ('""', "“”")


class Translator:
    def __init__(self, server: LlamaServer, notice: Callable[[str], None] = lambda code: None) -> None:
        self.server = server
        self.notice = notice  # "loading" and "ready", for the PCs with translation on
        self.model = Path(server.model).name
        self._slots = asyncio.Semaphore(server.parallel)
        self._waking: asyncio.Task[None] | None = None

    @property
    def awake(self) -> bool:
        return self.server.awake

    async def wake(self) -> None:
        """Brings the model back if it sleeps or its program has to be started; several callers share one attempt."""
        if self.awake:
            return
        if self._waking is None or self._waking.done():
            self._waking = asyncio.create_task(self._wake())
            self._waking.add_done_callback(lambda t: t.cancelled() or t.exception())  # perhaps nobody waits for it any more
        await asyncio.shield(self._waking)

    async def _wake(self) -> None:
        self.notice("loading")
        begun = time.monotonic()
        try:
            async with asyncio.timeout(LOAD_LIMIT):  # longer than WAKE_LIMIT, so a program that hangs is noticed and replaced
                await self.server.ready()
                if not self.server.awake:
                    await self.server.post({"messages": [{"role": "user", "content": "ok"}], "max_tokens": 1}, WAKE_LIMIT)
            log.info("translation model awake in %.1f s", time.monotonic() - begun)
        finally:
            self.notice("ready")

    async def translate(self, text: str, context: str, target: Language) -> str:
        async with asyncio.timeout(READY_LIMIT):  # the sentence is given up then; the model goes on loading for the next one
            await self.wake()
        async with self._slots, asyncio.timeout(READY_LIMIT + 2 * self.server.answer_limit):
            answer = await self.server.post(request_body(self.model, text, context, target))
        return clean(answer["choices"][0]["message"].get("content") or "", text)

    async def stop(self) -> None:
        if self._waking:
            self._waking.cancel()
            await asyncio.wait([self._waking])
        await self.server.stop()
