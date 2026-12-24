"""Checks what no compiler and no test sees: links, both languages, versions, file names, and that nothing private is in the repository.

python scripts/check_repo.py        # needs only Python and Git; ends with code 1 and a list if something is wrong
"""

import re
import subprocess
import sys
from collections.abc import Iterator
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TEXT = {".md", ".py", ".cs", ".ps1", ".cmd", ".yml", ".yaml", ".json", ".toml", ".xaml", ".props", ".csproj", ".txt", ".manifest"}
ADDRESSES = r"192\.168\.0\.\d+|10\.0\.0\.\d+|10\.0\.\d{5}(\.\d+)?"  # examples in documents and tests, versions of Windows
USERS = {"me", "name", "public", "runneradmin", "홍길동"}


def listed() -> list[Path]:
    command = ["git", "ls-files", "--cached", "--others", "--exclude-standard", "-z"]
    names = subprocess.run(command, cwd=ROOT, capture_output=True, check=True)
    return [p for name in names.stdout.decode().split("\0") if name and (p := ROOT / name).is_file()]


def text(path: Path) -> str:
    return path.read_text(encoding="utf-8-sig")


def anchors(markdown: str) -> set[str]:
    """The names that GitHub gives to headings."""
    found: dict[str, int] = {}
    for heading in re.findall(r"^#{1,6} (.+)$", without_code(markdown), re.M):
        heading = re.sub(r"\[([^\]]*)\]\([^)]*\)", r"\1", heading)
        name = re.sub(r"[^\w\- ]", "", heading.strip().lower()).replace(" ", "-")
        found[name] = found.get(name, -1) + 1
        if found[name]:
            found[f"{name}-{found[name]}"] = 0
    return set(found) | set(re.findall(r"<a (?:id|name)=\"([^\"]+)\"", markdown))


def without_code(markdown: str) -> str:
    return re.sub(r"^( *)```.*?^\1```", "", markdown, flags=re.M | re.S)


def links(files: list[Path]) -> Iterator[str]:
    """Links to files of this repository, their headings, and pictures."""
    for page in (f for f in files if f.suffix == ".md"):
        plain = re.sub(r"`[^`\n]*`", "", without_code(text(page)))
        for link in re.findall(r"\]\(([^)\s]+)\)", plain) + re.findall(r"(?:href|src)=\"([^\"]+)\"", plain):
            if re.match(r"[a-z]+:", link):
                continue
            path, _, anchor = link.partition("#")
            if re.fullmatch(r"(\.\./)+(releases(/latest(/download/[^/]+)?)?|issues(\?.*)?|security/.*|discussions|actions/.*)", path):
                continue  # pages of GitHub itself
            target = (page.parent / path).resolve() if path else page
            # server README: seen from the place it has in the download
            if page.parent.name == "server" and page.parent.parent.name == "packaging" and path:
                target = ROOT / path
            if not target.exists():
                yield f"{page.relative_to(ROOT)}: {link} does not exist"
            elif anchor and target.suffix == ".md" and anchor not in anchors(text(target)):
                yield f"{page.relative_to(ROOT)}: {link} has no such heading"


def both_languages(_: list[Path]) -> Iterator[str]:
    """Every page for users exists in English and in Korean, with the same chapters, tables and commands."""
    pairs = [(p, ROOT / "docs" / "ko" / p.name) for p in (ROOT / "docs" / "en").glob("*.md")]
    pairs += [(ROOT / "docs" / "en" / p.name, p) for p in (ROOT / "docs" / "ko").glob("*.md")]
    pairs += [(ROOT / f"{name}.md", ROOT / f"{name}.ko.md") for name in ("README", "PRIVACY", "COMMERCIAL")]
    packaged = ROOT / "packaging" / "server"
    pairs += [(packaged / "README.en.md", packaged / "README.ko.md")]
    for english, korean in dict.fromkeys(pairs):
        missing = [p for p in (english, korean) if not p.exists()]
        if missing:
            yield f"{missing[0].relative_to(ROOT)} is missing"
            continue
        a, b = text(english), text(korean)
        for what, pattern in (("headings", r"^#{1,4} "), ("rows of tables", r"^\|"), ("code blocks", r"^ *```")):
            counts = [len(re.findall(pattern, t if what == "code blocks" else without_code(t), re.M)) for t in (a, b)]
            if counts[0] != counts[1]:
                yield f"{korean.relative_to(ROOT)}: {counts[1]} {what}, but {counts[0]} in {english.name}"


def versions(_: list[Path]) -> Iterator[str]:
    server = "server/deskcaption_server/__init__.py"
    found = {
        "app/Directory.Build.props": re.search(r"<Version[^>]*>([\d.]+)<", text(ROOT / "app/Directory.Build.props")),
        server: re.search(r"__version__ = \"([\d.]+)\"", text(ROOT / server)),
        "CHANGELOG.md": re.search(r"^## \[([\d.]+)\]", text(ROOT / "CHANGELOG.md"), re.M),
    }
    if len({m[1] if m else "?" for m in found.values()}) != 1:
        yield "different versions: " + ", ".join(f"{name} {m[1] if m else '?'}" for name, m in found.items())


def workflows(files: list[Path]) -> Iterator[str]:
    """Actions are named by commit: a tag can be moved to other code."""
    for f in (f for f in files if f.parent.name == "workflows"):
        for use in re.findall(r"uses: *(\S+)", text(f)):
            if not re.search(r"@[0-9a-f]{40}$", use) and not use.startswith("./"):
                yield f"{f.relative_to(ROOT)}: {use} is not fixed to a commit"


def requirements(files: list[Path]) -> Iterator[str]:
    """Python packages are fixed by hash, and nothing installs others: not the documents, not the scripts, not the workflows."""
    for f in (f for f in files if f.suffix in {".md", ".ps1", ".cmd", ".yml"}):
        for line in text(f).splitlines():
            asks = re.search(r"\bpip\W.*\b(install|download)[' ]", line)
            if asks and not re.search(r"--require-hashes|--no-deps\W.*--no-build-isolation", line):
                yield f"{f.relative_to(ROOT)}: without hashes: {line.strip()}"
    for f in (f for f in files if f.name.startswith("requirements") and f.suffix == ".txt"):
        for block in re.split(r"\n(?=\S)", re.sub(r"^\s*#.*\n", "", text(f), flags=re.M)):
            if "==" in block and "--hash=sha256:" not in block:
                yield f"{f.relative_to(ROOT)}: {block.split()[0]} has no hash"


def downloads(_: list[Path]) -> Iterator[str]:
    """The names that the app asks for, that the release makes and that the documents tell."""
    names = [f"DeskCaption-{kind}-{language}" for kind in ("Personal", "Server") for language in ("en", "ko")]
    for name in names:
        full = name + (".exe" if "Personal" in name else ".zip")
        for page in ("README.md", "README.ko.md", ".github/workflows/release.yml"):
            if full not in text(ROOT / page):
                yield f"{page} does not name {full}"
    for page in ("README.md", "README.ko.md"):
        for shown, linked in re.findall(r"\[`([^`\]]+)`\]\((?:\.\./)+releases/latest/download/([^)]+)\)", text(ROOT / page)):
            if shown != linked:
                yield f"{page}: the link {shown} leads to {linked}"
    if "DeskCaption-Personal-" not in text(ROOT / "app/src/DeskCaption/App.cs"):
        yield "App.cs asks for another file name than the release has"


def private(files: list[Path]) -> Iterator[str]:
    """Traces of the PC or the network where somebody worked."""
    for f in (f for f in files if f.suffix in TEXT and f != Path(__file__).resolve()):
        content = text(f)
        places = re.findall(r"\b(?:10|192\.168|172\.(?:1[6-9]|2\d|3[01]))\.\d+\.\d+(?:\.\d+)?\b", content)
        found = [a for a in places if not re.fullmatch(ADDRESSES, a) and a.count(".") == 3]
        found += [m for m in re.findall(r"[A-Za-z]:\\Users\\([^\\\"'\s<>]+)", content) if m.lower() not in USERS]
        found += [
            m
            for m in re.findall(r"[\w.+-]+@[\w-]+\.[\w.]+", content)
            if not re.search(r"@(example\.|users\.noreply\.github\.com|v?\d)|noreply@", m) and f.suffix == ".md"
        ]
        for what in dict.fromkeys(found):
            yield f"{f.relative_to(ROOT)}: {what}"


def main() -> int:
    sys.stdout.reconfigure(encoding="utf-8")  # type: ignore[union-attr]
    files = listed()
    problems = 0
    for check in (links, both_languages, versions, workflows, requirements, downloads, private):
        found = list(check(files))
        problems += len(found)
        print(f"{'ok  ' if not found else 'FAIL'}  {check.__name__.replace('_', ' ')}")
        for line in found:
            print("      " + line)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
