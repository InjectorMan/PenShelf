"""Renders the flags of the UI languages and catalogs into src/PenShelf.App/Assets/Flags/<code>.png.

The generated files are committed, so building the app needs none of this. Every flag is 48x32 px (3:2) and shown at
24x16, so it stays sharp up to 200 % zoom. Drawn from simple geometry, so the images are our own work.

    python tools/render-flags.py

Needs Pillow (pip install pillow). A new UI language or catalog gets a function here and an entry in FLAGS.
"""
import math
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "src" / "PenShelf.App" / "Assets" / "Flags"
WIDTH, HEIGHT = 48, 32
SCALE = 16  # drawn large, then scaled down for smooth edges


def czech(draw: ImageDraw.ImageDraw, w: int, h: int) -> None:
    draw.rectangle([0, 0, w, h / 2], fill="#FFFFFF")
    draw.rectangle([0, h / 2, w, h], fill="#D7141A")
    draw.polygon([(0, 0), (w / 2, h / 2), (0, h)], fill="#11457E")


def polish(draw: ImageDraw.ImageDraw, w: int, h: int) -> None:
    draw.rectangle([0, 0, w, h / 2], fill="#FFFFFF")
    draw.rectangle([0, h / 2, w, h], fill="#DC143C")


def union_flag(draw: ImageDraw.ImageDraw, w: int, h: int) -> None:
    """The Union Flag fitted to 3:2, in the units of the official 30-high construction."""
    u = h / 30
    blue, red, white = "#012169", "#C8102E", "#FFFFFF"
    draw.rectangle([0, 0, w, h], fill=blue)
    cx, cy = w / 2, h / 2
    for corner in [(0, 0), (w, 0), (w, h), (0, h)]:
        dx, dy = corner[0] - cx, corner[1] - cy
        length = math.hypot(dx, dy)
        dx, dy = dx / length, dy / length
        nx, ny = dy, -dx  # the side of the counterchanged red stripe in every arm

        def band(a: float, b: float, colour: str) -> None:
            far = length + 4 * u
            draw.polygon([
                (cx + nx * a, cy + ny * a), (cx + nx * b, cy + ny * b),
                (cx + dx * far + nx * b, cy + dy * far + ny * b), (cx + dx * far + nx * a, cy + dy * far + ny * a),
            ], fill=colour)

        band(-3 * u, 3 * u, white)
        band(0, 2 * u, red)
    draw.rectangle([cx - 5 * u, 0, cx + 5 * u, h], fill=white)
    draw.rectangle([0, cy - 5 * u, w, cy + 5 * u], fill=white)
    draw.rectangle([cx - 3 * u, 0, cx + 3 * u, h], fill=red)
    draw.rectangle([0, cy - 3 * u, w, cy + 3 * u], fill=red)


FLAGS = {"cz": czech, "gb": union_flag, "pl": polish}


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    for code, paint in FLAGS.items():
        w, h = WIDTH * SCALE, HEIGHT * SCALE
        image = Image.new("RGB", (w, h))
        paint(ImageDraw.Draw(image), w, h)
        image.resize((WIDTH, HEIGHT), Image.LANCZOS).save(OUT / f"{code}.png", optimize=True)
        print(f"Wrote {OUT / f'{code}.png'}")


if __name__ == "__main__":
    main()
