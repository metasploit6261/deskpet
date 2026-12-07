"""把 clawd-*.gif 转成固件可用的动画：16 色 + 4bit 索引。

体积：72x48 ÷ 2 = 1728 B/帧。10 帧/状态 × 7 状态 ≈ 121 KB（Flash 完全够）。
"""

import os
import struct

from PIL import Image, ImageDraw

GIF_DIR = r"D:\大肥鱼\deskpet\vendor\clawd-gif"
OUT_H = r"D:\大肥鱼\deskpet\firmware\src\pet_states.h"
OUT_PNG = r"D:\大肥鱼\deskpet\scripts\_states_preview.png"

W, H = 96, 80             # 画布（比螃蟹本体大，给道具留空间）
CRAB_W = 72               # 统一把所有状态的"螃蟹本体"缩放成 72 像素宽
CRAB_CX, CRAB_CY = 48, 46 # 螃蟹本体中心落在画布的这个位置（偏下，给上方道具留空）
FRAMES_PER_STATE = 10     # 每个状态抽多少帧
PALETTE_SIZE = 16         # 含 1 个透明位

# 状态名 → (gif 文件, 每帧显示毫秒)
STATES = [
    ("idle",     "clawd-idle.gif",      300),
    ("typing",   "clawd-typing.gif",    220),
    ("thinking", "clawd-thinking.gif",  240),
    ("happy",    "clawd-happy.gif",     240),
    ("sleeping", "clawd-sleeping.gif",  300),
    ("annoyed",  "clawd-react-annoyed.gif", 240),
    ("error",    "clawd-error.gif",     240),
]

CORAL_REF = (217, 119, 87)
CORAL_TOL = 70            # 判定"是不是螃蟹本体"的颜色容差


def is_crab(r, g, b, a):
    if a < 100:
        return False
    return (abs(r - CORAL_REF[0]) + abs(g - CORAL_REF[1]) + abs(b - CORAL_REF[2])) < CORAL_TOL * 3


def crab_bbox(frames):
    """只统计珊瑚色像素 → 得到"螃蟹本体"的包围盒（排除键盘/窗口/星星/Zzz）。"""
    x0 = y0 = 10 ** 9
    x1 = y1 = -1
    for f in frames:
        px = f.load()
        for y in range(0, f.height, 2):          # 隔行扫描，够用且快
            for x in range(0, f.width, 2):
                if is_crab(*px[x, y]):
                    x0, y0 = min(x0, x), min(y0, y)
                    x1, y1 = max(x1, x), max(y1, y)
    if x1 < 0:
        return None
    return (x0, y0, x1 + 1, y1 + 1)


def sample_frames(gif_path):
    im = Image.open(gif_path)
    n = getattr(im, "n_frames", 1)
    step = max(1, n // FRAMES_PER_STATE)
    picked, total_ms = [], 0
    for i in range(0, n, step):
        if len(picked) >= FRAMES_PER_STATE:
            break
        im.seek(i)
        total_ms += im.info.get("duration", 60) * step
        picked.append(im.convert("RGBA").copy())
    return picked, (total_ms // max(1, len(picked)))


def union_bbox(frames):
    boxes = [f.getchannel("A").getbbox() for f in frames]
    boxes = [b for b in boxes if b]
    if not boxes:
        return (0, 0, frames[0].width, frames[0].height)
    return (min(b[0] for b in boxes), min(b[1] for b in boxes),
            max(b[2] for b in boxes), max(b[3] for b in boxes))


def to_rgb565(c):
    r, g, b = c
    return ((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3)


# ---------- 1. 收集并归一化所有帧到 WxH（透明背景，保留相对位置） ----------
all_frames = []     # [(state_idx, PIL RGBA WxH)]
state_meta = []

for si, (name, gif, interval) in enumerate(STATES):
    frames, avg_ms = sample_frames(os.path.join(GIF_DIR, gif))
    bb = crab_bbox(frames)                     # 只用螃蟹本体定缩放
    if bb is None:
        bb = union_bbox(frames)
    cw, ch = bb[2] - bb[0], bb[3] - bb[1]
    k = CRAB_W / cw                            # 所有状态同一个"螃蟹到像素"比例
    # 把螃蟹本体中心对齐到画布固定位置
    ox = int(CRAB_CX - (bb[0] + cw / 2) * k)
    oy = int(CRAB_CY - (bb[1] + ch / 2) * k)

    for f in frames:
        scaled = f.resize((max(1, int(f.width * k)), max(1, int(f.height * k))), Image.LANCZOS)
        canvas = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        canvas.paste(scaled, (ox, oy), scaled)
        all_frames.append((si, canvas))

    state_meta.append((name, len(frames), avg_ms))
    print(f"{name:9s} 螃蟹本体 {cw}x{ch}  缩放 {k:.2f}  偏移 ({ox},{oy})  间隔 {avg_ms} ms")

# ---------- 2. 全局 16 色调色板（index 0 留给透明） ----------
montage = Image.new("RGB", (W * len(all_frames), H), (255, 0, 255))
for i, (_, f) in enumerate(all_frames):
    bg = Image.new("RGB", (W, H), (255, 0, 255))
    bg.paste(f, (0, 0), f)
    montage.paste(bg, (i * W, 0))
pal_img = montage.quantize(colors=PALETTE_SIZE - 1, method=Image.MEDIANCUT)
pal_raw = pal_img.getpalette()[: (PALETTE_SIZE - 1) * 3]
palette = [(255, 0, 255)]                       # index 0 = 透明（占位色）
for i in range(PALETTE_SIZE - 1):
    palette.append((pal_raw[i * 3], pal_raw[i * 3 + 1], pal_raw[i * 3 + 2]))

# ---------- 3. 每帧映射到调色板索引 ----------
packed_frames = []
for _, f in all_frames:
    idx = bytearray(W * H // 2)
    px = f.load()
    for y in range(H):
        for x in range(W):
            r, g, b, a = px[x, y]
            v = 0
            if a >= 100:
                best, bd = 1, 1 << 30
                for pi in range(1, PALETTE_SIZE):
                    pr, pg, pb = palette[pi]
                    d = (r - pr) ** 2 + (g - pg) ** 2 + (b - pb) ** 2
                    if d < bd:
                        bd, best = d, pi
                v = best
            pos = y * W + x
            if pos & 1:
                idx[pos >> 1] |= (v & 0x0F) << 4
            else:
                idx[pos >> 1] |= (v & 0x0F)
    packed_frames.append(idx)

# ---------- 4. 写头文件 ----------
with open(OUT_H, "w", encoding="utf-8", newline="\n") as fp:
    fp.write("// 自动生成：scripts/make_clawd_states.py（不要手改）\n")
    fp.write("// 来源 clawd-on-desk 官方 GIF；16 色 + 4bit 打包，index 0 = 透明\n")
    fp.write("#pragma once\n#include <stdint.h>\n\n")
    fp.write(f"#define PST_W {W}\n#define PST_H {H}\n")
    fp.write(f"#define PST_FRAMES {len(packed_frames)}\n")
    fp.write(f"#define PST_PALETTE {PALETTE_SIZE}\n\n")

    fp.write("static const uint16_t pst_palette[PST_PALETTE] = {\n    ")
    fp.write(", ".join("0x%04X" % to_rgb565(c) for c in palette))
    fp.write("\n};\n\n")

    fp.write("struct PstState { uint8_t first; uint8_t count; uint16_t interval_ms; };\n")
    first = 0
    for name, cnt, ms in state_meta:
        fp.write(f"static const PstState PST_{name.upper()} = {{{first}, {cnt}, {ms}}};\n")
        first += cnt
    fp.write("\n")

    fp.write(f"static const uint8_t pst_data[PST_FRAMES][PST_W * PST_H / 2] = {{\n")
    for i, buf in enumerate(packed_frames):
        fp.write(f"  {{ // frame {i}\n")
        row = W // 2
        for y in range(H):
            chunk = buf[y * row:(y + 1) * row]
            fp.write("    " + ",".join(str(b) for b in chunk) + ",\n")
        fp.write("  },\n")
    fp.write("};\n")

size = os.path.getsize(OUT_H)
print(f"\n头文件: {OUT_H}  {size/1024:.0f} KB  ({len(packed_frames)} 帧)")

# ---------- 5. 预览 ----------
S = 4
cols = 5
cw, ch = W * S + 8, H * S + 18
rows = (len(packed_frames) + cols - 1) // cols
sheet = Image.new("RGB", (cols * cw, rows * ch), (18, 18, 18))
d = ImageDraw.Draw(sheet)
for i, buf in enumerate(packed_frames):
    ox = (i % cols) * cw + 4
    oy = (i // cols) * ch + 16
    d.text((ox, oy - 12), f"{i}", fill=(230, 220, 120))
    for y in range(H):
        for x in range(W):
            pos = y * W + x
            byte = buf[pos >> 1]
            v = (byte >> 4) if (pos & 1) else (byte & 0x0F)
            if v:
                r, g, b = palette[v]
                d.rectangle([ox + x * S, oy + y * S, ox + x * S + S - 1, oy + y * S + S - 1], fill=(r, g, b))
sheet.save(OUT_PNG)
print("预览:", OUT_PNG, sheet.size)
