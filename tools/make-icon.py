"""Draws ShellDeck's icon (a terminal prompt on a dark tile) and writes src/ShellDeck.App/Assets/ShellDeck.ico,
plus the Microsoft Store package logos in packaging/Images (each at the sizes Windows asks for).

No libraries needed: shapes are rasterised with 4x4 supersampling and stored as PNG images inside the .ico.
Run: python tools/make-icon.py
"""
import math
import os
import struct
import zlib

SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
SS = 4  # samples per pixel along each axis

# Shapes in a 256 x 256 design space.
TILE = (16, 16, 240, 240, 52)          # x0, y0, x1, y1, corner radius
TOP, BOTTOM = (0x24, 0x31, 0x3C), (0x12, 0x19, 0x20)
CHEVRON = [(70, 82), (126, 128), (70, 174)]
CHEVRON_W = 28
GREEN = (0x3C, 0xC8, 0x96)
CURSOR = (140, 156, 196, 182, 6)       # underscore cursor
LIGHT = (0xEC, 0xEF, 0xF1)


def in_round_rect(x, y, r):
    x0, y0, x1, y1, rad = r
    if x < x0 or x > x1 or y < y0 or y > y1:
        return False
    cx = min(max(x, x0 + rad), x1 - rad)
    cy = min(max(y, y0 + rad), y1 - rad)
    return (x - cx) ** 2 + (y - cy) ** 2 <= rad * rad


def near_polyline(x, y, pts, width):
    half = width / 2
    for (ax, ay), (bx, by) in zip(pts, pts[1:]):
        dx, dy = bx - ax, by - ay
        t = max(0.0, min(1.0, ((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy)))
        px, py = ax + t * dx, ay + t * dy
        if (x - px) ** 2 + (y - py) ** 2 <= half * half:
            return True
    return False


def sample(x, y):
    """Colour (r, g, b, a) at a point of the 256 design space."""
    if not in_round_rect(x, y, TILE):
        return (0, 0, 0, 0)
    if near_polyline(x, y, CHEVRON, CHEVRON_W):
        return (*GREEN, 255)
    if in_round_rect(x, y, CURSOR):
        return (*LIGHT, 255)
    t = (y - TILE[1]) / (TILE[3] - TILE[1])
    return (*(round(a + (b - a) * t) for a, b in zip(TOP, BOTTOM)), 255)


def render(size, canvas=None):
    """PNG of the icon drawn size x size pixels, centred on a transparent canvas x canvas square."""
    canvas = canvas or size
    off = (canvas - size) // 2
    scale = 256 / size
    rows = []
    for py in range(canvas):
        row = bytearray([0])  # PNG filter: none
        if not off <= py < off + size:
            rows.append(bytes(row + bytes(4 * canvas)))
            continue
        row += bytes(4 * off)
        py -= off
        for px in range(size):
            r = g = b = a = 0
            for sy in range(SS):
                for sx in range(SS):
                    cr, cg, cb, ca = sample((px + (sx + 0.5) / SS) * scale, (py + (sy + 0.5) / SS) * scale)
                    r += cr * ca; g += cg * ca; b += cb * ca; a += ca
            n = SS * SS
            if a:
                row += bytes((round(r / a), round(g / a), round(b / a), round(a / n)))
            else:
                row += bytes(4)
        row += bytes(4 * (canvas - size - off))
        rows.append(bytes(row))
    return png(canvas, b"".join(rows))


def png(size, raw):
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    header = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)  # 8-bit RGBA
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def main():
    images = [(s, render(s)) for s in SIZES]
    out = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    for s, data in images:
        out += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    out += b"".join(d for _, d in images)
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    path = os.path.join(root, "src", "ShellDeck.App", "Assets", "ShellDeck.ico")
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        f.write(out)
    # A large PNG too, for the README.
    with open(os.path.join(os.path.dirname(path), "ShellDeck-256.png"), "wb") as f:
        f.write(dict(images)[256])
    print(f"wrote {path} ({len(out)} bytes, sizes {SIZES})")


def store_logos():
    """Logos for the MSIX package manifest, named the way Windows' resource indexer (makepri) expects."""
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out = os.path.join(root, "packaging", "Images")
    os.makedirs(out, exist_ok=True)
    files = {}
    # App list, taskbar, Start: 44 x 44 at each display scale, plus exact pixel sizes. The icon nearly fills it.
    for scale in (100, 125, 150, 200, 400):
        n = 44 * scale // 100
        files[f"Square44x44Logo.scale-{scale}.png"] = (round(n * 0.92), n)
    for t in (16, 24, 32, 48, 256):
        files[f"Square44x44Logo.targetsize-{t}.png"] = (t, t)
        files[f"Square44x44Logo.targetsize-{t}_altform-unplated.png"] = (t, t)
        files[f"Square44x44Logo.targetsize-{t}_altform-lightunplated.png"] = (t, t)
    # Start tile: the icon in the middle with room around it.
    for scale in (100, 200):
        n = 150 * scale // 100
        files[f"Square150x150Logo.scale-{scale}.png"] = (round(n * 0.6), n)
    # Store and installer.
    for scale in (100, 200, 400):
        n = 50 * scale // 100
        files[f"StoreLogo.scale-{scale}.png"] = (n, n)
    for name, (size, canvas) in files.items():
        with open(os.path.join(out, name), "wb") as f:
            f.write(render(size, canvas))
    print(f"wrote {len(files)} Store logos to {out}")
    # The 1:1 logo for the Store listing page.
    listing = os.path.join(root, "docs", "store", "logo-300.png")
    os.makedirs(os.path.dirname(listing), exist_ok=True)
    with open(listing, "wb") as f:
        f.write(render(270, 300))


if __name__ == "__main__":
    main()
    store_logos()
