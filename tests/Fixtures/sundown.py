"""Generate a 12 second seamless animated test pattern from geometry only."""
from math import cos, sin, tau
from random import Random
from PIL import Image, ImageDraw


def frame_source():
    w, h = 1920, 1080
    horizon = 684
    rng = Random(23)
    sky = Image.new("RGB", (w, h))
    d = ImageDraw.Draw(sky)
    stops = [(0, (37, 39, 93)), (205, (114, 76, 151)), (425, (240, 115, 124)),
             (640, (255, 195, 110)), (horizon, (255, 211, 130)),
             (horizon+1, (232, 123, 123)), (824, (128, 83, 142)), (h, (40, 41, 98))]
    for (a, c1), (b, c2) in zip(stops, stops[1:]):
        for y in range(a, b):
            c = tuple(round(u+(v-u)*(y-a)/(b-a)) for u, v in zip(c1, c2))
            d.line((0, y, w, y), fill=c)
    for i in range(250):
        x, y = rng.randrange(w), rng.randrange(330)
        r = rng.choice([1, 1, 1, 2])
        d.ellipse((x-r, y-r, x+r, y+r), rng.choice(["#dcafd1", "#ecc5b5", "#a38aba"]))
    for i in range(100):
        x, y = rng.randrange(-300, w), rng.randrange(375, 655)
        d.rounded_rectangle((x, y, x+rng.randrange(100, 440), y+rng.randrange(2, 10)), 3, "#ffb284")
    d.ellipse((902, 224, 1382, 704), "#ffe49b")
    d.ellipse((917, 239, 1367, 689), "#fff0bc")

    def ridge(colour, pts):
        path = []
        for (x0, y0), (x1, y1) in zip(pts, pts[1:]):
            for x in range(x0, x1, 4):
                y = y0+(y1-y0)*(x-x0)/(x1-x0)
                path.append((x, y+sin(x/19)*5+sin(x/65)*11+rng.uniform(-2, 2)))
        d.polygon([(0, horizon), *path, (w, horizon)], colour)

    ridge("#d57685", [(0, 390), (270, 460), (470, 302), (750, 566), (865, 482),
                      (1125, 616), (1450, 444), (1580, 531), (1840, 316), (1928, 360)])
    ridge("#96598a", [(0, 330), (260, 484), (445, 436), (700, 604), (930, 595),
                      (1170, 681), (1490, 564), (1590, 580), (1770, 424), (1928, 380)])
    ridge("#5e437b", [(0, 440), (260, 513), (465, 590), (860, 639), (1090, 695),
                      (1300, 650), (1550, 616), (1730, 538), (1928, 482)])
    for side in (-1, 1):
        for j in range(135):
            x = rng.randrange(440)
            y = int(563+x*.28)
            size = int(rng.randrange(12, 118)*(1-x/480))
            x = x if side < 0 else w-x
            d.polygon([(x-size*.22, y), (x, y-size), (x+size*.22, y)], "#352b5e")
            d.line((x, y-15, x, horizon), "#352b5e", width=10)
    d.line((0, horizon, w, horizon), "#ffba97", width=4)
    sparkle = [(rng.uniform(-1, 1), rng.uniform(0, 1), rng.uniform(0, tau),
                rng.randint(8, 75), rng.randint(1, 3)) for _ in range(425)]
    waves = [(rng.randrange(w), rng.randrange(horizon+4, h), rng.uniform(0, tau),
              rng.randint(15, 140), rng.randint(1, 3)) for _ in range(365)]
    for frame in range(12*24):
        t = frame*tau/(12*24)
        out = sky.copy()
        painter = ImageDraw.Draw(out)
        for x, y, phase, length, speed in waves:
            x += 38*cos(phase+t*speed)
            painter.line((x, y, x+length*(.6+.4*sin(phase+t)), y),
                         "#ffbc8f" if y < 753 else "#9c6997" if y < 862 else "#65507f", width=3)
        for x, y, phase, length, speed in sparkle:
            x = 1142+x*(124+y*216) + 35*cos(phase+t*speed)
            y = horizon+4+y*389
            painter.line((x, y, x+length*(.6+.4*sin(phase+t*2)), y),
                         "#ffdf95" if y < 800 else "#e89a88" if y < 914 else "#ae7793", width=3)
        for j in range(7):
            x = (frame*8-58*j+100) % 2304 - 150
            y = 303 + 35*sin(t+j*.6) + 20*j + (28 if j%2 else 0)
            q = 12*sin(9*t+j)
            painter.line((x-30, y+q, x-10, y+q*.5, x, y+6, x+12, y+q*.35, x+26, y+q),
                         "#32234b", width=5, joint="curve")
        # A skiff drifting and rocking against the bright water.
        x, y = 740+73*sin(t), 802+5*cos(3*t)
        painter.polygon([(x-123, y-33), (x, y-26), (x+122, y-39), (x+93, y), (x-90, y)], "#241d46")
        painter.polygon([(x-10, y-255), (x-9, y-46), (x-104, y-49)], "#fff1bd")
        painter.polygon([(x, y-227), (x, y-45), (x+89, y-54)], "#ffa473")
        painter.line((x-5, y-269, x-5, y-12), "#271d45", width=6)
        for j in range(23):
            k = 18*sin(t*4+j*.7)
            painter.line((x-86+j*3+k, y+j*5, x+86-j*3+k, y+j*5),
                         "#503265" if j < 11 else "#624173", width=3)
        yield out.resize((960, 540), Image.Resampling.BILINEAR)
