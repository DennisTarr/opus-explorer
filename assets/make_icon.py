"""Draws the program icon. Usage: python make_icon.py sheet <out.png> [other.ico ...]  |  python make_icon.py ico <A|B|C> <out.ico>"""
import math, sys
from PIL import Image, ImageDraw, ImageFont

S = 1024  # drawn large, then scaled down
SIZES = [256, 64, 48, 32, 24, 20, 16]


def gradient(top, bottom):
    line = Image.new('RGB', (1, S))
    for y in range(S):
        k = y / (S - 1)
        line.putpixel((0, y), tuple(round(a + (b - a) * k) for a, b in zip(top, bottom)))
    return line.resize((S, S))


def paint(image, mask_draw, top, bottom):
    mask = Image.new('L', (S, S), 0)
    mask_draw(ImageDraw.Draw(mask))
    image.paste(gradient(top, bottom), (0, 0), mask)


def idea_a(small):
    """Folder whose front is the two stacked panes."""
    im = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    paint(im, lambda m: (m.rounded_rectangle((50, 130, 480, 420), 70, 255), m.rounded_rectangle((50, 215, 974, 900), 80, 255)), (94, 53, 177), (69, 34, 140))
    paint(im, lambda m: m.rounded_rectangle((50, 290, 974, 924), 80, 255), (158, 118, 240), (118, 74, 214))
    if small:
        d.rounded_rectangle((160, 390, 864, 580), 30, (255, 255, 255))
        d.rounded_rectangle((160, 650, 864, 840), 30, (226, 214, 252))
    else:
        for y, bar, rows in ((375, (43, 108, 176), 2), (625, (150, 150, 158), 2)):
            d.rounded_rectangle((150, y, 874, y + 215), 28, (255, 255, 255))
            d.rounded_rectangle((150, y, 874, y + 62), 28, bar)
            d.rectangle((150, y + 34, 874, y + 62), bar)
            for r in range(rows):
                yy = y + 92 + r * 58
                d.rounded_rectangle((190, yy, 236, yy + 34), 8, (150, 108, 232))
                d.rounded_rectangle((262, yy + 5, 660 - r * 110, yy + 29), 12, (120, 130, 146))
    return im


def idea_b(small):
    """Compass: finding the way through the files."""
    im = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    paint(im, lambda m: m.ellipse((40, 40, 984, 984), 255), (158, 118, 240), (94, 53, 177))
    d.ellipse((135, 135, 889, 889), fill=(250, 248, 255))
    c = S / 2
    if not small:
        for i in range(12):
            a = math.radians(i * 30)
            inner = 285 if i % 3 == 0 else 315
            d.line((c + inner * math.cos(a), c + inner * math.sin(a), c + 345 * math.cos(a), c + 345 * math.sin(a)), (140, 116, 196), 24 if i % 3 == 0 else 14)
    a, length, width = math.radians(-52), 310, 120 if small else 95
    tip = (c + length * math.cos(a), c + length * math.sin(a))
    tail = (c - length * math.cos(a), c - length * math.sin(a))
    side = (width * math.cos(a + math.pi / 2), width * math.sin(a + math.pi / 2))
    d.polygon([tip, (c + side[0], c + side[1]), (c - side[0], c - side[1])], (240, 98, 60))
    d.polygon([tail, (c + side[0], c + side[1]), (c - side[0], c - side[1])], (52, 66, 88))
    if not small:
        d.ellipse((c - 38, c - 38, c + 38, c + 38), (250, 248, 255))
    return im


def idea_c(small):
    """Folder with a compass needle star."""
    im = Image.new('RGBA', (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    paint(im, lambda m: (m.rounded_rectangle((50, 130, 480, 420), 70, 255), m.rounded_rectangle((50, 215, 974, 900), 80, 255)), (94, 53, 177), (69, 34, 140))
    paint(im, lambda m: m.rounded_rectangle((50, 290, 974, 924), 80, 255), (158, 118, 240), (118, 74, 214))
    cx, cy, long, short = 512, 607, 270, 82 if small else 66
    points = []
    for i in range(8):
        a = math.radians(i * 45 - 90)
        r = long if i % 2 == 0 else short * 1.35
        points.append((cx + r * math.cos(a), cy + r * math.sin(a)))
    d.polygon(points, (255, 255, 255))
    if not small:
        for i in range(0, 8, 2):
            d.polygon([(cx, cy), points[i], points[(i + 1) % 8]], (212, 196, 250))
    return im


IDEAS = {'A': (idea_a, 'Two panes in a folder'), 'B': (idea_b, 'Compass'), 'C': (idea_c, 'Folder with compass star')}


def at(idea, size):
    return IDEAS[idea][0](size < 40).resize((size, size), Image.LANCZOS)


def sheet(path, others):
    title, text = (ImageFont.truetype('segoeuib.ttf', 22), ImageFont.truetype('segoeui.ttf', 15))
    row, width = 300, 1180
    im = Image.new('RGB', (width, row * 3 + 110), (255, 255, 255))
    d = ImageDraw.Draw(im)
    for n, (key, (_, name)) in enumerate(IDEAS.items()):
        y = n * row
        d.rectangle((640, y, width, y + row), (32, 32, 36))
        d.text((20, y + 8), f'{key}  {name}', (30, 30, 30), title)
        big = at(key, 256)
        im.paste(big, (20, y + 40), big)
        for left in (300, 660):
            x = left
            for size in SIZES[1:]:
                small = at(key, size)
                im.paste(small, (x, y + 150 - size // 2), small)
                x += size + 18
    y = row * 3
    d.line((0, y, width, y), (200, 200, 200))
    d.text((20, y + 12), 'Next to your other programs, 48 and 32 px:', (30, 30, 30), text)
    x = 340
    for source in [*others, 'A', 'B', 'C']:
        for size in (48, 32):
            one = at(source, size) if source in IDEAS else Image.open(source).convert('RGBA').resize((size, size), Image.LANCZOS)
            im.paste(one, (x, y + 55 - size // 2), one)
            x += size + 10
        x += 22
    im.save(path)


if __name__ == '__main__':
    if sys.argv[1] == 'sheet':
        sheet(sys.argv[2], sys.argv[3:])
    else:
        images = [at(sys.argv[2], s) for s in SIZES]
        images[0].save(sys.argv[3], format='ICO', append_images=images[1:], sizes=[(s, s) for s in SIZES])
