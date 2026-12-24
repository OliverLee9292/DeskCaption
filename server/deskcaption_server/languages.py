"""Languages the translation can be written in. The same list, names and style sentences as in the app (Settings.cs)."""

from dataclasses import dataclass


@dataclass(frozen=True)
class Language:
    code: str  # also Whisper's code, so speech that is already in this language is recognized as such
    name: str  # as the translation model knows it
    style: str = ""  # extra instruction where the language has a register to choose


LANGUAGES = {
    language.code: language
    for language in (
        Language("ko", "Korean", "Use polite formal style (합니다체)."),
        Language("en", "English"),
        Language("ja", "Japanese", "Use polite style (です/ます)."),
        Language("zh", "Chinese (Simplified)"),
        Language("es", "Spanish"),
        Language("fr", "French"),
        Language("de", "German"),
        Language("it", "Italian"),
        Language("pt", "Portuguese"),
        Language("ru", "Russian"),
        Language("vi", "Vietnamese"),
        Language("th", "Thai"),
        Language("id", "Indonesian"),
        Language("hi", "Hindi"),
        Language("ar", "Arabic"),
        Language("tr", "Turkish"),
        Language("pl", "Polish"),
        Language("nl", "Dutch"),
        Language("uk", "Ukrainian"),
    )
}
