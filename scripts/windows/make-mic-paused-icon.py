#!/usr/bin/env python3
"""系統匣「麥克風暫停中」的圖示（R116.6、design-windows §11.70）：跟 app 圖示同樣青瓷綠的圓角方塊，上面白色斜線的麥克風。

每個尺寸各自放大 8 倍畫再縮小，小尺寸的線條才不會糊。需要 Pillow：
    python3 scripts/windows/make-mic-paused-icon.py
"""
from pathlib import Path

from PIL import Image, ImageDraw

CELADON = (0x2D, 0x6A, 0x5D, 255)
WHITE = (255, 255, 255, 255)
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
INSET = 0.08
OUT = Path(__file__).resolve().parents[2] / "windows/src/Shiyin.App/Assets/MicPaused.ico"


def draw(size: int) -> Image.Image:
    scale = 8
    s = size * scale
    im = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    # 跟 app 圖示一樣四周留一點邊
    inset, box = s * INSET, s * (1 - 2 * INSET)
    d.rounded_rectangle([inset, inset, s - inset, s - inset], radius=box * 0.22, fill=CELADON)

    def p(x: float, y: float) -> tuple[float, float]:
        return (inset + x * box, inset + y * box)

    w = 0.075 * box  # 線的粗細
    # 麥克風本體：膠囊
    d.rounded_rectangle([*p(0.38, 0.15), *p(0.62, 0.53)], radius=0.12 * box, fill=WHITE)
    # 托架：下半圓弧
    d.arc([*p(0.27, 0.28), *p(0.73, 0.68)], start=0, end=180, fill=WHITE, width=round(w))
    # 立桿、底座
    d.line([p(0.5, 0.68), p(0.5, 0.79)], fill=WHITE, width=round(w))
    d.line([p(0.37, 0.80), p(0.63, 0.80)], fill=WHITE, width=round(w))
    # 斜線：先用底色畫粗一點把麥克風切開，再畫白線
    a, b = p(0.21, 0.19), p(0.79, 0.81)
    d.line([a, b], fill=CELADON, width=round(w * 2.4))
    d.line([a, b], fill=WHITE, width=round(w * 1.1))
    return im.resize((size, size), Image.LANCZOS)


images = [draw(n) for n in SIZES]
images[-1].save(OUT, format="ICO", sizes=[(n, n) for n in SIZES], append_images=images[:-1])
print(OUT)
