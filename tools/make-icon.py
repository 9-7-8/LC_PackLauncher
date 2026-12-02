"""python -I tools/make-icon.py  ->  src/PackLauncher/app.ico
Draws the app icon from scratch (no outside art): a black square with a glowing crate and a down arrow."""
import os
from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "src", "PackLauncher", "app.ico")
S = 256
ACCENT = (120, 220, 255, 255)

def draw(size):
    img = Image.new("RGBA", (S, S), (0, 0, 0, 255))
    lines = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(lines)
    w = 14
    # crate
    d.rectangle([48, 116, 208, 216], outline=ACCENT, width=w)
    d.line([48, 150, 208, 150], fill=ACCENT, width=w)
    # arrow into the crate
    d.line([128, 30, 128, 118], fill=ACCENT, width=w + 4)
    d.polygon([(86, 92), (170, 92), (128, 138)], fill=ACCENT)
    glow = lines.filter(ImageFilter.GaussianBlur(10))
    img.alpha_composite(glow)
    img.alpha_composite(glow)
    img.alpha_composite(lines)
    return img.resize((size, size), Image.LANCZOS)

sizes = [16, 24, 32, 48, 64, 128, 256]
big = draw(256)
big.save(OUT, format="ICO", sizes=[(s, s) for s in sizes])
print("wrote", os.path.normpath(OUT))
