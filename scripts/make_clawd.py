"""【历史脚本】把官方 Clawd 逐帧图转成固件可用的像素表。

非最终流程（最终固件动画由 scripts/make_clawd_states.py 生成）；
源图目录用环境变量 CLAWD_FRAMES_DIR 指定，默认 vendor/clawd-frames。

关键：源图一个美术像素 = 10x10 真实像素，原生分辨率是 120x80。
之前误判成 12x8 把细节丢光了，这里从 120x80 用 2:1 盒式降采样到 60x40。
"""

import glob
import os

from PIL import Image

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.environ.get("CLAWD_FRAMES_DIR", os.path.join(ROOT, "vendor", "clawd-frames"))
OUT_H = os.path.join(ROOT, "firmware", "src", "pet_clawd.h")
OUT_PNG = os.path.join(ROOT, "scripts", "_clawd_preview.png")

NATIVE_BLOCK = 10          # 每个美术像素 10x10
NATIVE_W, NATIVE_H = 120, 80
OUT_W, OUT_H_ = 72, 48     # 显示网格（约等于 12 格 × 6 倍的观感）

CORAL = (217, 119, 87)
INK = (26, 26, 26)


def classify(rgb, a):
    if a < 40:
        return 0
    r, g, b = rgb
    dc = (r - CORAL[0]) ** 2 + (g - CORAL[1]) ** 2 + (b - CORAL[2]) ** 2
    di = (r - INK[0]) ** 2 + (g - INK[1]) ** 2 + (b - INK[2]) ** 2
    return 1 if dc <= di else 2


def to_grid(path):
    im = Image.open(path).convert("RGBA")
    bb = im.getchannel("A").getbbox()
    c = im.crop(bb)

    # 第一步：落到原生 120x80（取每个 10x10 块的中心像素，避开抗锯齿边缘）
    native = []
    for gy in range(NATIVE_H):
        for gx in range(NATIVE_W):
            x = min(c.width - 1, gx * NATIVE_BLOCK + NATIVE_BLOCK // 2)
            y = min(c.height - 1, gy * NATIVE_BLOCK + NATIVE_BLOCK // 2)
            r, g, b, a = c.getpixel((x, y))
            native.append(classify((r, g, b), a))

    # 第二步：按目标网格做多数表决（不透明的优先，眼睛最高优先）
    out = []
    for oy in range(OUT_H_):
        sy0 = oy * NATIVE_H // OUT_H_
        sy1 = max(sy0 + 1, (oy + 1) * NATIVE_H // OUT_H_)
        for ox in range(OUT_W):
            sx0 = ox * NATIVE_W // OUT_W
            sx1 = max(sx0 + 1, (ox + 1) * NATIVE_W // OUT_W)
            votes = [native[sy * NATIVE_W + sx]
                     for sy in range(sy0, sy1) for sx in range(sx0, sx1)]
            if 2 in votes:
                out.append(2)
            elif 1 in votes:
                out.append(1)
            else:
                out.append(0)
    return out


files = sorted(glob.glob(os.path.join(SRC, "*.png")))
frames = [to_grid(f) for f in files]

with open(OUT_H, "w", encoding="utf-8", newline="\n") as fp:
    fp.write("// 自动生成：scripts/make_clawd.py（不要手改）\n")
    fp.write("// 官方 Clawd 形象：原生 120x80，转成 60x40 网格；0=透明 1=身体 2=眼睛\n")
    fp.write("#pragma once\n#include <stdint.h>\n\n")
    fp.write(f"#define CLAWD_W {OUT_W}\n#define CLAWD_H {OUT_H_}\n")
    fp.write(f"#define CLAWD_FRAME_COUNT {len(frames)}\n\n")
    fp.write("static const uint8_t clawd_frames[CLAWD_FRAME_COUNT][CLAWD_W * CLAWD_H] = {\n")
    for i, g in enumerate(frames):
        rows = []
        for y in range(OUT_H_):
            rows.append(",".join(str(v) for v in g[y * OUT_W:(y + 1) * OUT_W]))
        fp.write("    {   // frame %d\n" % i)
        for r in rows:
            fp.write(f"        {r},\n")
        fp.write("    },\n")
    fp.write("};\n")

print(f"头文件: {OUT_H}  ({os.path.getsize(OUT_H)/1024:.1f} KB, {len(frames)} 帧, {OUT_W}x{OUT_H_})")

# 预览图（放大 6 倍带编号）
from PIL import ImageDraw
S, cols = 6, 7
cw, ch = OUT_W * S + 10, OUT_H_ * S + 22
rows_n = (len(frames) + cols - 1) // cols
sheet = Image.new("RGB", (cols * cw, rows_n * ch), (18, 18, 18))
d = ImageDraw.Draw(sheet)
for i, g in enumerate(frames):
    ox = (i % cols) * cw + 5
    oy = (i // cols) * ch + 18
    d.text((ox, oy - 13), str(i), fill=(230, 220, 120))
    for y in range(OUT_H_):
        for x in range(OUT_W):
            v = g[y * OUT_W + x]
            if v:
                col = CORAL if v == 1 else INK
                d.rectangle([ox + x * S, oy + y * S, ox + x * S + S - 1, oy + y * S + S - 1], fill=col)
sheet.save(OUT_PNG)
print("预览:", OUT_PNG, sheet.size)
