"""Draws Ekqo's pixel art (32px tiles) and writes it to PixelArt.txt.

    python3 tools/pixelart/generate.py

The art is built from simple shapes (ellipses, rectangles, lines), then outlined and
shaded automatically, so it stays consistent and easy to change. The result is plain text
(one palette letter per pixel) that the game reads at start-up. Small fixes can be made in
PixelArt.txt by hand, but running this script again replaces that file.
All art here is original to Ekqo.
"""
import os, random

OUT = os.path.join(os.path.dirname(__file__), "..", "..", "game", "Assets", "Ekqo", "Game", "Quest", "Resources", "PixelArt.txt")

PALETTE = [
    ("k", "1b1a2c", "outline"), ("K", "3b3652", "soft outline"),
    ("g", "5fbf55", "grass"), ("G", "3f9b46", "grass dark"), ("x", "2c7a3c", "grass darkest"), ("l", "9fe27c", "grass light"),
    ("p", "e3c38c", "path"), ("P", "c4a06a", "path dark"), ("z", "f2dcae", "path light"),
    ("w", "f4e7ca", "wall"), ("W", "cbb08c", "wall dark"), ("i", "fffaf0", "wall light"),
    ("r", "d65e4d", "roof"), ("R", "9c3a38", "roof dark"), ("q", "ee8a6c", "roof light"),
    ("o", "a36b40", "wood"), ("O", "6b442b", "wood dark"), ("j", "c98c58", "wood light"),
    ("y", "ffe27a", "light"), ("Y", "ffb347", "light deep"), ("F", "ffffff", "white"),
    ("b", "5b8fd9", "blue"), ("B", "3a5fa8", "blue dark"), ("c", "a8dcff", "blue light"),
    ("f", "ff86ad", "pink"), ("M", "c94f75", "pink dark"),
    ("s", "ffd9b3", "skin"), ("S", "e0a87c", "skin dark"),
    ("h", "6a3c26", "hair"), ("H", "43251a", "hair dark"), ("u", "8c5636", "hair light"),
    ("t", "3fb39a", "shirt"), ("T", "257a66", "shirt dark"), ("v", "7fd9c2", "shirt light"),
    ("n", "8a6ae0", "purple"), ("N", "5b43b0", "purple dark"),
    ("e", "fffbe8", "Ekqo"), ("E", "ffe08a", "Ekqo shade"), ("m", "ff9a9a", "cheek"),
    ("a", "b4b4cc", "stone"), ("A", "7c7c98", "stone dark"),
    ("d", "4e9a40", "leaf"), ("D", "2f6a2c", "leaf dark"), ("L", "86cc5c", "leaf light"),
    ("U", "d9d2b4", "Ekqo dim"), ("V", "a8a088", "Ekqo dim shade"),
    ("C", "e8505b", "red"), ("Q", "3fae5a", "green"),
]
HEX = {k: v for k, v, _ in PALETTE}


class Art:
    def __init__(self, w=32, h=None, fill="."):
        self.w, self.h = w, h or w
        self.px = [[fill] * self.w for _ in range(self.h)]

    def get(self, x, y):
        return self.px[y][x] if 0 <= x < self.w and 0 <= y < self.h else "."

    def set(self, x, y, c):
        if 0 <= x < self.w and 0 <= y < self.h:
            self.px[y][x] = c

    def rect(self, x0, y0, x1, y1, c):
        for y in range(y0, y1 + 1):
            for x in range(x0, x1 + 1):
                self.set(x, y, c)

    def ellipse(self, cx, cy, rx, ry, c):
        for y in range(int(cy - ry - 1), int(cy + ry + 2)):
            for x in range(int(cx - rx - 1), int(cx + rx + 2)):
                if ((x + 0.5 - cx) / rx) ** 2 + ((y + 0.5 - cy) / ry) ** 2 <= 1:
                    self.set(x, y, c)

    def line(self, x0, y0, x1, y1, c):
        n = max(abs(x1 - x0), abs(y1 - y0), 1)
        for i in range(n + 1):
            self.set(round(x0 + (x1 - x0) * i / n), round(y0 + (y1 - y0) * i / n), c)

    def poly(self, pts, c):
        ys = [p[1] for p in pts]
        for y in range(int(min(ys)), int(max(ys)) + 1):
            xs = []
            for i in range(len(pts)):
                (x0, y0), (x1, y1) = pts[i], pts[(i + 1) % len(pts)]
                if (y0 <= y + 0.5 < y1) or (y1 <= y + 0.5 < y0):
                    xs.append(x0 + (y + 0.5 - y0) * (x1 - x0) / (y1 - y0))
            xs.sort()
            for a, b in zip(xs[::2], xs[1::2]):
                for x in range(round(a), round(b)):
                    self.set(x, y, c)

    def outline(self, c="k", inside=None):
        """Draws an outline around everything opaque (on the transparent pixels next to it)."""
        add = []
        for y in range(self.h):
            for x in range(self.w):
                if self.px[y][x] != ".":
                    continue
                if any(self.get(x + dx, y + dy) != "." for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1))):
                    add.append((x, y))
        for x, y in add:
            self.set(x, y, c)

    def shade(self, base, dark, light=None, depth=2):
        """Darkens the lower-right edge of a colour area and lights the upper-left edge."""
        src = [row[:] for row in self.px]
        g = lambda x, y: src[y][x] if 0 <= x < self.w and 0 <= y < self.h else "."
        for y in range(self.h):
            for x in range(self.w):
                if src[y][x] != base:
                    continue
                if any(g(x + d, y + d) != base for d in range(1, depth + 1)) or g(x, y + depth) != base:
                    self.px[y][x] = dark
                elif light and (g(x - 1, y - 1) != base or g(x, y - 1) != base):
                    self.px[y][x] = light

    def replace(self, a, b):
        for y in range(self.h):
            for x in range(self.w):
                if self.px[y][x] == a:
                    self.px[y][x] = b

    def paste(self, other, ox, oy):
        for y in range(other.h):
            for x in range(other.w):
                if other.px[y][x] != ".":
                    self.set(ox + x, oy + y, other.px[y][x])

    def mirror(self):
        a = Art(self.w, self.h)
        a.px = [row[::-1] for row in self.px]
        return a

    def rows(self):
        return ["".join(r) for r in self.px]


SPRITES = {}


def sprite(name, art):
    SPRITES[name] = art
    return art


# ---------------------------------------------------------------- tiles

def grass(seed, tufts=10, flowers=0):
    rng = random.Random(seed)
    a = Art(32, fill="g")
    for _ in range(40):
        a.set(rng.randrange(32), rng.randrange(32), "G")
    for _ in range(tufts):
        x, y = rng.randrange(2, 30), rng.randrange(3, 30)
        a.set(x, y, "x"); a.set(x - 1, y - 1, "G"); a.set(x + 1, y - 1, "G"); a.set(x, y - 2, "l"); a.set(x - 2, y - 2, "G")
    for _ in range(flowers):
        x, y = rng.randrange(3, 29), rng.randrange(3, 29)
        petal = rng.choice("fFny")
        for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1), (1, -1), (-1, -1), (1, 1), (-1, 1)):
            a.set(x + dx, y + dy, petal)
        a.set(x, y, "Y" if petal == "y" else "y"); a.set(x, y + 2, "x"); a.set(x, y + 3, "x"); a.set(x + 1, y + 3, "G")
    return a


sprite("grass", grass(1))
sprite("grass2", grass(2, tufts=18))
sprite("flowers", grass(3, tufts=6, flowers=5))


def path():
    rng = random.Random(9)
    a = Art(32, fill="p")
    for _ in range(46):
        a.set(rng.randrange(32), rng.randrange(32), rng.choice("PPz"))
    for _ in range(4):
        x, y = rng.randrange(2, 29), rng.randrange(2, 29)
        a.set(x, y, "P"); a.set(x + 1, y, "P"); a.set(x, y - 1, "z")
    return a


sprite("path", path())


def stone():
    a = path()
    for cx, cy, rx, ry in ((9, 9, 6, 4.5), (22, 15, 6.5, 4.5), (11, 24, 6, 4.5)):
        s = Art(32)
        s.ellipse(cx, cy, rx, ry, "a")
        s.shade("a", "A", "F", 1)
        s.outline("K")
        a.paste(s, 0, 0)
    return a


sprite("stone", stone())


def roof():
    a = Art(32, fill="r")
    for band in range(4):
        y0 = band * 8
        a.rect(0, y0 + 6, 31, y0 + 7, "R")
        a.rect(0, y0, 31, y0, "q")
        off = 0 if band % 2 == 0 else 8
        for x in range(off, 32, 16):
            a.rect(x, y0, x, y0 + 5, "R")
    return a


sprite("roof", roof())


def wall(base=False):
    a = Art(32, fill="w")
    for y0 in range(0, 32, 8):
        a.rect(0, y0 + 7, 31, y0 + 7, "W")
        a.rect(0, y0, 31, y0, "i")
    if base:
        a.rect(0, 26, 31, 29, "W")
        a.rect(0, 30, 31, 31, "k")
    return a


sprite("wall", wall())
sprite("wall_low", wall(True))


def window():
    a = wall()
    a.rect(4, 4, 27, 25, "k")
    a.rect(5, 5, 26, 24, "O")
    a.rect(7, 7, 24, 22, "y")
    a.rect(7, 16, 24, 22, "Y")
    a.rect(15, 7, 16, 22, "O")
    a.rect(7, 14, 24, 15, "O")
    for x, y in ((9, 9), (10, 9), (9, 10), (19, 9), (20, 9), (19, 10)):
        a.set(x, y, "F")
    a.rect(3, 26, 28, 28, "j")
    a.rect(3, 28, 28, 28, "O")
    a.rect(3, 29, 28, 29, "k")
    return a


sprite("window", window())


def door():
    a = wall(True)
    a.rect(7, 2, 24, 29, "k")
    a.rect(8, 3, 23, 29, "o")
    for x in (12, 16, 20):
        a.rect(x, 3, x, 29, "O")
    a.rect(8, 3, 23, 3, "j")
    a.rect(20, 16, 21, 17, "y")
    a.rect(4, 30, 27, 31, "P")
    return a


sprite("door", door())


def fence():
    a = Art(32)
    for x0 in (3, 19):
        a.rect(x0, 6, x0 + 5, 28, "o")
        a.rect(x0, 6, x0, 28, "j")
        a.rect(x0 + 5, 6, x0 + 5, 28, "O")
    a.rect(0, 11, 31, 14, "o")
    a.rect(0, 20, 31, 23, "o")
    a.rect(0, 11, 31, 11, "j")
    a.rect(0, 20, 31, 20, "j")
    a.rect(0, 14, 31, 14, "O")
    a.rect(0, 23, 31, 23, "O")
    for x0 in (3, 19):
        a.rect(x0 + 1, 6, x0 + 4, 10, "o"); a.rect(x0 + 1, 15, x0 + 4, 19, "o"); a.rect(x0 + 1, 24, x0 + 4, 28, "o")
        a.rect(x0, 6, x0, 28, "j"); a.rect(x0 + 5, 6, x0 + 5, 28, "O")
    a.outline("k")
    return a


sprite("fence", fence())


def tree():
    a = Art(32)
    a.rect(13, 21, 18, 29, "o")
    a.rect(13, 21, 13, 29, "j")
    a.rect(18, 21, 18, 29, "O")
    c = Art(32)
    for cx, cy, r in ((16, 13, 11), (9, 16, 6.5), (23, 16, 6.5), (16, 7, 7.5)):
        c.ellipse(cx, cy, r, r * 0.92, "d")
    c.shade("d", "D", "L", 3)
    rng = random.Random(4)
    for _ in range(9):
        x, y = rng.randrange(8, 24), rng.randrange(5, 20)
        if c.get(x, y) == "d":
            c.set(x, y, "L"); c.set(x + 1, y + 1, "D")
    a.paste(c, 0, 0)
    a.outline("k")
    return a


sprite("tree", tree())


def bush(size=32, seed=5):
    a = Art(size)
    s = size / 32
    for cx, cy, rx, ry in ((16, 19, 13, 9), (10, 15, 7, 6), (21, 14, 8, 7), (16, 12, 6, 5)):
        a.ellipse(cx * s, cy * s, rx * s, ry * s, "d")
    a.shade("d", "D", "L", max(2, round(2 * s)))
    rng = random.Random(seed)
    for _ in range(int(6 * s * s)):
        x, y = rng.randrange(int(6 * s), int(26 * s)), rng.randrange(int(9 * s), int(24 * s))
        if a.get(x, y) == "d" and a.get(x + 1, y) == "d":
            a.set(x, y, "f"); a.set(x + 1, y, "M")
    a.outline("k")
    return a


sprite("bush", bush())
sprite("bush_big", bush(56, 6))


def lantern():
    a = Art(32)
    a.rect(14, 12, 17, 29, "A")
    a.rect(14, 12, 14, 29, "a")
    a.rect(11, 28, 20, 30, "A")
    a.rect(10, 2, 21, 3, "A")
    a.rect(11, 4, 20, 11, "y")
    a.rect(11, 8, 20, 11, "Y")
    a.rect(13, 5, 14, 6, "F")
    a.rect(15, 4, 16, 11, "A")
    a.outline("k")
    return a


sprite("lantern", lantern())


# ---------------------------------------------------------------- the child (chibi: big head, small body)

def eye(a, x, y, h=4, shine=True):
    """A big shiny eye, 2 wide."""
    a.rect(x, y, x + 1, y + h - 1, "k")
    a.rect(x, y + h - 2, x + 1, y + h - 1, "H")
    if shine:
        a.set(x, y, "F")


def child(facing, step):
    a = Art(32)
    side = facing == "side"
    # legs and shoes
    if side:
        if step:
            a.rect(11, 25, 13, 28, "b"); a.rect(18, 25, 20, 28, "b")
            a.rect(9, 28, 13, 29, "C"); a.rect(18, 28, 22, 29, "C")
        else:
            a.rect(14, 25, 17, 28, "b"); a.rect(14, 28, 19, 29, "C")
    else:
        lift = 1 if step else 0
        a.rect(11, 25, 14, 28 - lift, "b"); a.rect(17, 25, 20, 28, "b")
        a.rect(10, 28 - lift, 14, 29 - lift, "C"); a.rect(17, 28, 21, 29, "C")
    # body: a small rounded shirt
    a.ellipse(16, 23, 6.5, 4.5, "t")
    a.rect(10, 20, 21, 25, "t")
    if side:
        sw = 2 if step else 0
        a.rect(15 + sw, 21, 17 + sw, 24, "t")
        a.rect(15 + sw, 25, 17 + sw, 25, "s")
    else:
        sw = 1 if step else 0
        a.rect(7, 21 + sw, 9, 24 + sw, "t"); a.rect(22, 22 - sw, 24, 25 - sw, "t")
        a.rect(7, 25 + sw, 9, 25 + sw, "s"); a.rect(22, 26 - sw, 24, 26 - sw, "s")
        if facing == "down":
            a.ellipse(16, 23, 2, 1.5, "y")   # a little star badge on the shirt
    # head: big and round
    a.ellipse(16, 11.5, 11, 10, "s")
    if facing == "up":
        a.ellipse(16, 11, 11, 10, "h")
        a.rect(15, 0, 16, 1, "h")
        a.set(17, 0, "h")
        a.shade("h", "H", "u", 2)
    elif side:
        a.ellipse(14.5, 8, 11, 6.5, "h")
        a.rect(5, 8, 11, 17, "h")
        a.rect(19, 10, 25, 10, "h")
        a.rect(13, 1, 14, 2, "h")
        a.shade("h", "H", "u", 1)
        a.set(27, 14, "s"); a.set(27, 15, "s")       # little nose
        eye(a, 22, 13, 4)
        a.rect(20, 18, 21, 18, "m")
        a.set(24, 19, "S")
        a.rect(12, 13, 13, 15, "S")                  # ear
    else:
        a.ellipse(16, 8.5, 11.5, 7, "h")
        a.rect(5, 8, 7, 17, "h"); a.rect(24, 8, 26, 17, "h")
        # bangs
        for x in range(8, 24, 4):
            a.rect(x, 13, x + 1, 13, "h")
        a.rect(15, 0, 16, 1, "h"); a.set(17, 0, "h")
        a.shade("h", "H", "u", 1)
        eye(a, 11, 14, 4); eye(a, 19, 14, 4)
        a.rect(8, 18, 9, 18, "m"); a.rect(22, 18, 23, 18, "m")
        a.rect(15, 19, 16, 19, "S")
    a.shade("t", "T", "v", 1)
    a.outline("k")
    return a


for f in ("down", "up", "side"):
    sprite(f"child_{f}", child(f, False))
    sprite(f"child_{f}_step", child(f, True))


# ---------------------------------------------------------------- Ekqo
# A little light spirit from the Cloud Meadow: a soft, round mochi body, two floppy cloud
# ears with pink insides, a spark on his head, a star on his tummy, stubby feet that hop,
# and big shiny eyes. Expressions: normal, happy, talk, sleepy, tired (dim, before hello).

def ekqo_body(dim=False):
    a = Art(44)
    body, shade = ("U", "V") if dim else ("e", "E")
    # floppy ears, leaning out
    a.poly([(8, 22), (3, 12), (5, 7), (10, 9), (15, 18)], body)
    a.poly([(36, 22), (41, 12), (39, 7), (34, 9), (29, 18)], body)
    # body: round on top, a little wider at the bottom
    a.ellipse(22, 25, 15, 13, body)
    a.ellipse(22, 30, 16.5, 9.5, body)
    # feet
    a.ellipse(14.5, 39.5, 4, 2.5, body)
    a.ellipse(29.5, 39.5, 4, 2.5, body)
    a.shade(body, shade, "F" if not dim else None, 2)
    # inner ears
    a.poly([(6, 11), (8, 10), (11, 16), (8, 17)], "f" if not dim else "M")
    a.poly([(38, 11), (36, 10), (33, 16), (36, 17)], "f" if not dim else "M")
    # spark on his head (a small four-point star)
    spark = "Y" if dim else "y"
    # a little flame of light on his head, its tip leaning to one side
    a.ellipse(22, 9.5, 3.5, 3.5, spark)
    a.poly([(18, 9), (24, 1), (26, 9)], spark)
    a.set(24, 1, spark)
    a.rect(21, 12, 23, 13, spark)
    if not dim:
        a.rect(21, 8, 22, 10, "F")
    # star on his tummy
    t = "E" if not dim else "V"
    a.rect(21, 31, 22, 31, t); a.rect(20, 32, 23, 33, t); a.rect(21, 34, 22, 34, t)
    a.outline("k")
    return a


def ekqo_face(a, mood, dim=False):
    lx, rx, ey = 13, 26, 21
    if mood in ("sleepy", "happy"):
        for x in (lx, rx):
            if mood == "sleepy":       # closed, curved down
                a.rect(x, ey + 3, x + 4, ey + 3, "k"); a.set(x - 1, ey + 2, "k"); a.set(x + 5, ey + 2, "k")
            else:                      # ^ ^ smiling eyes
                a.rect(x + 1, ey + 1, x + 3, ey + 1, "k"); a.set(x, ey + 2, "k"); a.set(x + 4, ey + 2, "k")
                a.set(x - 1, ey + 3, "k"); a.set(x + 5, ey + 3, "k")
    else:
        for x in (lx, rx):
            # big oval eye: dark, with a blue shine at the bottom and two white sparkles
            a.rect(x + 1, ey, x + 3, ey, "k")
            a.rect(x, ey + 1, x + 4, ey + 6, "k")
            a.rect(x + 1, ey + 7, x + 3, ey + 7, "k")
            a.rect(x + 1, ey + 5, x + 3, ey + 6, "B")
            a.rect(x + 1, ey + 1, x + 2, ey + 2, "F")
            a.set(x + 3, ey + 5, "c")
            if dim:                    # tired: heavy lids
                a.rect(x, ey, x + 4, ey + 2, "V")
                a.rect(x, ey + 3, x + 4, ey + 3, "k")
    # cheeks
    a.rect(8, ey + 7, 11, ey + 8, "m" if not dim else "M")
    a.rect(32, ey + 7, 35, ey + 8, "m" if not dim else "M")
    # mouth
    my = ey + 8
    if mood == "talk":
        a.rect(20, my, 23, my + 3, "k")
        a.rect(21, my + 1, 22, my + 2, "C")
        a.rect(21, my + 2, 22, my + 2, "f")
    elif mood == "happy":
        a.rect(19, my, 24, my, "k")
        a.rect(20, my + 1, 23, my + 1, "C")
        a.rect(21, my + 2, 22, my + 2, "k")
        a.set(19, my + 1, "k"); a.set(24, my + 1, "k")
    elif mood == "sleepy" or dim:
        a.rect(21, my + 1, 22, my + 1, "k")
    else:                              # small cat-like smile
        a.set(19, my, "k"); a.set(20, my + 1, "k"); a.set(21, my, "k")
        a.set(22, my, "k"); a.set(23, my + 1, "k"); a.set(24, my, "k")
    return a


def ekqo(mood="normal", dim=False):
    return ekqo_face(ekqo_body(dim), mood, dim)


def ekqo_mud():
    """Mud spots, drawn over Ekqo until his bath (Chapter 1). Same size as Ekqo."""
    a = Art(44)
    for x, y in ((8, 31), (9, 32), (8, 32), (33, 35), (34, 35), (33, 36), (26, 39), (27, 39), (5, 15), (12, 36)):
        a.set(x, y, "O")
    a.set(9, 31, "o"); a.set(34, 34, "o")
    return a


sprite("ekqo_dim", ekqo("normal", dim=True))
sprite("ekqo", ekqo())
sprite("ekqo_happy", ekqo("happy"))
sprite("ekqo_talk", ekqo("talk"))
sprite("ekqo_sleepy", ekqo("sleepy"))
sprite("ekqo_mud", ekqo_mud())


# He grows as the story goes on, so each growth stage has its own drawing: shrinking the big
# one would smear its pixels. Stage 3 (Radiance) is the big drawing above, "ekqo"; Stage 1
# (Spark, 24px, smaller than the child) and Stage 2 (Glow, 32px) are drawn here.

def ekqo_young(size, mood="normal", dim=False):
    """Ekqo at Stage 1 (size 24) or Stage 2 (size 32): the same body, with a simpler face."""
    a = Art(size)
    k = size / 44
    body, shade = ("U", "V") if dim else ("e", "E")
    pts = lambda *ps: [(x * k, y * k) for x, y in ps]
    a.poly(pts((8, 23), (2, 12), (4, 7), (10, 8), (17, 19)), body)
    a.poly(pts((36, 23), (42, 12), (40, 7), (34, 8), (27, 19)), body)
    a.ellipse(size / 2, 25 * k, 15 * k, 13 * k, body)
    a.ellipse(size / 2, 30 * k, 16.5 * k, 9.5 * k, body)
    foot = round(14 * k)
    for x in (foot, size - foot):
        a.ellipse(x, 39 * k, 4.4 * k, 3 * k, body)
    a.shade(body, shade, "F" if not dim else None, 1)
    c, big = size // 2, size >= 32
    pink = "M" if dim else "f"
    for right in (False, True):
        m = lambda x: size - 1 - x if right else x
        for x, y in (((5, 8), (6, 8), (5, 9), (6, 9), (6, 10), (7, 10), (7, 11)) if big else ((4, 6), (4, 7), (5, 7), (5, 8))):
            a.set(m(x), y, pink)
    # the flame of light on his head, its tip leaning to one side
    spark = "Y" if dim else "y"
    if big:
        a.rect(c - 3, 6, c + 2, 8, spark); a.rect(c - 2, 5, c + 1, 9, spark); a.rect(c - 1, 3, c + 1, 4, spark); a.rect(c, 2, c + 1, 2, spark); a.set(c + 1, 1, spark)
    else:
        a.rect(c - 2, 4, c + 1, 6, spark); a.rect(c - 1, 3, c + 1, 3, spark); a.rect(c, 2, c + 1, 2, spark); a.set(c + 1, 1, spark)
    if not dim:
        a.rect(c - 1, 6 if big else 5, c - 1, 7 if big else 5, "F")
    a.outline("k")

    # face: left eye at x..x+w-1, mirrored for the right one
    w, h, x, y = (4, 6, 9, 15) if big else (3, 4, 6, 12)
    for ex in (x, size - x - w):
        if mood == "sleepy":
            a.rect(ex, y + h - 3, ex + w - 1, y + h - 3, "k"); a.set(ex - 1, y + h - 4, "k"); a.set(ex + w, y + h - 4, "k")
        elif mood == "happy":
            a.rect(ex + 1, y + 1, ex + w - 2, y + 1, "k"); a.set(ex, y + 2, "k"); a.set(ex + w - 1, y + 2, "k")
        else:
            a.rect(ex, y, ex + w - 1, y + h - 1, "k")
            if dim:                    # tired: heavy lids
                a.rect(ex, y, ex + w - 1, y + h // 2 - 1, "V")
            else:
                a.rect(ex + 1, y + 1, ex + 1, y + h // 3, "F")
            a.rect(ex + 1, y + h - 2, ex + w - 2, y + h - 2, "B")
            if big and not dim:        # round the corners
                for px in (ex, ex + w - 1):
                    a.set(px, y, body); a.set(px, y + h - 1, body)
    cheek = "M" if dim else "m"
    for cx in (x - 3, size - x + 1):
        a.rect(cx, y + h, cx + 1, y + h + (1 if big else 0), cheek)
    my = y + h
    if mood == "talk":
        a.rect(c - 1, my, c, my + 1, "k"); a.rect(c - 1, my + 1, c, my + 1, "C")
        if big:
            a.rect(c - 1, my + 2, c, my + 2, "k"); a.rect(c - 2, my, c - 2, my + 2, "k"); a.rect(c + 1, my, c + 1, my + 2, "k")
    elif mood == "happy":
        a.rect(c - 2, my - 1, c + 1, my - 1, "k"); a.rect(c - 1, my, c, my, "C")
    elif mood == "sleepy" or dim:
        a.rect(c - 1, my, c, my, "k")
    else:                              # small smile
        a.set(c - 2, my - 1, "k"); a.rect(c - 1, my, c, my, "k"); a.set(c + 1, my - 1, "k")
    return a


def ekqo_young_mud(size):
    """The mud spots for a Stage 1 or Stage 2 Ekqo."""
    a = Art(size)
    for x, y in ((8, 32), (33, 35), (27, 38), (13, 36)):
        px, py = int(x * size / 44), int(y * size / 44)
        a.set(px, py, "O"); a.set(px + 1, py, "o")
    return a


for prefix, size in (("ekqo1", 24), ("ekqo2", 32)):
    sprite(f"{prefix}_dim", ekqo_young(size, dim=True))
    sprite(prefix, ekqo_young(size))
    for mood in ("happy", "talk", "sleepy"):
        sprite(f"{prefix}_{mood}", ekqo_young(size, mood))
    sprite(f"{prefix}_mud", ekqo_young_mud(size))


# ---------------------------------------------------------------- word pictures and icons

def card(fill=None):
    return Art(32, fill="." if fill is None else fill)


def pic_star():
    a = card()
    import math
    pts = []
    for i in range(10):
        r = 14 if i % 2 == 0 else 6
        ang = -math.pi / 2 + i * math.pi / 5
        pts.append((round(16 + r * math.cos(ang)), round(17 + r * math.sin(ang))))
    a.poly(pts, "y")
    a.shade("y", "Y", "F", 2)
    a.outline("k")
    return a


def pic_light():
    a = card()
    for i in range(8):
        import math
        ang = i * math.pi / 4
        a.line(round(16 + 11 * math.cos(ang)), round(16 + 11 * math.sin(ang)), round(16 + 14 * math.cos(ang)), round(16 + 14 * math.sin(ang)), "Y")
    a.ellipse(16, 16, 8, 8, "y")
    a.shade("y", "Y", "F", 2)
    a.outline("k")
    return a


def pic_night():
    a = card("B")
    m = Art(32)
    m.ellipse(14, 17, 10, 10, "y")
    m.ellipse(19, 13, 8.5, 8.5, ".")
    m.shade("y", "Y", None, 1)
    m.outline("k")
    a.paste(m, 0, 0)
    for x, y in ((24, 6), (27, 20), (8, 5), (22, 27)):
        a.set(x, y, "F"); a.set(x + 1, y, "c"); a.set(x - 1, y, "c"); a.set(x, y + 1, "c"); a.set(x, y - 1, "c")
    a.rect(0, 0, 31, 0, "k"); a.rect(0, 31, 31, 31, "k"); a.rect(0, 0, 0, 31, "k"); a.rect(31, 0, 31, 31, "k")
    return a


def pic_hello():
    a = card()
    a.rect(10, 12, 21, 26, "s")
    for i, x in enumerate((10, 13, 16, 19)):
        a.rect(x, 4 + (i % 2) * 2, x + 1, 13, "s")
    a.rect(4, 14, 9, 17, "s"); a.rect(6, 12, 9, 14, "s")
    a.shade("s", "S", None, 1)
    a.outline("k")
    for y in (6, 10):
        a.line(25, y, 28, y - 2, "Y")
    a.line(25, 14, 29, 14, "Y")
    return a


def pic_yes():
    a = card()
    a.ellipse(16, 16, 13, 13, "Q")
    a.shade("Q", "G", "l", 2)
    a.outline("k")
    for d in range(3):
        a.line(9, 16 + d, 14, 21 + d, "F")
        a.line(14, 21 + d, 23, 10 + d, "F")
    return a


def pic_no():
    a = card()
    a.ellipse(16, 16, 13, 13, "C")
    a.shade("C", "R", "m", 2)
    a.outline("k")
    for d in range(3):
        a.line(10 + d, 10, 21 + d, 21, "F")
        a.line(21 + d, 10, 10 + d, 21, "F")
    return a


def pic_name():
    a = card()
    a.rect(3, 8, 28, 25, "w")
    a.rect(3, 8, 28, 12, "b")
    a.shade("w", "W", None, 1)
    a.outline("k")
    a.rect(7, 17, 24, 18, "k")
    a.rect(7, 21, 18, 21, "A")
    a.rect(10, 10, 21, 10, "F")
    return a


def pic_garden():
    a = card()
    a.ellipse(16, 24, 14, 6, "d")
    a.shade("d", "D", "L", 2)
    for x, c in ((8, "f"), (16, "y"), (24, "n")):
        a.line(x, 22, x, 12, "D")
        a.set(x + 1, 17, "L"); a.set(x + 2, 16, "L")
        a.ellipse(x + 0.5, 10.5, 3, 3, c)
        a.set(x, 10, "y" if c != "y" else "Y")
    a.outline("k")
    return a


def pic_who():
    a = card()
    q = [
        "..nnnnnn..",
        ".nnnnnnnn.",
        "nnn....nnn",
        "nn......nn",
        ".......nnn",
        "......nnn.",
        ".....nnn..",
        "....nnn...",
        "....nn....",
        "....nn....",
        "..........",
        "....nn....",
        "....nn....",
    ]
    for y, row in enumerate(q):
        for x, ch in enumerate(row):
            if ch != ".":
                for dy in range(2):
                    for dx in range(2):
                        a.set(6 + x * 2 + dx, 3 + y * 2 + dy, ch)
    a.shade("n", "N", None, 1)
    a.outline("k")
    return a


def pic_heart():
    a = card()
    a.ellipse(11, 12, 7, 7, "C")
    a.ellipse(21, 12, 7, 7, "C")
    a.poly([(4, 14), (28, 14), (16, 28)], "C")
    a.shade("C", "R", "m", 2)
    a.set(9, 9, "F"); a.set(10, 9, "F"); a.set(9, 10, "F")
    a.outline("k")
    return a


def pic_house():
    a = card()
    a.rect(7, 15, 24, 28, "w")
    a.shade("w", "W", None, 1)
    a.poly([(3, 16), (16, 4), (29, 16)], "r")
    a.shade("r", "R", "q", 1)
    a.rect(14, 20, 18, 28, "o")
    a.rect(9, 18, 12, 21, "y"); a.rect(20, 18, 23, 21, "y")
    a.outline("k")
    return a


def pic_bed():
    a = card()
    a.rect(3, 12, 6, 28, "o")
    a.rect(26, 18, 28, 28, "o")
    a.rect(5, 19, 27, 24, "b")
    a.rect(5, 17, 12, 19, "F")
    a.rect(12, 17, 27, 19, "b")
    a.shade("b", "B", "c", 1)
    a.outline("k")
    for x, y, s in ((19, 4, 3), (25, 9, 2)):
        a.line(x, y, x + s, y, "n"); a.line(x + s, y, x, y + s, "n"); a.line(x, y + s, x + s, y + s, "n")
    return a


def pic_book():
    a = card()
    a.rect(3, 6, 15, 26, "n"); a.rect(17, 6, 28, 26, "n")
    a.rect(15, 6, 16, 27, "N")
    a.shade("n", "N", None, 1)
    for x in (8, 22):
        a.ellipse(x + 0.5, 16, 3, 3, "y")
    a.outline("k")
    return a


def pic_page():
    a = card()
    a.rect(6, 3, 25, 28, "i")
    a.shade("i", "W", None, 1)
    a.ellipse(15.5, 10, 4, 4, "y")
    for y in (17, 21, 25):
        a.rect(9, y, 22 if y != 25 else 17, y, "A")
    a.outline("k")
    return a


def pic_jar():
    a = card()
    a.rect(8, 9, 23, 28, "c")
    a.ellipse(16, 19, 5.5, 5.5, "y")
    a.set(14, 19, "k"); a.set(18, 19, "k")
    a.rect(7, 4, 24, 8, "o")
    a.rect(7, 4, 24, 4, "j")
    a.set(10, 12, "F"); a.set(10, 13, "F"); a.set(10, 14, "F")
    a.outline("k")
    return a


def icon_hint():
    """The hint button: a light bulb (Ekqo's hint glow)."""
    a = card()
    a.ellipse(16, 13, 9, 9, "y")
    a.rect(12, 19, 19, 23, "y")
    a.shade("y", "Y", "F", 2)
    a.rect(12, 24, 19, 25, "A"); a.rect(13, 26, 18, 27, "a"); a.rect(14, 28, 17, 28, "A")
    a.rect(15, 14, 16, 22, "Y"); a.set(14, 14, "Y"); a.set(17, 14, "Y")
    a.outline("k")
    for x0, y0, x1, y1 in ((3, 6, 5, 7), (27, 6, 29, 7), (2, 14, 4, 14), (28, 14, 30, 14)):
        a.line(x0, y0, x1, y1, "Y")
    return a


def sparkle():
    """The twinkle over things in the garden the child can tap to hear their word."""
    rows = [
        "......k......",
        ".....kyk.....",
        ".....kyk.....",
        "....kyYyk....",
        ".kkkyYFYykkk.",
        "kyyyYFFFYyyyk",
        ".kkkyYFYykkk.",
        "....kyYyk....",
        ".....kyk.....",
        ".....kyk.....",
        "......k......",
    ]
    a = Art(13, 11)
    a.px = [list(r) for r in rows]
    return a


def icon_gear():
    """The settings button: a cogwheel."""
    import math
    a = Art(32, 32)
    for i in range(8):
        ang = i * math.pi / 4
        cx, cy = 16 + 11 * math.cos(ang), 16 + 11 * math.sin(ang)
        a.ellipse(cx, cy, 3.2, 3.2, "a")
    a.ellipse(16, 16, 11, 11, "a")
    a.shade("a", "A", "F", 2)
    a.ellipse(16, 16, 4.5, 4.5, ".")
    a.outline("k")
    return a


# ---------------------------------------------------------------- trail clues (Q1)
# Drawn on top of the grass where the light landed and on the way to the bushes. The light
# drops and footprints glow (they stay bright at night); the dent, twigs and leaf are tinted.

def clue_dent():
    """The flattened grass where the light landed: a dark hollow with sparks left in it."""
    a = Art(32, 32)
    a.ellipse(16, 17, 15, 11, "l")
    a.ellipse(16, 17, 13, 9, "G")
    a.ellipse(16, 18, 10, 6.5, "x")
    a.ellipse(15, 19, 6, 3.5, "D")
    for x, y in ((8, 14), (23, 21), (19, 13), (11, 22), (16, 18), (25, 15)):
        a.set(x, y, "y")
    a.set(16, 17, "F")
    return a


def clue_drops():
    """Little drops of light, like the light dripped as it crawled."""
    a = Art(32, 32)
    for cx, cy, r in ((9, 20, 2.6), (17, 14, 3.2), (24, 22, 2.4)):
        a.ellipse(cx, cy, r, r * 1.15, "y")
        a.set(int(cx), int(cy - r), "y")
        a.set(int(cx) - 1, int(cy) - 1, "F")
        a.set(int(cx), int(cy + r) - 1, "Y")
    return a


def clue_twigs():
    """Broken twigs: snapped sticks with a few leaves."""
    a = Art(32, 32)
    a.line(5, 22, 15, 16, "o"); a.line(5, 23, 15, 17, "O")
    a.line(18, 15, 27, 10, "o"); a.line(18, 16, 27, 11, "O")
    a.line(10, 25, 22, 24, "j"); a.line(10, 26, 22, 25, "o")
    a.set(15, 15, "j"); a.set(18, 14, "j")          # the snapped ends
    a.ellipse(24, 8, 2, 1.4, "d"); a.ellipse(8, 19, 2, 1.4, "d")
    a.outline("k")
    return a


def clue_leaf():
    """Just a leaf: the dead end. It doesn't glow, so it isn't a clue."""
    a = Art(32, 32)
    a.poly([(8, 22), (14, 12), (24, 9), (21, 18), (12, 24)], "d")
    a.shade("d", "D", "L", 1)
    a.line(9, 23, 22, 11, "D")
    a.line(6, 25, 9, 22, "O")
    a.outline("k")
    return a


def clue_steps():
    """Tiny glowing footprints walking up and to the right."""
    a = Art(32, 32)
    for i, (x, y) in enumerate(((5, 26), (11, 21), (17, 16), (23, 11), (28, 6))):
        dx = -2 if i % 2 else 2
        a.ellipse(x + dx, y, 2.2, 3, "y")
        a.set(x + dx, y + 1, "Y")
        a.set(x + dx - 1, y - 4, "y"); a.set(x + dx + 1, y - 4, "y")
    return a


def pic_play():
    """Let's play: a bouncy ball with motion lines."""
    a = card()
    a.ellipse(18, 17, 11, 11, "C")
    a.poly([(18, 6), (29, 14), (29, 20), (18, 17)], "y")
    a.poly([(7, 20), (18, 17), (18, 28), (10, 25)], "b")
    a.outline("k")
    a.set(14, 10, "F"); a.set(15, 10, "F"); a.set(14, 11, "F")
    for y in (12, 17, 22):
        a.line(1, y, 4, y, "A")
    return a


def pic_eat():
    """Let's eat: a bowl of rice with a spoon and steam."""
    a = card()
    a.ellipse(16, 17, 11, 5, "F")
    a.shade("F", "w", None, 1)
    a.poly([(4, 18), (28, 18), (23, 27), (9, 27)], "b")
    a.shade("b", "B", "c", 1)
    a.rect(13, 27, 19, 28, "B")
    a.line(22, 8, 27, 16, "a")
    a.ellipse(21.5, 7, 2, 2.5, "a")
    a.outline("k")
    for x in (10, 15):
        a.set(x, 9, "A"); a.set(x + 1, 8, "A"); a.set(x, 7, "A"); a.set(x + 1, 6, "A")
    return a


def face(a):
    a.ellipse(16, 16, 12, 12, "s")
    a.shade("s", "S", None, 1)
    a.outline("k")


def pic_scared():
    """I'm scared: wide eyes, wobbly mouth, a sweat drop."""
    a = card()
    face(a)
    for x in (11, 21):
        a.ellipse(x, 14, 2.5, 3, "F")
        a.rect(x, 14, x, 15, "k")
    a.line(8, 9, 12, 8, "h"); a.line(20, 8, 24, 9, "h")
    for i, x in enumerate(range(11, 22)):
        a.set(x, 22 + (i // 2) % 2, "k")
    a.ellipse(27, 9, 1.5, 2, "c")
    a.set(27, 7, "c")
    return a


def pic_not_scared():
    """I'm not scared: a big brave smile."""
    a = card()
    face(a)
    for x in (11, 21):
        a.rect(x, 12, x, 15, "k")
    a.line(8, 9, 12, 10, "h"); a.line(20, 10, 24, 9, "h")
    a.line(10, 20, 13, 23, "k"); a.line(13, 23, 19, 23, "k"); a.line(19, 23, 22, 20, "k")
    a.rect(14, 21, 18, 22, "F")
    a.set(8, 18, "m"); a.set(9, 18, "m"); a.set(23, 18, "m"); a.set(24, 18, "m")
    return a


sprite("sparkle", sparkle())
sprite("clue_dent", clue_dent())
sprite("clue_drops", clue_drops())
sprite("clue_twigs", clue_twigs())
sprite("clue_leaf", clue_leaf())
sprite("clue_steps", clue_steps())
sprite("icon_gear", icon_gear())
sprite("icon_hint", icon_hint())
sprite("pic_hello", pic_hello())
sprite("pic_yes", pic_yes())
sprite("pic_no", pic_no())
sprite("pic_name", pic_name())
sprite("pic_star", pic_star())
sprite("pic_light", pic_light())
sprite("pic_night", pic_night())
sprite("pic_garden", pic_garden())
sprite("pic_who", pic_who())
sprite("pic_dont_be_scared", pic_heart())
sprite("pic_come_to_my_house", pic_house())
sprite("pic_sleep_there", pic_bed())
sprite("pic_play", pic_play())
sprite("pic_eat", pic_eat())
sprite("pic_scared", pic_scared())
sprite("pic_not_scared", pic_not_scared())
sprite("book", pic_book())
sprite("page", pic_page())
sprite("jar", pic_jar())


# ---------------------------------------------------------------- Chapter 1 rooms (Q2-Q4)
# Grandma's kitchen, the bathroom, and the living room with the bedroom next door. Seen from
# above like the garden: floors to walk on, the back wall along the top, furniture on the floor.

def floor_wood():
    a = Art(32, fill="j")
    for y0 in range(0, 32, 8):
        a.rect(0, y0 + 7, 31, y0 + 7, "o")
        off = 0 if (y0 // 8) % 2 == 0 else 16
        a.rect(off + 11, y0, off + 11, y0 + 6, "o")
        a.set((off + 4) % 32, y0 + 3, "z")
    return a


def floor_tile():
    a = Art(32, fill="i")
    for y in range(0, 32, 16):
        for x in range(0, 32, 16):
            if (x + y) // 16 % 2 == 0:
                a.rect(x, y, x + 15, y + 15, "c")
    a.rect(0, 15, 31, 15, "a"); a.rect(15, 0, 15, 31, "a")
    a.rect(0, 31, 31, 31, "a"); a.rect(31, 0, 31, 31, "a")
    return a


def rug():
    a = Art(32, fill="n")
    a.rect(0, 0, 31, 1, "N"); a.rect(0, 30, 31, 31, "N")
    for x in range(2, 30, 6):
        a.rect(x, 10, x + 2, 12, "f"); a.rect(x + 3, 19, x + 5, 21, "y")
    return a


def wall_in():
    a = Art(32, fill="w")
    for x in range(0, 32, 8):
        a.rect(x, 0, x, 25, "i")
    a.rect(0, 26, 31, 28, "o")
    a.rect(0, 26, 31, 26, "j")
    a.rect(0, 29, 31, 31, "O")
    return a


def window_in():
    a = wall_in()
    a.rect(5, 3, 26, 22, "k")
    a.rect(6, 4, 25, 21, "c")
    a.rect(6, 16, 25, 21, "l")
    a.ellipse(20, 9, 3, 3, "y")
    a.rect(15, 4, 16, 21, "o")
    a.rect(6, 12, 25, 13, "o")
    a.rect(4, 22, 27, 24, "j")
    return a


def photo():
    a = wall_in()
    a.rect(7, 4, 24, 21, "k")
    a.rect(8, 5, 23, 20, "Y")
    a.rect(10, 7, 21, 18, "c")
    for x, c in ((12, "h"), (16, "a"), (20, "H")):
        a.ellipse(x, 12, 1.8, 1.8, "s"); a.set(x, 10, c); a.set(x - 1, 10, c)
        a.rect(x - 2, 15, x + 1, 18, "t" if c != "a" else "n")
    return a


def mirror():
    a = wall_in()
    a.ellipse(16, 12, 9, 10, "k")
    a.ellipse(16, 12, 8, 9, "c")
    a.line(11, 8, 15, 4, "F"); a.line(12, 11, 18, 5, "F")
    return a


def towel_rail():
    a = wall_in()
    a.rect(4, 6, 27, 7, "A")
    a.rect(8, 7, 23, 22, "f")
    a.shade("f", "M", "F", 1)
    a.rect(8, 18, 23, 19, "F")
    a.outline("k")
    return a


def counter(top="a"):
    a = Art(32, fill="o")
    a.rect(0, 0, 31, 13, top)
    a.rect(0, 13, 31, 13, "A")
    a.rect(2, 16, 14, 29, "j"); a.rect(17, 16, 29, 29, "j")
    a.rect(12, 21, 13, 23, "A"); a.rect(18, 21, 19, 23, "A")
    a.rect(0, 30, 31, 31, "O")
    return a


def stove():
    a = counter("A")
    for cx in (9, 23):
        a.ellipse(cx, 7, 5, 4, "k"); a.ellipse(cx, 7, 3, 2.5, "C")
    a.ellipse(23, 5, 6, 4.5, "a"); a.rect(17, 3, 29, 6, "a"); a.rect(18, 0, 28, 2, "A")
    a.set(21, 0, "F"); a.set(25, 0, "F")
    return a


def fridge():
    a = Art(32, fill="F")
    a.rect(0, 0, 31, 31, "i")
    a.rect(1, 0, 30, 30, "F")
    a.rect(1, 12, 30, 12, "a")
    a.rect(25, 3, 26, 9, "A"); a.rect(25, 15, 26, 24, "A")
    a.rect(6, 4, 9, 7, "y"); a.rect(12, 17, 15, 20, "C")
    a.rect(0, 31, 31, 31, "A")
    return a


def cups():
    a = counter()
    for x, c in ((5, "b"), (13, "C"), (21, "Q")):
        a.rect(x, 2, x + 5, 10, c); a.rect(x + 6, 4, x + 7, 7, c)
        a.rect(x + 1, 2, x + 4, 3, "c")
    return a


def table(food=False, part="l"):
    a = Art(32, fill="j")
    a.rect(0, 0, 31, 1, "z")
    a.rect(0, 26, 31, 27, "O")
    if part == "l":
        a.rect(0, 0, 0, 27, "O")
    else:
        a.rect(31, 0, 31, 27, "O")
    a.rect(2 if part == "l" else 26, 28, 5 if part == "l" else 29, 31, "O")
    if food:
        for cx, cy, c in ((10, 9, "F"), (22, 17, "y")) if part == "l" else ((10, 17, "C"), (22, 9, "F")):
            a.ellipse(cx, cy, 6, 4.5, "i"); a.ellipse(cx, cy, 4, 3, c)
    return a


def chair():
    a = Art(32)
    a.rect(8, 10, 23, 24, "o")
    a.rect(8, 4, 23, 9, "O")
    a.rect(9, 25, 11, 29, "O"); a.rect(20, 25, 22, 29, "O")
    a.shade("o", "O", "j", 1)
    a.outline("k")
    return a


def sink():
    a = counter("i")
    a.ellipse(16, 7, 10, 5, "a"); a.ellipse(16, 7, 8, 3.5, "c")
    a.rect(15, 0, 17, 3, "A")
    a.rect(24, 9, 29, 12, "f"); a.rect(25, 9, 28, 9, "F")   # the soap
    return a


def tub(part):
    a = Art(32, fill="F")
    a.rect(0, 0, 31, 31, "F")
    inner = (5, 5, 31, 26) if part == "l" else (0, 5, 26, 26)
    a.rect(*inner, "c")
    a.rect(inner[0], inner[1], inner[2], inner[1] + 1, "b")
    a.rect(0, 31, 31, 31, "a")
    if part == "l":
        a.rect(0, 0, 0, 31, "a"); a.rect(2, 12, 3, 18, "A")
    else:
        a.rect(31, 0, 31, 31, "a")
        for x, y in ((6, 10), (12, 16), (18, 9), (9, 21)):
            a.ellipse(x, y, 2.5, 2.5, "F"); a.set(x - 1, y - 1, "c")
    return a


def duck():
    a = floor_tile()
    d = Art(32)
    d.ellipse(16, 20, 8, 6, "y"); d.ellipse(11, 12, 5, 5, "y")
    d.rect(4, 12, 7, 13, "Y")
    d.shade("y", "Y", "F", 1)
    d.set(10, 11, "k")
    d.outline("k")
    a.paste(d, 0, 0)
    return a


def sofa(part):
    a = Art(32)
    a.rect(0, 2, 31, 12, "C")
    a.rect(0, 13, 31, 26, "m")
    if part == "l":
        a.rect(0, 2, 5, 28, "C")
    else:
        a.rect(26, 2, 31, 28, "C")
    a.rect(0, 27, 31, 28, "R")
    a.shade("m", "C", "F", 1)
    a.outline("k")
    return a


def tv():
    a = Art(32)
    a.rect(2, 16, 29, 30, "o"); a.rect(2, 16, 29, 16, "j")
    a.rect(4, 2, 27, 15, "k"); a.rect(6, 4, 25, 13, "B")
    a.line(8, 6, 12, 6, "c")
    a.rect(14, 15, 17, 16, "A")
    a.outline("k")
    return a


def plant():
    a = Art(32)
    a.poly([(10, 21), (22, 21), (20, 30), (12, 30)], "r")
    a.shade("r", "R", "q", 1)
    for cx, cy, rx, ry in ((16, 12, 7, 8), (10, 15, 5, 4), (22, 15, 5, 4), (16, 5, 4, 4)):
        a.ellipse(cx, cy, rx, ry, "d")
    a.shade("d", "D", "L", 2)
    a.outline("k")
    return a


def lamp():
    a = Art(32)
    a.rect(15, 12, 16, 28, "A")
    a.ellipse(16, 29, 6, 2, "A")
    a.poly([(9, 12), (23, 12), (20, 3), (12, 3)], "y")
    a.shade("y", "Y", "F", 1)
    a.outline("k")
    return a


def bed(part):
    a = Art(32, fill="o")
    a.rect(2, 0 if part == "bottom" else 2, 29, 31 if part == "top" else 27, "F" if part == "top" else "b")
    if part == "top":
        a.rect(0, 0, 31, 3, "O")
        a.rect(6, 6, 25, 15, "i")
        a.shade("i", "a", None, 1)
        a.rect(2, 20, 29, 31, "b")
        a.rect(2, 20, 29, 21, "c")
    else:
        a.shade("b", "B", "c", 1)
        a.rect(0, 28, 31, 31, "O")
    a.rect(0, 0, 1, 31, "O"); a.rect(30, 0, 31, 31, "O")
    return a


def wall_side():
    """The wall between the living room and the bedroom, seen from above."""
    a = Art(32, fill="j")
    a.rect(10, 0, 21, 31, "w")
    a.rect(10, 0, 11, 31, "i"); a.rect(20, 0, 21, 31, "W")
    a.rect(9, 0, 9, 31, "k"); a.rect(22, 0, 22, 31, "k")
    return a


for name, art in (
    ("floor_wood", floor_wood()), ("floor_tile", floor_tile()), ("rug", rug()),
    ("wall_in", wall_in()), ("window_in", window_in()), ("photo", photo()), ("mirror", mirror()),
    ("towel_rail", towel_rail()), ("counter", counter()), ("stove", stove()), ("fridge", fridge()),
    ("cups", cups()), ("table_l", table(False, "l")), ("table_r", table(False, "r")),
    ("table_food_l", table(True, "l")), ("table_food_r", table(True, "r")), ("chair", chair()),
    ("sink", sink()), ("tub_l", tub("l")), ("tub_r", tub("r")), ("duck", duck()),
    ("sofa_l", sofa("l")), ("sofa_r", sofa("r")), ("tv", tv()), ("plant", plant()),
    ("lamp", lamp()), ("bed_top", bed("top")), ("bed_bottom", bed("bottom")), ("wall_side", wall_side()),
):
    sprite(name, art)


# ---------------------------------------------------------------- the family (Q2-Q4)
# Grown-ups are taller than the child (32 x 44), drawn facing the camera.

def person(hair, hair_dark, top, top_dark, top_light, bottom, style, grey=False):
    a = Art(32, 44)
    # legs and shoes
    a.rect(11, 36, 14, 41, bottom); a.rect(17, 36, 20, 41, bottom)
    a.rect(10, 41, 14, 42, "k"); a.rect(17, 41, 21, 42, "k")
    if style in ("grandma", "mom"):
        a.poly([(8, 25), (23, 25), (25, 39), (6, 39)], top)    # a long dress / longyi
        a.rect(8, 33, 23, 39, bottom if style == "grandma" else top)
    # body and arms
    a.rect(9, 22, 22, 34, top)
    a.rect(6, 23, 8, 32, top); a.rect(23, 23, 25, 32, top)
    a.rect(6, 33, 8, 34, "s"); a.rect(23, 33, 25, 34, "s")
    # head
    a.ellipse(16, 12, 9, 9.5, "s")
    if style == "grandma":
        a.ellipse(16, 7, 9.5, 5, hair); a.ellipse(16, 2.5, 4, 3, hair)     # a bun
    elif style == "mom":
        a.ellipse(16, 7, 10, 5.5, hair); a.rect(6, 7, 8, 24, hair); a.rect(23, 7, 25, 24, hair)
    elif style == "grandpa":
        a.ellipse(16, 5, 8, 3, hair); a.rect(7, 7, 8, 12, hair); a.rect(23, 7, 24, 12, hair)
    else:  # dad
        a.ellipse(16, 6, 9.5, 4.5, hair); a.rect(7, 6, 8, 11, hair); a.rect(23, 6, 24, 11, hair)
    a.shade(hair, hair_dark, None, 1)
    eye(a, 12, 11, 3); eye(a, 18, 11, 3)
    if style in ("grandma", "grandpa"):
        for x in (10, 17):   # round glasses
            a.rect(x + 1, 9, x + 3, 9, "A"); a.rect(x + 1, 15, x + 3, 15, "A")
            a.rect(x, 10, x, 14, "A"); a.rect(x + 4, 10, x + 4, 14, "A")
        a.rect(15, 11, 16, 11, "A")
    a.rect(9, 16, 10, 16, "m"); a.rect(21, 16, 22, 16, "m")
    a.rect(14, 18, 17, 18, "S"); a.set(13, 17, "S"); a.set(18, 17, "S")
    if style == "grandpa":
        a.rect(13, 19, 18, 20, hair)          # a moustache
    a.shade(top, top_dark, top_light, 1)
    a.outline("k")
    return a


PEOPLE = {
    "grandma": person("a", "A", "n", "N", "F", "M", "grandma"),
    "grandpa": person("a", "A", "w", "W", "i", "o", "grandpa"),
    "mom":     person("h", "H", "f", "M", "F", "f", "mom"),
    "dad":     person("H", "k", "b", "B", "c", "O", "dad"),
}
for name, art in PEOPLE.items():
    sprite(name, art)


def portrait(name, bg):
    """A family member's face on a card (the word pictures for mother, father...)."""
    a = Art(32, fill=".")
    a.ellipse(16, 17, 15, 15, bg)
    p = PEOPLE[name]
    head = Art(32)
    for y in range(0, 26):
        for x in range(32):
            head.set(x, y + 5, p.get(x, y))
    a.paste(head, 0, 0)
    return a


# ---------------------------------------------------------------- Chapter 1 word pictures

def pic_rice():
    a = card()
    a.ellipse(16, 22, 13, 6, "i"); a.ellipse(16, 21, 10, 4, "a")
    a.ellipse(16, 16, 9, 7, "F")
    a.shade("F", "i", None, 1)
    for x, y in ((12, 13), (17, 11), (20, 16), (14, 18)):
        a.set(x, y, "a")
    a.outline("k")
    return a


def pic_bread():
    a = card()
    a.ellipse(16, 12, 11, 7, "j"); a.rect(5, 12, 27, 26, "j")
    a.shade("j", "o", "z", 2)
    a.rect(9, 14, 23, 24, "z")
    a.outline("k")
    return a


def pic_fruit():
    """Ekqo's favourite: a round, sour, yellow-green fruit."""
    a = card()
    a.ellipse(16, 18, 11, 10, "L")
    a.shade("L", "Q", "y", 2)
    a.rect(15, 4, 16, 8, "O")
    a.ellipse(21, 6, 4, 2, "d")
    a.set(11, 13, "F"); a.set(12, 12, "F")
    a.outline("k")
    return a


def pic_water():
    a = card()
    a.poly([(8, 6), (24, 6), (22, 28), (10, 28)], "c")
    a.rect(9, 12, 23, 27, "b")
    a.shade("b", "B", "c", 1)
    a.rect(10, 8, 11, 20, "F")
    a.outline("k")
    return a


def pic_milk():
    a = card()
    a.poly([(10, 10), (22, 10), (22, 29), (10, 29)], "F")
    a.poly([(10, 10), (13, 4), (19, 4), (22, 10)], "i")
    a.rect(10, 16, 22, 22, "b")
    a.ellipse(16, 19, 2, 2, "F")
    a.outline("k")
    return a


def pic_egg():
    a = card()
    a.ellipse(16, 17, 10, 12, "i")
    a.shade("i", "W", "F", 2)
    a.outline("k")
    return a


def pic_soup():
    a = card()
    a.poly([(4, 15), (28, 15), (23, 27), (9, 27)], "C")
    a.shade("C", "R", None, 1)
    a.ellipse(16, 15, 12, 3.5, "Y")
    a.set(12, 15, "Q"); a.set(19, 14, "Q"); a.set(16, 16, "F")
    a.outline("k")
    for x in (11, 16, 21):
        a.set(x, 9, "a"); a.set(x + 1, 8, "a"); a.set(x, 7, "a")
    return a


def pic_spicy():
    """A red chili."""
    a = card()
    a.poly([(6, 10), (12, 7), (20, 12), (26, 24), (24, 27), (15, 19)], "C")
    a.shade("C", "R", "m", 1)
    a.rect(5, 6, 8, 10, "Q"); a.rect(3, 4, 5, 6, "G")
    a.outline("k")
    for x, y in ((24, 6), (28, 10), (20, 4)):
        a.set(x, y, "Y"); a.set(x + 1, y - 1, "Y")
    return a


def pic_hungry():
    """A tummy that rumbles."""
    a = card()
    a.ellipse(16, 17, 11, 11, "s")
    a.shade("s", "S", None, 1)
    a.ellipse(16, 18, 1.5, 1.5, "S")
    a.outline("k")
    for y in (8, 16, 24):
        a.line(1, y - 1, 3, y + 1, "A"); a.line(29, y - 1, 31, y + 1, "A")
    return a


def pic_drink():
    a = pic_water()
    a.line(19, 1, 16, 14, "C"); a.line(20, 1, 17, 14, "C")
    return a


def pic_tasty():
    """Yummy: a happy face licking its lips."""
    a = card()
    face(a)
    a.rect(10, 13, 13, 13, "k"); a.rect(19, 13, 22, 13, "k")
    a.line(10, 19, 13, 22, "k"); a.line(13, 22, 19, 22, "k"); a.line(19, 22, 22, 19, "k")
    a.rect(18, 22, 20, 24, "f")
    return a


def pic_like():
    """I like it: a big heart."""
    return pic_heart()


def pic_head():
    a = card()
    face(a)
    a.ellipse(16, 8, 12, 6, "h")
    a.shade("h", "H", "u", 1)
    for x in (11, 21):
        a.rect(x, 15, x, 17, "k")
    a.rect(14, 21, 18, 21, "k")
    a.outline("k")
    a.line(26, 3, 30, 1, "Y"); a.line(27, 6, 31, 6, "Y")
    return a


def pic_face():
    a = card()
    face(a)
    for x in (11, 21):
        a.rect(x - 1, 13, x + 1, 15, "k"); a.set(x, 13, "F")
    a.rect(15, 17, 16, 18, "S")
    a.line(12, 21, 15, 23, "k"); a.line(15, 23, 17, 23, "k"); a.line(17, 23, 20, 21, "k")
    a.rect(8, 19, 9, 19, "m"); a.rect(23, 19, 24, 19, "m")
    return a


def hand(flip=False):
    """An open hand, fingers up, thumb out to the side."""
    h = Art(16, 30)
    h.ellipse(8, 20, 6, 6.5, "s")
    for x, top in ((3, 8), (6, 5), (9, 4), (12, 7)):
        h.rect(x, top, x + 1, 18, "s")
        h.set(x, top - 1, "s") if False else None
    h.poly([(1, 19), (0, 13), (2, 12), (4, 18)], "s")
    h.rect(5, 26, 11, 29, "s")
    h.shade("s", "S", None, 1)
    h.outline("k")
    return h.mirror() if flip else h


def pic_hands():
    a = card()
    a.paste(hand(), 1, 1)
    a.paste(hand(True), 15, 1)
    return a


def pic_feet():
    a = card()
    for ox in (2, 16):
        f = Art(32)
        f.ellipse(8, 18, 5, 9, "s")
        for i, x in enumerate((4, 6, 8, 10, 12)):
            f.ellipse(x, 8 - (1 if i == 0 else 0), 1.3, 1.5, "s")
        f.shade("s", "S", None, 1)
        f.outline("k")
        a.paste(f, ox, 0)
    return a


def pic_soap():
    a = card()
    a.ellipse(16, 20, 12, 7, "f")
    a.shade("f", "M", "F", 2)
    a.outline("k")
    for x, y, r in ((9, 9, 3), (17, 6, 2.5), (24, 10, 2)):
        a.ellipse(x, y, r, r, "c"); a.set(int(x - 1), int(y - 1), "F")
    return a


def pic_wash():
    a = pic_hands()
    for x, y in ((5, 3), (14, 2), (25, 4), (29, 26), (2, 28)):
        a.ellipse(x, y, 2, 2, "c"); a.set(x, y - 1, "F")
    return a


def pic_towel():
    a = card()
    a.rect(4, 6, 27, 27, "f")
    a.rect(4, 21, 27, 23, "F")
    a.shade("f", "M", "F", 1)
    a.rect(4, 4, 27, 5, "A")
    a.outline("k")
    return a


def pic_bubbles():
    a = card()
    for x, y, r in ((10, 20, 7), (22, 12, 6), (22, 25, 4), (8, 7, 3)):
        a.ellipse(x, y, r, r, "c")
        a.ellipse(x, y, r - 1.5, r - 1.5, ".")
        a.set(int(x - r / 2), int(y - r / 2), "F")
    a.outline("b")
    return a


def pic_clean():
    a = card()
    face(a)
    a.rect(10, 13, 13, 13, "k"); a.set(9, 14, "k"); a.set(14, 14, "k")
    a.rect(19, 13, 22, 13, "k"); a.set(18, 14, "k"); a.set(23, 14, "k")
    a.line(11, 20, 14, 22, "k"); a.line(14, 22, 18, 22, "k"); a.line(18, 22, 21, 20, "k")
    for x, y in ((3, 4), (27, 5), (28, 26), (4, 26)):
        a.set(x, y, "y"); a.set(x + 1, y, "Y"); a.set(x - 1, y, "Y"); a.set(x, y + 1, "Y"); a.set(x, y - 1, "Y")
    return a


def pic_dirty():
    a = card()
    face(a)
    for x in (11, 21):
        a.rect(x, 13, x, 15, "k")
    a.rect(13, 21, 19, 21, "k")
    for x, y, r in ((9, 9, 2.5), (22, 20, 3), (12, 23, 2), (24, 10, 1.6)):
        a.ellipse(x, y, r, r, "O")
    return a


def pic_bed():
    a = card()
    a.rect(3, 12, 6, 28, "o"); a.rect(26, 18, 28, 28, "o")
    a.rect(5, 19, 27, 24, "b"); a.rect(5, 16, 12, 19, "F")
    a.shade("b", "B", "c", 1)
    a.outline("k")
    return a


def pic_lamp():
    a = card()
    l = lamp()
    a.paste(l, 0, 0)
    for x0, y0, x1, y1 in ((3, 4, 6, 6), (26, 4, 29, 6), (2, 12, 5, 12), (27, 12, 30, 12)):
        a.line(x0, y0, x1, y1, "Y")
    return a


def pic_im_fine():
    """I'm fine: a big open smile."""
    a = card()
    face(a)
    for x in (11, 21):
        a.rect(x, 12, x, 15, "k")
    a.rect(10, 19, 22, 19, "k"); a.rect(11, 20, 21, 21, "C"); a.rect(12, 22, 20, 22, "k")
    a.set(10, 20, "k"); a.set(22, 20, "k"); a.set(11, 22, "k"); a.set(21, 22, "k")
    a.rect(7, 17, 8, 17, "m"); a.rect(24, 17, 25, 17, "m")
    return a


def pic_how_are_you():
    a = card()
    face(a)
    for x in (11, 21):
        a.rect(x, 13, x, 15, "k")
    a.line(12, 20, 15, 22, "k"); a.line(15, 22, 17, 22, "k"); a.line(17, 22, 20, 20, "k")
    a.rect(24, 1, 30, 9, "F"); a.outline("k")
    a.set(27, 3, "n"); a.set(28, 4, "n"); a.set(27, 5, "n"); a.set(27, 7, "n")
    return a


def pic_good_night():
    a = card()
    m = Art(32)
    m.ellipse(15, 17, 11, 11, "y")
    m.ellipse(20, 13, 9, 9, ".")
    m.shade("y", "Y", None, 1)
    m.outline("k")
    a.paste(m, 0, 0)
    for x, y in ((24, 20), (27, 24)):
        a.line(x, y, x + 3, y, "n"); a.line(x + 3, y, x, y + 3, "n"); a.line(x, y + 3, x + 3, y + 3, "n")
    return a


# Rewards (Q2-Q4)
def item_bowl():
    a = card()
    a.poly([(4, 14), (28, 14), (23, 26), (9, 26)], "f")
    a.shade("f", "M", "F", 1)
    a.ellipse(16, 14, 12, 3, "i")
    a.rect(15, 18, 16, 21, "y"); a.rect(14, 19, 17, 20, "y")
    a.outline("k")
    return a


def item_bubble_toy():
    a = card()
    a.line(6, 28, 15, 15, "o"); a.line(7, 28, 16, 15, "o")
    a.ellipse(20, 10, 7, 7, "n"); a.ellipse(20, 10, 5, 5, "c")
    a.outline("k")
    for x, y in ((28, 22), (25, 27), (8, 6)):
        a.ellipse(x, y, 2, 2, "c"); a.set(x - 1, y - 1, "F")
    return a


def item_badge():
    a = card()
    a.poly([(9, 2), (15, 2), (16, 12), (12, 12)], "b")
    a.poly([(17, 2), (23, 2), (20, 12), (16, 12)], "C")
    a.ellipse(16, 20, 9, 9, "y")
    a.shade("y", "Y", "F", 2)
    a.rect(15, 15, 16, 25, "Y"); a.rect(11, 19, 20, 20, "Y")
    a.outline("k")
    return a


def item_outfit():
    a = card()
    a.poly([(10, 4), (22, 4), (29, 10), (25, 15), (23, 13), (23, 28), (9, 28), (9, 13), (7, 15), (3, 10)], "t")
    a.shade("t", "T", "v", 1)
    a.ellipse(16, 15, 2, 2, "y")
    a.outline("k")
    return a


for name, art in (
    ("pic_rice", pic_rice()), ("pic_bread", pic_bread()), ("pic_fruit", pic_fruit()),
    ("pic_water", pic_water()), ("pic_milk", pic_milk()), ("pic_egg", pic_egg()),
    ("pic_soup", pic_soup()), ("pic_spicy", pic_spicy()), ("pic_hungry", pic_hungry()),
    ("pic_drink", pic_drink()), ("pic_tasty", pic_tasty()), ("pic_like", pic_like()),
    ("pic_head", pic_head()), ("pic_face", pic_face()), ("pic_hands", pic_hands()),
    ("pic_feet", pic_feet()), ("pic_soap", pic_soap()), ("pic_wash", pic_wash()),
    ("pic_towel", pic_towel()), ("pic_bubbles", pic_bubbles()), ("pic_clean", pic_clean()),
    ("pic_dirty", pic_dirty()), ("pic_bed", pic_bed()), ("pic_lamp", pic_lamp()),
    ("pic_im_fine", pic_im_fine()), ("pic_how_are_you", pic_how_are_you()),
    ("pic_good_night", pic_good_night()),
    ("pic_mother", portrait("mom", "c")), ("pic_father", portrait("dad", "c")),
    ("pic_grandma", portrait("grandma", "l")), ("pic_grandpa", portrait("grandpa", "l")),
    ("pic_family", pic_house()),
    ("item_bowl", item_bowl()), ("item_bubble_toy", item_bubble_toy()),
    ("item_badge", item_badge()), ("item_outfit", item_outfit()),
):
    sprite(name, art)


def bubble():
    """A soap bubble that floats up in the bath (Q3)."""
    a = Art(10, 10)
    a.ellipse(5, 5, 4.5, 4.5, "c")
    a.ellipse(5, 5, 3, 3, ".")
    a.set(3, 3, "F"); a.set(3, 4, "F")
    return a


def note():
    """A music note while Ekqo hums (Q4)."""
    a = Art(10, 12)
    a.rect(6, 1, 7, 8, "k"); a.rect(6, 1, 9, 2, "k")
    a.ellipse(4.5, 9, 3, 2.2, "k")
    return a


sprite("bubble", bubble())
sprite("note", note())


def main():
    lines = [
        "# Ekqo pixel art (original), made by tools/pixelart/generate.py. One palette, then sprites",
        "# drawn with one palette letter per pixel; \".\" is transparent. Tiles are 32x32; other",
        "# sprites can be any size. PixelArt.cs turns each sprite into a texture at start-up.",
        "# Running generate.py again replaces this file. Preview: python3 tools/pixelart/preview.py",
        "",
        "palette",
    ]
    lines += [f"{k} {v}" for k, v, _ in PALETTE]
    lines.append("end")
    for name, art in SPRITES.items():
        lines += ["", f"sprite {name}"] + art.rows() + ["end"]
    with open(OUT, "w", encoding="utf-8") as f:
        f.write("\n".join(lines) + "\n")
    print(f"wrote {len(SPRITES)} sprites to {os.path.normpath(OUT)}")


if __name__ == "__main__":
    main()
