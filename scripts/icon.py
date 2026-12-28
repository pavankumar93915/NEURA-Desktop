# Draws NEURA's own emblem: a twelve-node neural ring on obsidian black with dark-red illumination.
# Needs Pillow (pip install pillow). Writes assets/neura.ico.
import math, os
from PIL import Image, ImageDraw, ImageFilter

N = 1024
C = N / 2
im = Image.new("RGBA", (N, N), (0, 0, 0, 0))
d = ImageDraw.Draw(im)

# Obsidian backing disc and dark-red rim
d.ellipse((20, 20, N - 20, N - 20), fill=(8, 8, 10, 255))
d.ellipse((36, 36, N - 36, N - 36), outline=(140, 18, 30, 255), width=22)
d.ellipse((74, 74, N - 74, N - 74), outline=(58, 12, 18, 255), width=8)

# Soft outer crimson aura
aura = Image.new("RGBA", (N, N), (0, 0, 0, 0))
ad = ImageDraw.Draw(aura)
ad.ellipse((180, 180, N - 180, N - 180), outline=(225, 29, 46, 110), width=42)
im.alpha_composite(aura.filter(ImageFilter.GaussianBlur(40)))

# Neural lattice: 12 nodes on outer ring, each connected to the 5th neighbor ahead (matches Fx.hlsl lattice geometry)
R = 340
nodes = []
for k in range(12):
    a = k * 2 * math.pi / 12 - math.pi / 2
    nodes.append((C + R * math.cos(a), C + R * math.sin(a)))

net = Image.new("RGBA", (N, N), (0, 0, 0, 0))
nd = ImageDraw.Draw(net)
for k in range(12):
    p1 = nodes[k]
    p2 = nodes[(k + 5) % 12]
    nd.line((p1, p2), fill=(195, 24, 42, 230), width=16)

# Inner halo ring and node caps
nd.ellipse((C - R, C - R, C + R, C + R), outline=(120, 16, 26, 220), width=10)
for x, y in nodes:
    nd.ellipse((x - 26, y - 26, x + 26, y + 26), fill=(14, 6, 8, 255), outline=(235, 52, 68, 255), width=10)

im.alpha_composite(net)

# Glowing dark-red neural core
glow = Image.new("RGBA", (N, N), (0, 0, 0, 0))
gd = ImageDraw.Draw(glow)
gd.ellipse((C - 135, C - 135, C + 135, C + 135), fill=(225, 29, 46, 255))
im.alpha_composite(glow.filter(ImageFilter.GaussianBlur(48)))

cd = ImageDraw.Draw(im)
cd.ellipse((C - 82, C - 82, C + 82, C + 82), fill=(28, 6, 10, 255), outline=(245, 65, 80, 255), width=14)
cd.ellipse((C - 34, C - 34, C + 34, C + 34), fill=(255, 220, 224, 255))

assets_dir = os.path.join(os.path.dirname(__file__), "..", "assets")
out = os.path.join(assets_dir, "neura.ico")
sizes = [256, 128, 64, 48, 32, 24, 16]
im.resize((256, 256), Image.LANCZOS).save(out, sizes=[(s, s) for s in sizes])
print("wrote", os.path.abspath(out))
