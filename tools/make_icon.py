"""Draws the app icon: a white feather (quill) on a bold red tile, in the same flat style as the other D.Orlo apps.
Needs Pillow."""
import math, os
from PIL import Image, ImageDraw, ImageFilter

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
S = 1024
TOP, BOTTOM = (248, 72, 80), (178, 16, 34)   # bold red, lighter top-left to deeper bottom-right


def tile():
    grad = Image.new("RGB", (S, S))
    px = grad.load()
    for y in range(S):
        for x in range(S):
            t = (x + y) / (2 * S)
            px[x, y] = tuple(int(TOP[i] + (BOTTOM[i] - TOP[i]) * t) for i in range(3))
    mask = Image.new("L", (S, S), 0)
    ImageDraw.Draw(mask).rounded_rectangle((40, 40, S - 40, S - 40), radius=220, fill=255)
    out = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    out.paste(grad, (0, 0), mask)
    return out


def bez(p0, p1, p2, t):
    a = (1 - t) ** 2; b = 2 * (1 - t) * t; c = t * t
    return (a * p0[0] + b * p1[0] + c * p2[0], a * p0[1] + b * p1[1] + c * p2[1])


def feather_mask():
    m = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(m)
    # spine: a gentle curve from the quill tip (bottom-left) to the top (top-right)
    p0, p1, p2 = (245, 845), (400, 470), (815, 175)
    n = 200
    spine = [bez(p0, p1, p2, i / n) for i in range(n + 1)]

    def normal(i):
        a = spine[max(0, i - 1)]; b = spine[min(n, i + 1)]
        dx, dy = b[0] - a[0], b[1] - a[1]; l = math.hypot(dx, dy)
        return (-dy / l, dx / l)

    start = int(n * 0.24)   # the vane starts above the bare quill
    left, right = [], []
    for i in range(start, n + 1):
        t = (i - start) / (n - start)
        w = math.sin(math.pi * min(1, t ** 0.75)) * 165 * (1 - 0.15 * t)
        nx, ny = normal(i)
        x, y = spine[i]
        left.append((x + nx * w * 1.05, y + ny * w * 1.05))
        right.append((x - nx * w * 0.9, y - ny * w * 0.9))
    d.polygon(left + right[::-1], fill=255)
    # quill: bare shaft down to a point
    d.line(spine[: start + 4], fill=255, width=38, joint="curve")
    d.ellipse((p0[0] - 19, p0[1] - 19, p0[0] + 19, p0[1] + 19), fill=255)

    # notches cut into the vane edges, angled toward the tip, so it reads as a feather
    for pts, fracs in ((left, (0.30, 0.55)), (right, (0.42, 0.68))):
        for f in fracs:
            k = int(f * (len(pts) - 1))
            ex, ey = pts[k]
            sx, sy = spine[start + k]
            ux, uy = ex - sx, ey - sy
            tip = (sx + ux * 0.35, sy + uy * 0.35)
            j = min(len(pts) - 1, k + 12)
            d.polygon([(ex + ux * 0.2, ey + uy * 0.2), tip, pts[j]], fill=0)

    # the spine shows through the vane as a thin gap line
    d.line(spine[start + 6: n - 14], fill=0, width=14, joint="curve")
    return m


def draw():
    img = tile()
    m = feather_mask()
    shadow = Image.new("RGBA", (S, S), (90, 0, 10, 0))
    shadow.putalpha(m.point(lambda a: int(a * 0.35)).filter(ImageFilter.GaussianBlur(18)))
    img.alpha_composite(shadow, (10, 16))
    white = Image.new("RGBA", (S, S), (255, 255, 255, 0))
    white.putalpha(m)
    img.alpha_composite(white)
    return img


img = draw()
assets = os.path.join(ROOT, "src", "Assets")
os.makedirs(assets, exist_ok=True)
os.makedirs(os.path.join(ROOT, "docs", "images"), exist_ok=True)
img.resize((256, 256), Image.LANCZOS).save(os.path.join(assets, "app.png"))
img.resize((256, 256), Image.LANCZOS).save(os.path.join(ROOT, "docs", "images", "icon.png"))
img.save(os.path.join(assets, "app.ico"), sizes=[(s, s) for s in (16, 20, 24, 32, 40, 48, 64, 128, 256)])
print("icon written")
