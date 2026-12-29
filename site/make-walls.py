#!/usr/bin/env python3
# 官網的桌布（docs/website.md §29.1）：聲音的波紋，一層一層的緞面，亮在稜線、暗在摺裡。全部是算出來的，沒有用別人的圖。
# 每一張有兩份：白天的，和黑主題用的晚上（-night，同一個種子、同一片波紋，只留稜線上的光）。
# 需要 numpy、Pillow，轉 AVIF 用 macOS 的 sips。改了配色、種子才要跑：python3 site/make-walls.py，連同 site/public/images/home 一起 commit
import pathlib, subprocess, tempfile
import numpy as np
from PIL import Image

OUT = pathlib.Path(__file__).parent / 'public/images/home'
W, H = 2720, 1700
# 第一個顏色是天空：白天不能太淡、晚上不能全黑，不然會跟網頁的白底、黑底黏在一起，看不出是一塊
GOLD = ['#F8E7CC', '#F7E0BB', '#F3D3A1', '#ECBE7D', '#E2AD77', '#D4987E', '#BD8B8F', '#9F829B']
PEARL = ['#E6E0D9', '#E3DBD2', '#DED4C8', '#D9CBBB', '#D2C2AF', '#C8B7A8', '#B9A8A3', '#A5999F']
# 晚上：配色、稜線的光的顏色、光的 [底、加上朝光的那一面]
GOLD_NIGHT = (['#17110D', '#1B130E', '#281B11', '#432C17', '#66421F', '#734A2B', '#5C3A3C', '#3D2A35'], '#F7C27A', (.12, .56))
PEARL_NIGHT = (['#1A1A1C', '#1D1D1E', '#252423', '#33302E', '#423D3A', '#4C4543', '#433E40', '#323034'], '#D8CDC2', (.07, .36))
# 檔名：配色、晚上的配色、種子、幾層、AVIF 的 [寬, 品質, 檔名後面加的]
WALLS = {
    'gold-1': (GOLD, GOLD_NIGHT, 5, 6, [(2400, 82, ''), (1200, 82, '-1200')]),
    'gold-2': (GOLD, GOLD_NIGHT, 42, 7, [(1600, 80, '')]),
    'gold-3': (GOLD, GOLD_NIGHT, 31, 6, [(1600, 80, '')]),
    'pearl': (PEARL, PEARL_NIGHT, 23, 6, [(1600, 80, '')]),
}
TINT = np.array([.62, .42, .34])  # 影子是暖的，不是灰的
WARM = np.array([.92, 1.08, 1.34])  # 晚上的光越弱越橘，不會發綠


def rgb(c):
    return np.array([int(c[i:i + 2], 16) / 255 for i in (1, 3, 5)])


def wall(palette, seed, layers, night=None):
    rng = np.random.default_rng(seed)
    colors = np.array([rgb(c) for c in palette])

    def ramp(t):
        t = np.clip(t, 0, 1) * (len(colors) - 1)
        i = np.minimum(t.astype(int), len(colors) - 2)
        f = (t - i)[..., None]
        f = f * f * (3 - 2 * f)
        return colors[i] * (1 - f) + colors[i + 1] * f

    x = np.linspace(0, 1, W)[None, :].repeat(H, 0)
    y = np.linspace(0, 1, H)[:, None].repeat(W, 1)
    img = ramp(y * .22)
    for k in range(layers):
        p = k / (layers - 1)
        a1, a2, a3 = rng.uniform(.5, 1), rng.uniform(.3, .8), rng.uniform(.1, .35)
        f1, f2, f3 = rng.uniform(.45, .85), rng.uniform(1.0, 1.6), rng.uniform(2.0, 2.8)
        q1, q2, q3 = rng.uniform(0, 6.28, 3)
        waves = a1 * np.sin(6.28 * f1 * x + q1) + .5 * a2 * np.sin(6.28 * f2 * x + q2) + .35 * a3 * np.sin(6.28 * f3 * x + q3)
        crest = .20 + .78 * p ** 1.08 + (.13 + .06 * np.sin(p * 3.1)) * waves - .07 * (x - .5)
        below = np.clip(y - crest, 0, 9)   # 稜線下面的距離
        above = np.clip(crest - y, 0, 9)
        slope = np.gradient(crest, axis=1) * W   # 朝左上的面亮
        light = np.clip(.5 - slope * 1.15, 0, 1) if night is None else .5 - .5 * np.tanh(slope * 1.9)
        body = ramp(.12 + .74 * p + np.clip(below, 0, 1) * (.75 - .25 * p))
        edge = np.clip((y - crest) * H / 1.6 + .5, 0, 1)[..., None]
        if night is not None:
            color, (low, more) = night
            glow = np.exp(-below / (.045 + .06 * light))[..., None]
            lit = body + (rgb(color) - body) * np.clip(glow * (low + more * light[..., None]), 0, 1) ** WARM
            lit = lit * (1 - .55 * (1 - light[..., None]) * np.exp(-below / .24)[..., None])
            img = img * (1 - np.exp(-above / (.030 + .05 * p))[..., None] * (y < crest)[..., None] * (.50 + .10 * p))
            img = img * (1 - edge) + lit * edge
            continue
        glow = np.exp(-below / (.05 + .05 * light))[..., None]
        lit = body + (1 - body) * glow * (.30 + .50 * light[..., None])
        dark = .20 * (1 - light[..., None]) * np.exp(-below / .22)[..., None]
        lit = lit * (1 - dark) + lit * TINT * dark
        # 投在後面那一層的影子
        shade = np.exp(-above / (.030 + .05 * p))[..., None] * (y < crest)[..., None] * (.20 + .10 * p)
        img = img * (1 - shade) + img * TINT * shade
        img = img * (1 - edge) + lit * edge
    # 一點點雜訊，漸層才不會一階一階
    return Image.fromarray((np.clip(img + rng.normal(0, .0045, (H, W, 1)), 0, 1) * 255 + .5).astype('uint8'))


def sips(source, target, kind, quality, width):
    subprocess.run(['sips', '-s', 'format', kind, '-s', 'formatOptions', str(quality), '--resampleWidth', str(width),
                    str(source), '--out', str(target)], check=True, stdout=subprocess.DEVNULL)


if __name__ == '__main__':
    OUT.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as folder:
        for name, (day, (dark, *light), seed, layers, sizes) in WALLS.items():
            for which, picture in ((name, wall(day, seed, layers)), (f'{name}-night', wall(dark, seed, layers, light))):
                source = pathlib.Path(folder) / f'{which}.png'
                picture.save(source)
                for width, quality, suffix in sizes:
                    sips(source, OUT / f'{which}{suffix}.avif', 'avif', quality, width)
                sips(source, OUT / f'{which}.jpg', 'jpeg', 72, 1600)
                print(which)
