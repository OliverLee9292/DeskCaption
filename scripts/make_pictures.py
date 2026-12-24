"""Draws the icon and the pictures of the README. Needs Pillow, and Segoe UI and Malgun Gothic, which come with Windows.

python scripts\\make_pictures.py icon                 # app\\src\\DeskCaption\\app.ico and docs\\images\\logo.png
$env:DESKCAPTION_PICTURES = "$pwd\\artifacts\\demo"
.\\app\\tests\\DeskCaption.UI.Tests\\bin\\Release\\net48\\DeskCaption.UI.Tests.exe --filter-class DeskCaption.Tests.Pictures
python scripts\\make_pictures.py demo artifacts\\demo  # docs\\images\\demo.<language>.gif and social.png, from the app's own drawing
.\\scripts\\app_selftest.ps1
python scripts\\make_pictures.py setup artifacts\\selftest  # docs\\images\\setup.<language>.png, the first page of the setup
"""

import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parent.parent
IMAGES = ROOT / "docs" / "images"
FONTS = Path(r"C:\Windows\Fonts")
BLUE, DEEP, LIGHT = (47, 111, 237), (23, 60, 150), (150, 190, 255)
WORDS = {
    "en": ("Live captions for everything your PC plays", "Weekly product review", "What changed", "Users per week"),
    "ko": ("PC에서 나는 모든 소리를 실시간 자막으로", "주간 제품 회의", "달라진 점", "주간 사용자"),
}


def gradient(size: tuple[int, int], top: tuple[int, int, int], bottom: tuple[int, int, int]) -> Image.Image:
    column = Image.new("RGB", (1, 256))
    for y in range(256):
        column.putpixel((0, y), tuple(round(a + (b - a) * y / 255) for a, b in zip(top, bottom, strict=True)))  # type: ignore[arg-type]
    return column.resize(size, Image.Resampling.BICUBIC)


def rounded(picture: Image.Image, radius: int) -> Image.Image:
    mask = Image.new("L", (picture.width * 2, picture.height * 2), 0)
    ImageDraw.Draw(mask).rounded_rectangle([0, 0, mask.width - 1, mask.height - 1], radius * 2, fill=255)
    picture = picture.convert("RGBA")
    picture.putalpha(mask.resize(picture.size, Image.Resampling.LANCZOS))
    return picture


def icon(size: int = 1024) -> Image.Image:
    """Sound waves above, the line of a caption and its translation below."""
    u = size / 32
    picture = gradient((size, size), BLUE, DEEP)
    d = ImageDraw.Draw(picture)
    for i, height in enumerate((4, 9, 13, 7, 3)):
        x = (6.5 + 4 * i) * u
        d.rounded_rectangle([x, (12 - height / 2) * u, x + 2.6 * u, (12 + height / 2) * u], 1.3 * u, fill=(255, 255, 255))
    d.rounded_rectangle([6.5 * u, 21 * u, 25.1 * u, 23.2 * u], 1.1 * u, fill=(255, 255, 255))
    d.rounded_rectangle([6.5 * u, 25 * u, 19 * u, 27.2 * u], 1.1 * u, fill=LIGHT)
    return rounded(picture, round(7 * u))


def font(size: int, bold: bool = False, korean: bool = False) -> ImageFont.FreeTypeFont:
    name = ("malgunbd.ttf" if bold else "malgun.ttf") if korean else ("seguisb.ttf" if bold else "segoeui.ttf")
    return ImageFont.truetype(str(FONTS / name), size)


def meeting(language: str, size: tuple[int, int]) -> Image.Image:
    """A made-up video call behind the caption window: a slide, and the person who shows it."""
    w, h = size
    korean = language == "ko"
    _, title, changed, users = WORDS[language]
    picture = gradient((w * 2, h * 2), (30, 36, 52), (17, 21, 32))
    d = ImageDraw.Draw(picture)

    def box(x: float, y: float, x2: float, y2: float, radius: float, fill: tuple[int, int, int]) -> None:
        d.rounded_rectangle([2 * x, 2 * y, 2 * x2, 2 * y2], 2 * radius, fill=fill)

    box(36, 30, w - 330, h - 30, 14, (247, 249, 253))
    d.text((2 * 76, 2 * 58), title, font=font(60, True, korean), fill=(28, 40, 66))
    d.text((2 * 76, 2 * 122), changed, font=font(36, False, korean), fill=(96, 110, 138))
    for i, width in enumerate((250, 210, 232)):
        d.ellipse([2 * 78, 2 * (166 + 34 * i), 2 * 88, 2 * (176 + 34 * i)], fill=BLUE)
        box(102, 166 + 34 * i, 102 + width, 176 + 34 * i, 5, (205, 214, 230))
    d.text((2 * 470, 2 * 122), users, font=font(36, False, korean), fill=(96, 110, 138))
    for i, height in enumerate((34, 52, 47, 74, 92, 118)):
        box(472 + 50 * i, 286 - height, 504 + 50 * i, 286, 4, BLUE if i == 5 else (164, 193, 250))

    people = ((240, 201, 170), (70, 120, 200), (58, 44, 38)), ((226, 178, 142), (206, 118, 88), (30, 28, 32))
    for i, (skin, shirt, hair) in enumerate(people):
        x, y = w - 300, 30 + i * 206
        tile = gradient((264 * 2, 190 * 2), (92, 106, 138), (62, 73, 100))
        t = ImageDraw.Draw(tile)
        t.ellipse([2 * 52, 2 * 126, 2 * 212, 2 * 300], fill=shirt)
        t.rounded_rectangle([2 * 114, 2 * 96, 2 * 150, 2 * 146], 30, fill=tuple(round(c * 0.92) for c in skin))
        t.ellipse([2 * 88, 2 * 26, 2 * 176, 2 * 116], fill=hair)
        t.ellipse([2 * 96, 2 * 40, 2 * 168, 2 * 126], fill=skin)
        picture.paste(tile, (2 * x, 2 * y), rounded(tile, 28).getchannel("A"))
        if i == 0:
            d.rounded_rectangle([2 * x - 4, 2 * y - 4, 2 * (x + 264) + 4, 2 * (y + 190) + 4], 32, outline=(92, 156, 255), width=6)
    return picture.resize(size, Image.Resampling.LANCZOS)


def over(scene: Image.Image, window: Image.Image, at: tuple[int, int]) -> Image.Image:
    """The caption window with its shadow on top of the scene."""
    picture = scene.convert("RGBA")
    shadow = Image.new("RGBA", picture.size)
    ImageDraw.Draw(shadow).rounded_rectangle([at[0], at[1] + 10, at[0] + window.width, at[1] + window.height + 10], 14, fill=(0, 0, 0, 150))
    picture.alpha_composite(shadow.filter(ImageFilter.GaussianBlur(16)))
    picture.alpha_composite(window.convert("RGBA"), at)
    return picture.convert("RGB")


def demo(folder: Path) -> None:
    for language in WORDS:
        files = sorted((folder / language).glob("*.png"))
        scene = meeting(language, (1200, 720))
        frames, times = [], []
        for f in files:
            window = Image.open(f)
            picture = over(scene, window, ((1200 - window.width) // 2, 720 - window.height - 24))
            frames.append(picture.resize((960, 576), Image.Resampling.LANCZOS))
            times.append(int(f.stem.split("_")[1]))
        palette = Image.new("RGB", (960, 1252))
        palette.paste(frames[0], (0, 0))
        palette.paste(frames[-1], (0, 576))
        palette.paste((87, 201, 117), (0, 1152, 960, 1252))  # the green dot is too small to get a color of its own
        palette = palette.quantize(255, dither=Image.Dither.NONE)
        frames = [f.quantize(palette=palette, dither=Image.Dither.NONE) for f in frames]
        out = IMAGES / f"demo.{language}.gif"
        frames[0].save(out, save_all=True, append_images=frames[1:], duration=times, loop=0, optimize=True, disposal=1)
        print(out, f"{out.stat().st_size / 1e6:.2f} MB, {len(frames)} pictures, {sum(times) / 1000:.0f} s")

    window = Image.open(sorted((folder / "en").glob("*.png"))[-1])
    social = gradient((1280, 640), (24, 32, 56), (12, 16, 28)).convert("RGBA")
    social.alpha_composite(icon().resize((116, 116), Image.Resampling.LANCZOS), (84, 66))
    d = ImageDraw.Draw(social)
    d.text((228, 60), "DeskCaption", font=font(76, True), fill=(255, 255, 255))
    d.text((84, 208), WORDS["en"][0] + ", with translation.", font=font(38), fill=(196, 208, 232))
    window = window.resize((round(window.width * 1.07), round(window.height * 1.07)), Image.Resampling.LANCZOS)
    over(social, window, ((1280 - window.width) // 2, 286)).save(IMAGES / "social.png", optimize=True)


def setup(folder: Path) -> None:
    for language in WORDS:
        page = Image.open(folder / f"{language}_setup_where_light.png").convert("RGB")
        framed = Image.new("RGB", (page.width + 2, page.height + 2), (208, 214, 222))
        framed.paste(page, (1, 1))
        out = IMAGES / f"setup.{language}.png"
        framed.quantize(128, dither=Image.Dither.NONE).save(out, optimize=True)
        print(out, f"{out.stat().st_size / 1e3:.0f} KB")


def main() -> None:
    IMAGES.mkdir(exist_ok=True)
    if sys.argv[1:2] == ["icon"]:
        out = ROOT / "app" / "src" / "DeskCaption" / "app.ico"
        picture = icon()
        sizes = [(s, s) for s in (16, 20, 24, 32, 40, 48, 64, 128, 256)]
        picture.resize((256, 256), Image.Resampling.LANCZOS).save(
            out, sizes=sizes, append_images=[picture.resize(s, Image.Resampling.LANCZOS) for s in sizes]
        )
        picture.resize((256, 256), Image.Resampling.LANCZOS).save(IMAGES / "logo.png", optimize=True)
        print(out)
    elif sys.argv[1:2] == ["demo"] and len(sys.argv) == 3:
        demo(Path(sys.argv[2]))
    elif sys.argv[1:2] == ["setup"] and len(sys.argv) == 3:
        setup(Path(sys.argv[2]))
    else:
        raise SystemExit(__doc__)


if __name__ == "__main__":
    main()
