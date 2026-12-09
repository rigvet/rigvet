#!/usr/bin/env python3
"""Render the Rigvet icon (same design as site/favicon.svg in rigvet/rigvet.github.io) to a multi-size Windows .ico.

    python packaging/icon/make_icon.py            # -> src/Rigvet.App/Assets/rigvet.ico (+ rigvet-256.png preview)

Needs Pillow. The geometry mirrors favicon.svg (32x32 units); keep the two in sync.
"""

from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[2]
OUT_ICO = ROOT / "src" / "Rigvet.App" / "Assets" / "rigvet.ico"
OUT_PNG = Path(__file__).resolve().parent / "rigvet-256.png"

BG = "#161616"
ACCENT = "#E5383B"
LIGHT = "#F2F2F2"
SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]


def render(px: int) -> Image.Image:
    """Draw at 8x and downsample for smooth edges."""
    ss = px * 8
    u = ss / 32  # one SVG unit
    img = Image.new("RGBA", (ss, ss), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)

    def pt(x, y):
        return (x * u, y * u)

    def stroke(points, width, colour):
        """A polyline with round caps and joins, like stroke-linecap/linejoin="round" in the SVG."""
        w = width * u
        d.line([pt(*p) for p in points], fill=colour, width=round(w), joint="curve")
        for x, y in points:
            cx, cy = pt(x, y)
            d.ellipse([cx - w / 2, cy - w / 2, cx + w / 2, cy + w / 2], fill=colour)

    # <rect width="32" height="32" rx="6" fill=BG/>
    d.rounded_rectangle([0, 0, ss - 1, ss - 1], radius=6 * u, fill=BG)
    # the rig: <path d="M8 9H24" stroke-width="2.5"/>
    stroke([(8, 9), (24, 9)], 2.5, LIGHT)
    # the check: <path d="M8.5 17.5 14 23 24 13" stroke-width="3.5"/>
    stroke([(8.5, 17.5), (14, 23), (24, 13)], 3.5, ACCENT)
    return img.resize((px, px), Image.LANCZOS)


def main() -> None:
    images = [render(s) for s in SIZES]
    OUT_ICO.parent.mkdir(parents=True, exist_ok=True)
    images[-1].save(OUT_ICO, format="ICO", sizes=[(s, s) for s in SIZES], append_images=images[:-1])
    images[-1].save(OUT_PNG)
    print(f"wrote {OUT_ICO.relative_to(ROOT)} ({OUT_ICO.stat().st_size} bytes) and {OUT_PNG.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
