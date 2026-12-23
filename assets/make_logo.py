"""Draws the FeatherCap logo from one geometry: logo.svg, logo.png and feathercap.ico (needs Pillow)."""
import math, os
from PIL import Image, ImageDraw
HERE = os.path.dirname(os.path.abspath(__file__))
TOP, BOTTOM = (124, 92, 255), (30, 160, 240)

def place(x, y, a=math.radians(38), cx=128, cy=128):
    # local axis: y up along the quill, then tilted to the right
    return cx + x * math.cos(a) + y * math.sin(a), cy + x * math.sin(a) - y * math.cos(a)

def shape(local): return [place(*p) for p in local]

def width(t, w): return w * math.sin(math.pi * t ** 0.8) ** 0.75 if 0 < t < 1 else 0

N = 60
vane = shape([(-width(i / N, 44), -58 + 158 * i / N) for i in range(N + 1)] +
             [(width(i / N, 35), -58 + 158 * i / N) for i in range(N, -1, -1)])
quill = shape([(-4.5, -100), (4.5, -100), (4.5, -45), (-4.5, -45)])
cuts = [shape([(-3.5, -62), (3.5, -62), (0.8, 72), (-0.8, 72)]),   # spine
        shape([(-2, -8), (-60, 26), (-60, 12)]),                    # barb splits
        shape([(2, 16), (55, 52), (55, 38)])]

def render(size, ss=8):
    s = size * ss; k = s / 256
    sc = lambda pts: [(x * k, y * k) for x, y in pts]
    grad = Image.new("RGB", (1, 256))
    for y in range(256):
        grad.putpixel((0, y), tuple(round(a + (b - a) * y / 255) for a, b in zip(TOP, BOTTOM)))
    img = grad.resize((s, s), Image.BILINEAR).convert("RGBA")
    m = Image.new("L", (s, s)); ImageDraw.Draw(m).rounded_rectangle((8 * k, 8 * k, 248 * k, 248 * k), 54 * k, fill=255)
    img.putalpha(m)
    f = Image.new("L", (s, s)); d = ImageDraw.Draw(f)
    d.polygon(sc(vane), fill=255)
    for c in cuts: d.polygon(sc(c), fill=0)
    d.polygon(sc(quill), fill=255)
    img.paste(Image.new("RGBA", (s, s), (255, 255, 255, 255)), (0, 0), f)
    return img.resize((size, size), Image.LANCZOS)

def path(pts): return "M" + "L".join(f"{x:.1f} {y:.1f}" for x, y in pts) + "Z"

svg = f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 256 256">
<defs><linearGradient id="g" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="#{'%02x%02x%02x' % TOP}"/><stop offset="1" stop-color="#{'%02x%02x%02x' % BOTTOM}"/></linearGradient>
<mask id="m"><path fill="#fff" d="{path(vane)}"/><path fill="#000" d="{' '.join(path(c) for c in cuts)}"/><path fill="#fff" d="{path(quill)}"/></mask></defs>
<rect x="8" y="8" width="240" height="240" rx="54" fill="url(#g)"/><rect width="256" height="256" fill="#fff" mask="url(#m)"/>
</svg>
'''
open(os.path.join(HERE, "logo.svg"), "w", newline="\n").write(svg)
render(256).save(os.path.join(HERE, "logo.png"))
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
imgs = [render(n) for n in sizes]
imgs[-1].save(os.path.join(HERE, "feathercap.ico"), sizes=[(n, n) for n in sizes], append_images=imgs[:-1])
