"""Numbers for monitoring over time, in the text format that Prometheus and most other tools read."""

from collections import Counter
from collections.abc import Iterable

Value = tuple[str, str, float]  # what follows the name, labels such as 'result="text"', the number
DELAYS = (0.25, 0.5, 1, 1.5, 2, 3, 5, 8, 15, 30)  # seconds; a caption later than 3 s is hard to follow


class Delay:
    """How long something took: a Prometheus histogram."""

    def __init__(self) -> None:
        self.within = [0] * len(DELAYS)
        self.count, self.sum = 0, 0.0

    def add(self, seconds: float) -> None:
        self.count += 1
        self.sum += seconds
        for i, limit in enumerate(DELAYS):
            self.within[i] += seconds <= limit

    def values(self) -> Iterable[Value]:
        for limit, n in zip(DELAYS, self.within, strict=True):
            yield "_bucket", f'le="{limit}"', n
        yield "_bucket", 'le="+Inf"', self.count
        yield "_sum", "", self.sum
        yield "_count", "", self.count


class Metrics:
    """What happened since the server started."""

    def __init__(self) -> None:
        self.sentences: Counter[str] = Counter({"text": 0, "nothing": 0, "skipped": 0})
        self.translations: Counter[str] = Counter({"done": 0, "failed": 0, "skipped": 0})
        self.refused: Counter[str] = Counter({"token": 0, "full": 0})
        self.speech_seconds = 0.0
        self.to_text, self.to_translation = Delay(), Delay()

    def sentence(self, result: str, seconds: float, delay: float) -> None:
        self.sentences[result] += 1
        self.speech_seconds += seconds
        self.to_text.add(delay)

    def translation(self, delay: float) -> None:
        self.translations["done"] += 1
        self.to_translation.add(delay)

    def text(self, now: Iterable[tuple[str, str, str, float]]) -> str:
        """`now` is what the server itself knows: name, kind, explanation, number."""
        lines = []
        for name, kind, explanation, number in now:
            lines += _block(name, kind, explanation, [("", "", number)])
        lines += _block(
            "sentences_total",
            "counter",
            "Finished sentences by result: text, nothing (no words in it), skipped (too late).",
            _labelled("result", self.sentences),
        )
        lines += _block("speech_seconds_total", "counter", "Length of these sentences.", [("", "", self.speech_seconds)])
        lines += _block("text_delay_seconds", "histogram", "From the end of a sentence to its text.", self.to_text.values())
        lines += _block(
            "translations_total",
            "counter",
            "Translations by result: done, failed, skipped (too many waiting).",
            _labelled("result", self.translations),
        )
        lines += _block(
            "translation_delay_seconds", "histogram", "From the end of a sentence to its translation.", self.to_translation.values()
        )
        lines += _block(
            "refused_total", "counter", "Connections refused: wrong token, or the server was full.", _labelled("reason", self.refused)
        )
        return "\n".join(lines) + "\n"


def _labelled(label: str, counter: Counter[str]) -> list[Value]:
    return [("", f'{label}="{name}"', n) for name, n in counter.items()]


def _block(name: str, kind: str, explanation: str, values: Iterable[Value]) -> list[str]:
    name = "deskcaption_" + name
    return [
        f"# HELP {name} {explanation}",
        f"# TYPE {name} {kind}",
        *(f"{name}{end}{f'{{{labels}}}' if labels else ''} {number:.10g}" for end, labels, number in values),
    ]
