"""Z180 Studio icon: dark tile, a PLCC chip labelled Z180, and the SC126's eight LEDs (a byte) below.

    python tools/make_icon.py src/Z180.Studio/Z180Studio.ico
"""
import sys
from PIL import Image, ImageDraw, ImageFont

S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)

# background tile
d.rounded_rectangle((40, 40, S - 40, S - 40), radius=190, fill=(27, 31, 38, 255), outline=(232, 163, 61, 255), width=34)

# PLCC chip: square body with pins on four sides
x0, y0, x1, y1 = 232, 150, 792, 690
pin = (176, 182, 192, 255)
for i in range(6):
    p = 200 + i * 72
    d.rectangle((x0 - 56, y0 + p - 170, x0, y0 + p - 140), fill=pin)
    d.rectangle((x1, y0 + p - 170, x1 + 56, y0 + p - 140), fill=pin)
    d.rectangle((x0 + p - 170, y0 - 56, x0 + p - 140, y0), fill=pin)
    d.rectangle((x0 + p - 170, y1, x0 + p - 140, y1 + 56), fill=pin)
d.rounded_rectangle((x0, y0, x1, y1), radius=36, fill=(12, 13, 16, 255))
d.polygon([(x0, y0 + 90), (x0 + 90, y0), (x0, y0)], fill=(27, 31, 38, 255))   # bevelled corner

try:
    font = ImageFont.truetype(r"C:\Windows\Fonts\segoeuib.ttf", 210)
except OSError:
    font = ImageFont.load_default()
text = "Z180"
box = d.textbbox((0, 0), text, font=font)
w, h = box[2] - box[0], box[3] - box[1]
d.text(((S - w) / 2 - box[0], (y0 + y1) / 2 - h / 2 - box[1]), text, font=font, fill=(255, 176, 64, 255))

# eight LEDs: 10110010 (port 0Dh)
leds = 0b10110010
on, off = (76, 217, 100, 255), (30, 51, 36, 255)
r = 34
for bit in range(8):
    x = 512 + (bit - 3.5) * 92
    y = 820
    lit = (leds >> (7 - bit)) & 1
    if lit:
        d.ellipse((x - r - 12, y - r - 12, x + r + 12, y + r + 12), fill=(76, 217, 100, 70))
    d.ellipse((x - r, y - r, x + r, y + r), fill=on if lit else off)

out = sys.argv[1]
img.save(out, sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
img.resize((256, 256), Image.LANCZOS).save(out.replace(".ico", "_preview.png"))
print("saved", out)
