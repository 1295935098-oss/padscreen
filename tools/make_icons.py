from PIL import Image, ImageDraw, ImageFilter
import os

OUT = os.path.join(os.path.dirname(__file__), "..", "src", "PadScreen.Windows", "Assets")
WEB = os.path.join(os.path.dirname(__file__), "..", "src", "PadScreen.Windows", "web")
os.makedirs(OUT, exist_ok=True)

S = 1024
img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
d = ImageDraw.Draw(img)

# rounded dark tile
tile = Image.new("RGBA", (S, S), (0, 0, 0, 0))
td = ImageDraw.Draw(tile)
td.rounded_rectangle([0, 0, S - 1, S - 1], radius=224, fill=(9, 14, 28, 255))
# vertical subtle gradient overlay
grad = Image.new("RGBA", (S, S), (0, 0, 0, 0))
gd = ImageDraw.Draw(grad)
for y in range(S):
    t = y / S
    r = int(9 + 10 * t)
    g = int(14 + 14 * t)
    b = int(28 + 26 * t)
    gd.line([(0, y), (S, y)], fill=(r, g, b, 255))
mask = Image.new("L", (S, S), 0)
ImageDraw.Draw(mask).rounded_rectangle([0, 0, S - 1, S - 1], radius=224, fill=255)
tile = Image.composite(grad, tile, mask)
img = tile
d = ImageDraw.Draw(img)

# ambient glows
glow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
gdr = ImageDraw.Draw(glow)
gdr.ellipse([-220, -260, 600, 520], fill=(34, 211, 238, 90))
gdr.ellipse([480, 520, 1240, 1240], fill=(167, 139, 250, 94))
glow = glow.filter(ImageFilter.GaussianBlur(120))
img.alpha_composite(glow)
d = ImageDraw.Draw(img)

# tablet shadow
shadow = Image.new("RGBA", (S, S), (0, 0, 0, 0))
sd = ImageDraw.Draw(shadow)
sd.rounded_rectangle([202, 132, 842, 916], radius=96, fill=(0, 0, 0, 170))
shadow = shadow.filter(ImageFilter.GaussianBlur(48))
img.alpha_composite(shadow)
d = ImageDraw.Draw(img)

# tablet body
d.rounded_rectangle([190, 118, 834, 906], radius=92, fill=(5, 10, 22, 255),
                    outline=(80, 101, 135, 255), width=6)

# screen area with diagonal gradient
sx0, sy0, sx1, sy1 = 226, 158, 798, 812
screen = Image.new("RGBA", (sx1 - sx0, sy1 - sy0), (0, 0, 0, 0))
sd = ImageDraw.Draw(screen)
w, h = screen.size
for y in range(h):
    for_x = 0
    for x in range(0, w, 4):
        t = (x / w * 0.62 + y / h * 0.38)
        r = int(34 + (167 - 34) * t)
        g = int(211 + (139 - 211) * t)
        b = int(238 + (250 - 238) * t)
        sd.rectangle([x, y, min(w, x + 4), y + 1], fill=(r, g, b, 255))
smask = Image.new("L", screen.size, 0)
ImageDraw.Draw(smask).rounded_rectangle([0, 0, w - 1, h - 1], radius=42, fill=255)
screen.putalpha(smask)
img.alpha_composite(screen, (sx0, sy0))
d = ImageDraw.Draw(img)

# dark UI inside the screen
# top window bar
d.rounded_rectangle([266, 202, 758, 268], radius=20, fill=(7, 16, 34, 210))
d.ellipse([292, 224, 314, 246], fill=(251, 113, 133, 255))
d.ellipse([328, 224, 350, 246], fill=(251, 191, 36, 255))
d.ellipse([364, 224, 386, 246], fill=(52, 211, 153, 255))
# white-ish window blocks
d.rounded_rectangle([266, 302, 560, 334], radius=10, fill=(255, 255, 255, 215))
d.rounded_rectangle([266, 358, 700, 378], radius=8, fill=(255, 255, 255, 110))
d.rounded_rectangle([266, 398, 620, 418], radius=8, fill=(255, 255, 255, 80))
# accent card
d.rounded_rectangle([266, 468, 758, 700], radius=24, fill=(6, 14, 30, 165))
d.rounded_rectangle([296, 502, 500, 530], radius=8, fill=(34, 211, 238, 230))
d.rounded_rectangle([296, 552, 650, 572], radius=7, fill=(255, 255, 255, 90))
d.rounded_rectangle([296, 592, 590, 612], radius=7, fill=(255, 255, 255, 60))
# cursor arrow
d.polygon([(600, 610), (600, 720), (640, 684), (668, 744), (700, 728), (672, 668), (724, 662)],
          fill=(255, 255, 255, 245), outline=(6, 14, 30, 255))

# camera dot + home indicator
d.ellipse([498, 842, 526, 870], fill=(148, 163, 184, 220))
d.rounded_rectangle([452, 884, 572, 894], radius=5, fill=(148, 163, 184, 180))

# save
img.save(os.path.join(OUT, "padscreen-1024.png"))
img.resize((512, 512), Image.LANCZOS).save(os.path.join(WEB, "icon-512.png"))
img.resize((180, 180), Image.LANCZOS).save(os.path.join(WEB, "icon-180.png"))
img.save(os.path.join(OUT, "padscreen.ico"), sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
print("icons written")
