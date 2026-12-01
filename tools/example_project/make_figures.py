"""Draws the two figures of the example project's water heater (the Acme AquaLine
AL-50, an invented product), so FigureLens has something to read in the example.

    python tools\\example_project\\make_figures.py     (needs Pillow)

Writes figure-1.png (front view, parts 1-5) and figure-2.png (underside, parts
6-10) next to example-project.json; ExampleProject.WriteDocx puts them in the
Word document. Only reference numbers, no words, so one drawing serves every
language. The numbers must match the texts f1d and f2d in example-project.json.

Drawn at three times the size and scaled down, which smooths the lines; then
reduced to a few colours, which keeps each file small. Same input, same file.
"""
import os
from PIL import Image, ImageDraw, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(os.path.dirname(HERE))
OUT = os.path.join(REPO, "src", "Supervertaler.Trados", "Resources", "example-project")

S = 3  # drawing scale
INK = (20, 20, 20)
WHITE = (255, 255, 255)
BLUE = (196, 220, 244)
RED = (246, 204, 198)
FONT = os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Fonts", "arial.ttf")


class Canvas:
    def __init__(self, w, h):
        self.w, self.h = w, h
        self.img = Image.new("RGB", (w * S, h * S), WHITE)
        self.d = ImageDraw.Draw(self.img)
        self.font = ImageFont.truetype(FONT, 22 * S)

    def p(self, *xy):
        return [v * S for v in xy]

    def rect(self, x0, y0, x1, y1, width=2, fill=None, radius=0):
        self.d.rounded_rectangle(self.p(x0, y0, x1, y1), radius=radius * S, outline=INK, width=width * S, fill=fill)

    def circle(self, cx, cy, r, width=2, fill=None):
        self.d.ellipse(self.p(cx - r, cy - r, cx + r, cy + r), outline=INK, width=width * S, fill=fill)

    def line(self, x0, y0, x1, y1, width=2):
        self.d.line(self.p(x0, y0, x1, y1), fill=INK, width=width * S)

    def arc(self, cx, cy, r, start, end, width=2):
        self.d.arc(self.p(cx - r, cy - r, cx + r, cy + r), start, end, fill=INK, width=width * S)

    def label(self, number, tx, ty, *targets):
        """The reference number at (tx, ty), with a thin leader line to each target."""
        text = str(number)
        box = self.d.textbbox((0, 0), text, font=self.font)
        tw, th = (box[2] - box[0]) / S, (box[3] - box[1]) / S
        self.d.text(((tx - tw / 2) * S - box[0], (ty - th / 2) * S - box[1]), text, fill=INK, font=self.font)
        for (x, y) in targets:
            # Start the leader just outside the number, on the side facing the target.
            dx, dy = x - tx, y - ty
            n = max((dx * dx + dy * dy) ** 0.5, 1)
            gap = max(tw, th) / 2 + 6
            self.line(tx + dx / n * gap, ty + dy / n * gap, x, y, width=1)
            self.d.ellipse(self.p(x - 2.5, y - 2.5, x + 2.5, y + 2.5), fill=INK)

    def save(self, name):
        small = self.img.resize((self.w, self.h), Image.LANCZOS)
        small = small.quantize(colors=16, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE)
        path = os.path.join(OUT, name)
        small.save(path, optimize=True)
        print(path, os.path.getsize(path), "bytes")


def figure_1():
    """Front view: cover 1, display 2, temperature dial 3, ON/OFF button 4, + and - buttons 5."""
    c = Canvas(560, 640)
    # Pipe stubs and cable below the body (not numbered here; Figure 2 shows them).
    for x in (225, 335):
        c.rect(x - 14, 530, x + 14, 590, fill=WHITE)
        c.rect(x - 20, 584, x + 20, 600, fill=WHITE)
    c.line(280, 530, 280, 575, width=4)
    # The body: the cover (1).
    c.rect(160, 80, 400, 540, width=3, fill=WHITE, radius=24)
    c.rect(172, 92, 388, 528, width=1, radius=16)
    # Display (2).
    c.rect(205, 135, 355, 205, width=3, fill=WHITE, radius=6)
    c.rect(215, 145, 345, 195, width=1)
    for i in range(3):  # three blank digit cells, no figures in them
        x = 232 + i * 34
        c.rect(x, 155, x + 24, 185, width=1)
    # Temperature dial (3), with its ticks and pointer.
    c.circle(280, 320, 62, width=3, fill=WHITE)
    c.circle(280, 320, 48, width=1)
    import math
    for k in range(11):
        a = math.radians(135 + k * 27)
        c.line(280 + 68 * math.cos(a), 320 + 68 * math.sin(a), 280 + 76 * math.cos(a), 320 + 76 * math.sin(a), width=2)
    a = math.radians(225)
    c.line(280, 320, 280 + 40 * math.cos(a), 320 + 40 * math.sin(a), width=4)
    # ON/OFF button (4): the power symbol.
    c.circle(215, 450, 22, width=2, fill=WHITE)
    c.arc(215, 452, 11, -50, 230, width=2)
    c.line(215, 436, 215, 450, width=2)
    # + and - buttons (5).
    c.circle(300, 450, 22, width=2, fill=WHITE)
    c.line(290, 450, 310, 450, width=3)
    c.line(300, 440, 300, 460, width=3)
    c.circle(355, 450, 22, width=2, fill=WHITE)
    c.line(345, 450, 365, 450, width=3)
    # Reference numbers.
    c.label(1, 480, 110, (392, 130))
    c.label(2, 80, 170, (205, 170))
    c.label(3, 80, 320, (219, 320))
    c.label(4, 80, 450, (193, 450))
    c.label(5, 480, 450, (377, 450), (318, 432))
    c.save("figure-1.png")


def figure_2():
    """Underside: cold water inlet 6, hot water outlet 7, inlet filter 8, cable entry 9, wall bracket 10."""
    c = Canvas(640, 440)
    # The wall at the back, hatched.
    c.line(60, 100, 580, 100, width=3)
    for x in range(70, 580, 18):
        c.line(x, 100, x + 14, 84, width=1)
    # Wall bracket (10) between the wall and the appliance.
    c.rect(140, 100, 500, 122, width=2, fill=WHITE)
    # The underside of the appliance.
    c.rect(100, 122, 540, 340, width=3, fill=WHITE, radius=14)
    # Cold water inlet (6), with the inlet filter (8) inside it.
    c.circle(210, 235, 42, width=3, fill=BLUE)
    c.circle(210, 235, 28, width=2, fill=WHITE)
    for k in range(-24, 25, 8):  # the filter's mesh, clipped to its circle
        h = (28 * 28 - k * k) ** 0.5 - 2
        c.line(210 + k, 235 - h, 210 + k, 235 + h, width=1)
        c.line(210 - h, 235 + k, 210 + h, 235 + k, width=1)
    # Hot water outlet (7).
    c.circle(430, 235, 42, width=3, fill=RED)
    c.circle(430, 235, 28, width=2, fill=WHITE)
    # Cable entry for the mains (9): a grommet with the cable in it.
    c.circle(320, 285, 16, width=2, fill=WHITE)
    c.circle(320, 285, 7, width=2, fill=INK)
    # Reference numbers.
    c.label(6, 110, 400, (180, 266))
    c.label(7, 530, 400, (460, 266))
    c.label(8, 60, 190, (196, 223))
    c.label(9, 320, 400, (320, 301))
    c.label(10, 600, 60, (480, 108))
    c.save("figure-2.png")


if __name__ == "__main__":
    figure_1()
    figure_2()
