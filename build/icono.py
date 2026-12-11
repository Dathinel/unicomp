# SPDX-License-Identifier: GPL-3.0-only
# Copyright (C) 2026 Dathinel
#
# This file is part of Unicomp, licensed under the GNU General Public
# License version 3 only, with an additional permission under section 7
# for certain Microsoft components. See LICENSE and LICENSE-EXCEPTION.

# Dibuja src\Unicomp.App\unicomp.ico (16, 32, 48 y 256 px) con la misma marca que Shell\AppLogo.xaml: protoboard
# estilizada de 3x3 huecos con un cable en diagonal, colores de Theme\Palette.xaml. Solo biblioteca estandar.
# Uso: python build\icono.py
import math, struct, zlib
from pathlib import Path

PANEL, STROKE, HOLE, ACCENT = (0x1C, 0x1C, 0x1C), (0x39, 0x39, 0x39), (0xB3, 0xB3, 0xB3), (0x3D, 0xAA, 0x6B)
SIZES = (16, 32, 48, 256)


def coverage(inside, x, y, samples=4):
    """Fraccion del pixel (x, y) cubierta por la forma, con muestreo para suavizar bordes."""
    hits = 0
    for i in range(samples):
        for j in range(samples):
            hits += inside(x + (i + 0.5) / samples, y + (j + 0.5) / samples)
    return hits / (samples * samples)


def rounded(px, py, left, top, right, bottom, radius):
    cx = min(max(px, left + radius), right - radius)
    cy = min(max(py, top + radius), bottom - radius)
    return (px - cx) ** 2 + (py - cy) ** 2 <= radius * radius


def segment_distance(px, py, ax, ay, bx, by):
    dx, dy = bx - ax, by - ay
    t = max(0.0, min(1.0, ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy)))
    return math.hypot(px - (ax + t * dx), py - (ay + t * dy))


def render(size):
    """RGBA del icono a `size` px, dibujado en el lienzo de 256 de AppLogo.xaml."""
    k = 256 / size
    holes = [(68 + 60 * i, 68 + 60 * j) for j in range(3) for i in range(3)]
    layers = [
        (lambda x, y: rounded(x, y, 8, 8, 248, 248, 48), STROKE),
        (lambda x, y: rounded(x, y, 16, 16, 240, 240, 40), PANEL),
        (lambda x, y: any((x - hx) ** 2 + (y - hy) ** 2 <= 16 * 16 for hx, hy in holes), HOLE),
        (lambda x, y: segment_distance(x, y, 68, 68, 188, 188) <= 11, ACCENT),
    ]
    rows = []
    for py in range(size):
        row = bytearray()
        for px in range(size):
            r = g = b = a = 0.0
            for inside, color in layers:
                c = coverage(lambda x, y: inside(x * k, y * k), px, py)
                if c == 0:
                    continue
                r, g, b = (color[0] * c + r * (1 - c)), (color[1] * c + g * (1 - c)), (color[2] * c + b * (1 - c))
                a = c + a * (1 - c)
            row += bytes((round(r), round(g), round(b), round(a * 255)))
        rows.append(bytes(row))
    return rows


def png(size, rows):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)
    raw = b"".join(b"\x00" + row for row in rows)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b"")


def dib(size, rows):
    """BMP sin cabecera de archivo, de abajo arriba, BGRA + mascara AND vacia (lo que Windows espera en un .ico)."""
    header = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, size * size * 4, 0, 0, 0, 0)
    pixels = b"".join(bytes(b for px in range(size) for b in (row[px * 4 + 2], row[px * 4 + 1], row[px * 4], row[px * 4 + 3])) for row in reversed(rows))
    mask = b"\x00" * (((size + 31) // 32) * 4 * size)
    return header + pixels + mask


def main():
    out = Path(__file__).resolve().parent.parent / "src" / "Unicomp.App" / "unicomp.ico"
    images = []
    for size in SIZES:
        rows = render(size)
        images.append((size, png(size, rows) if size == 256 else dib(size, rows)))
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries, data = b"", b""
    for size, image in images:
        entries += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(image), offset + len(data))
        data += image
    out.write_bytes(header + entries + data)
    print(f"{out} ({out.stat().st_size} bytes, {', '.join(str(s) for s in SIZES)} px)")


if __name__ == "__main__":
    main()
