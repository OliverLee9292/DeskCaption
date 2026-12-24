"""How good a text is: error rates for speech recognition and chrF for translation, each with its 95 % interval."""

import random
import re
import unicodedata
from collections.abc import Callable, Sequence
from typing import TypeVar

import jiwer
from sacrebleu.metrics import CHRF

T = TypeVar("T")
NO_SPACES = {"ja", "zh"}  # written without spaces, so words cannot be counted
BY_CHARACTER = {"ko", *NO_SPACES}  # Korean spacing varies between writers, so characters say more than words


def plain(text: str, language: str) -> str:
    """What was said, without how it is written: no punctuation, no capitals; for error rates by character no spaces either. Numbers
    stay as they are, so "19" against "nineteen" counts as an error."""
    text = unicodedata.normalize("NFKC", text).lower()
    text = "".join(" " if unicodedata.category(c)[0] in "PSC" and c != "'" else c for c in text)
    return re.sub(r"\s+", "" if language in BY_CHARACTER else " ", text).strip()


def errors(reference: str, text: str, language: str) -> tuple[int, int]:
    """Wrong, missing and added units, and the number of units in the reference. Units are characters or words."""
    reference, text = plain(reference, language), plain(text, language)
    o = jiwer.process_characters(reference, text) if language in BY_CHARACTER else jiwer.process_words(reference, text)
    return o.substitutions + o.deletions + o.insertions, o.substitutions + o.deletions + o.hits


def error_rate(pairs: Sequence[tuple[str, str]], language: str) -> dict[str, float]:
    counts = [errors(reference, text, language) for reference, text in pairs]
    return _with_interval(counts, lambda some: 100 * sum(e for e, _ in some) / sum(n for _, n in some))


def chrf(pairs: Sequence[tuple[str, str]]) -> dict[str, float]:
    """0 to 100, higher is better. Compares pieces of up to 6 characters, so it suits languages with endings like Korean."""
    metric = CHRF()
    return _with_interval(list(pairs), lambda some: metric.corpus_score([t for _, t in some], [[r for r, _ in some]]).score, rounds=300)


def percentile(values: Sequence[float], p: float) -> float:
    values = sorted(values)
    at = (len(values) - 1) * p / 100
    low = int(at)
    return values[low] + (values[min(low + 1, len(values) - 1)] - values[low]) * (at - low)


def _with_interval(items: list[T], score: Callable[[list[T]], float], rounds: int = 2000) -> dict[str, float]:
    """The interval comes from drawing the same number of clips again and again (bootstrap)."""
    rng = random.Random(0)  # noqa: S311
    drawn = [score(rng.choices(items, k=len(items))) for _ in range(rounds)]
    return {
        "value": round(score(items), 2),
        "low": round(percentile(drawn, 2.5), 2),
        "high": round(percentile(drawn, 97.5), 2),
        "count": len(items),
    }
