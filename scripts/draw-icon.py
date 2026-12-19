"""Draw the Lights Out CRT and its last point of light. Standard library only."""
from pathlib import Path
from struct import pack
from zlib import crc32, compress

ROOT = Path(__file__).resolve().parents[1]
INK = (51, 47, 48)
IVORY = (246, 234, 215)
BRICK = (147, 46, 34)
AMBER = (228, 157, 65)
SAGE = (147, 178, 154)
STAR_RADIUS = 29
STAR_POWER = .64


def star(dx, dy, power=STAR_POWER):
    if dx + dy < 7:
        return IVORY
    if (dx / STAR_RADIUS) ** power + (dy / STAR_RADIUS) ** power <= 1:
        return AMBER


def trail_star(x, y, small):
    # Centre the same mark on a transparent canvas with one unit of padding.
    scale = (STAR_RADIUS + 1) / 50
    return star(abs(x - 50) * scale, abs(y - 50) * scale)


def color(x, y, small):
    # All outlines share a 100-unit grid. The bezel bows slightly like a CRT.
    if abs((x - 50) / 48) ** 4.6 + abs((y - 50) / 48) ** 4.6 > 1:
        return None

    # Concave superellipse. The open corner leaves the flash free of the frame.
    dx, dy = abs(x - 64), abs(y - 40)
    power = .72 if small else STAR_POWER
    if (light := star(dx, dy, power)) is not None:
        return light

    # Short scan lines thin as the phosphor fades. Keep two broad ones at tray sizes.
    if 24 < x < 64 and dy < (3 if small else .6 + (x - 24) * .08):
        return BRICK if small else AMBER
    if small:
        if 27 < x < 47 and abs(y - 51) < 2.8:
            return AMBER
        if 35 < x < 54 and abs(y - 61) < 2.6:
            return SAGE
    else:
        if 28 < x < 47 and abs(y - 49) < 2:
            return BRICK
        if 34 < x < 53 and abs(y - 56.5) < 1.75:
            return AMBER
        if 40 < x < 57 and abs(y - 63.5) < 1.5:
            return SAGE

    # Clear the top-right corner and leave a four-unit gap beside the flash.
    if x > 64 and y < 40:
        return INK
    if y < 59 and (max(0, dx - 4) / STAR_RADIUS) ** power + (max(0, dy - 4) / STAR_RADIUS) ** power <= 1:
        return INK
    u, v = abs(x - 48), abs(y - 53.5)
    if (u / 37) ** 4 + (v / 30) ** 4 <= 1 and (u / 29) ** 3.6 + (v / 22) ** 3.6 > 1:
        return IVORY
    return INK


def png(size, paint=color):
    rows = bytearray()
    samples = 8 if size < 64 else 4
    for y in range(size):
        rows.append(0)
        for x in range(size):
            tones = [t for j in range(samples) for i in range(samples)
                     if (t := paint((x + (i + .5) / samples) * 100 / size,
                                    (y + (j + .5) / samples) * 100 / size, size <= 24)) is not None]
            if tones:
                rows.extend(round(sum(t[k] for t in tones) / len(tones)) for k in range(3))
                rows.append(round(255 * len(tones) / (samples * samples)))
            else:
                rows.extend(bytes(4))

    def chunk(tag, data):
        return pack(">I", len(data)) + tag + data + pack(">I", crc32(tag + data))

    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", compress(rows, 9)) + chunk(b"IEND", b""))


if __name__ == "__main__":
    sizes = (16, 20, 24, 32, 40, 48, 64, 128, 256)
    images = [png(s) for s in sizes]
    directory = bytearray(pack("<HHH", 0, 1, len(images)))
    offset = 6 + 16 * len(images)
    for size, data in zip(sizes, images):
        directory.extend(pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset))
        offset += len(data)
    (ROOT / "assets/LightsOut.ico").write_bytes(directory + b"".join(images))
    (ROOT / "assets/Eclipse.png").write_bytes(images[-1])
    (ROOT / "assets/LogoStar.png").write_bytes(png(240, trail_star))
