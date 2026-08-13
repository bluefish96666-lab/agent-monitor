"""Rasterize the selected (kimi) capsule+bars mark in grok cobalt.

Source geometry is design-kimi.md §1, recolored #00E5B0 → #3D7CFF, on a
#0B0C10 rounded square (rx ≈ 22%). Re-run anytime; outputs overwrite.
"""

from __future__ import annotations

import io
import struct
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parents[1]
ACCENT = (0x3D, 0x7C, 0xFF, 255)
BG = (0x0B, 0x0C, 0x10, 255)
VIEW = 512
CORNER = 0.22
ICO_SIZES = (16, 20, 24, 32, 48, 64, 128, 256)


def _draw_at(px: int) -> Image.Image:
    img = Image.new("RGBA", (px, px), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)
    s = px / VIEW
    radius = max(1, int(round(px * CORNER)))
    draw.rounded_rectangle((0, 0, px - 1, px - 1), radius=radius, fill=BG)

    def box(x: float, y: float, w: float, h: float) -> tuple[float, float, float, float]:
        return (x * s, y * s, (x + w) * s, (y + h) * s)

    stroke = max(1, int(round(36 * s)))
    # The SVG stroke is centered on the 56,96→456,416 path and flares 18px
    # each side, so the visible outer boundary is (38,78)→(474,434) with an
    # outer radius of 160+18=178. Drawing the outline inside that box (not
    # the path box) reproduces the centered-stroke semantics.
    draw.rounded_rectangle(box(38, 78, 436, 356), radius=max(1, int(round(178 * s))),
                           outline=ACCENT, width=stroke)
    bar_r = max(1, int(round(28 * s)))
    draw.rounded_rectangle(box(146, 236, 56, 116), radius=bar_r, fill=ACCENT)
    draw.rounded_rectangle(box(310, 236, 56, 116), radius=bar_r, fill=ACCENT)
    draw.rounded_rectangle(box(228, 196, 56, 156), radius=bar_r, fill=ACCENT)
    cx, cy, r = 256 * s, 164 * s, 30 * s
    draw.ellipse((cx - r, cy - r, cx + r, cy + r), fill=ACCENT)
    return img


def render(size: int) -> Image.Image:
    # Supersample every size (4x) then LANCZOS down so the capsule arc and
    # bar radii stay anti-aliased — direct 256/512 draws came out as raw
    # pixel edges (review finding).
    over = _draw_at(size * 4)
    return over.resize((size, size), Image.Resampling.LANCZOS)


def save_ico(path: Path, sizes: tuple[int, ...] = ICO_SIZES) -> None:
    # Pillow's ICO writer often keeps a single 16px frame. Write a PNG-in-ICO
    # container ourselves so every requested size is actually embedded.
    blobs: list[bytes] = []
    for size in sizes:
        buf = io.BytesIO()
        render(size).save(buf, format="PNG")
        blobs.append(buf.getvalue())
    offset = 6 + 16 * len(sizes)
    header = struct.pack("<HHH", 0, 1, len(sizes))
    directory = b""
    for size, blob in zip(sizes, blobs):
        dim = 0 if size >= 256 else size
        directory += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    path.write_bytes(header + directory + b"".join(blobs))


def main() -> None:
    readme = ROOT / "Assets" / "agent-monitor-logo.png"
    win_assets = ROOT / "windows" / "src" / "AgentIsland" / "Assets"
    ico = win_assets / "AgentIsland.ico"
    png256 = win_assets / "agent-monitor_logo.png"
    # Existing pack:// URIs still point at these two names.
    pack = win_assets / "agentisland_logo.png"
    pack_small = win_assets / "agentisland_logo_small.png"

    render(512).save(readme, format="PNG")
    render(256).save(png256, format="PNG")
    render(256).save(pack, format="PNG")
    render(64).save(pack_small, format="PNG")
    save_ico(ico)

    for path in (readme, png256, pack, pack_small, ico):
        print(f"{path.relative_to(ROOT)}  {path.stat().st_size} bytes")


if __name__ == "__main__":
    main()
