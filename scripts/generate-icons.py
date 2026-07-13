"""Generate Windows icon assets from the rendered SVG companion image.

Render icon.svg to icon-256.png before running this script. BMP-backed ICO
frames are intentional: Windows and System.Drawing must decode every small
frame consistently; PNG-backed small frames are not accepted by release QA.
"""

from pathlib import Path

from PIL import Image


ROOT = Path(__file__).resolve().parent.parent
PNG_PATH = ROOT / "icon-256.png"
ICO_PATH = ROOT / "icon.ico"
SIZES = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]


with Image.open(PNG_PATH) as source:
    image = source.convert("RGBA")
    if image.size != (256, 256):
        raise ValueError(f"Expected a 256x256 source image, got {image.size}")
    image.save(ICO_PATH, format="ICO", sizes=SIZES, bitmap_format="bmp")
