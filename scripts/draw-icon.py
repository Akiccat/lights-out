"""Render the Lights Out eclipse mark. Only the Python standard library is needed."""
from pathlib import Path
from struct import pack
from math import cos, sin, radians, hypot
from zlib import crc32, compress

ROOT = Path(__file__).resolve().parents[1]
INK = (21, 36, 35)
RIM = (107, 128, 111)
SUN = (255, 146, 81)
IVORY = (255, 238, 194)
TILT = radians(-29)
COS, SIN = cos(TILT), sin(TILT)


def color(x, y):
    # Normalized coordinates. The square follows a continuous-curvature superellipse.
    edge = (abs((x - 50) / 48) ** 4 + abs((y - 50) / 48) ** 4)
    if edge > 1:
        return None
    dx, dy = x - 49, y - 50
    u, v = dx * COS + dy * SIN, -dx * SIN + dy * COS
    orbit = .78 < hypot(u / 45, v / 13) < 1.06
    tone = RIM if edge > .88 else INK
    if orbit:
        tone = IVORY
    if dx * dx + dy * dy < 29 * 29:
        tone = SUN
        if (62 < y < 66) or (70 < y < 74):
            tone = INK
    if orbit and v > 0:
        tone = IVORY
    if abs(x - 77) / 6 + abs(y - 20) / 8 < 1:
        tone = IVORY
    return tone


def png(size):
    rows = bytearray()
    samples = 4
    for y in range(size):
        rows.append(0)
        for x in range(size):
            tones = [t for j in range(samples) for i in range(samples)
                     if (t := color((x + (i + .5) / samples) * 100 / size,
                                    (y + (j + .5) / samples) * 100 / size)) is not None]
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
    (ROOT / "src/LightsOut.App/Assets/Eclipse.png").write_bytes(images[-1])
