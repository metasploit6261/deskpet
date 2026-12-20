#!/usr/bin/env python
# -*- coding: utf-8 -*-
"""
把 reference/physics-clawd-pet 的 Clawd 动画 GIF 转成 WPF 桌宠用的帧序列。

输出：
  desktop-wpf/assets/clawd/clips.json
  desktop-wpf/assets/clawd/<name>/frame_000.png ...

统一处理：
  - 带米色背景/地面线的 GIF（look/jump/tumble/zap）→ 抠成透明底
  - 所有动画裁到 240x168，角色（橘色身体）的包围盒底边中点对齐到 (120,168)
  - 缩放以“角色宽度中位数 = 144px”为准，同时不超过画布（避免道具被裁）

用法（仓库根目录）：
  python scripts/make_desktop_clips.py
"""
import json
import os
import statistics
from PIL import Image, ImageSequence

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "reference", "physics-clawd-pet", "skins", "clawd")
OUT = os.path.join(ROOT, "desktop-wpf", "assets", "clawd")

CANVAS_W, CANVAS_H = 240, 168
ANCHOR_X, ANCHOR_Y = 120, 168
TARGET_CHAR_W = 144.0

# 这些动画在源 GIF 里整体位移很大（摆动/翻滚），如果按总范围缩放，角色会被缩得很小。
# 改为“逐帧按角色自身锚点对齐 + 固定缩放”，角色始终保持 144px 宽。
#   mode: "bottom" = 角色包围盒底边中点；"center" = 角色包围盒中心
PER_FRAME = {
    "dangle": ("bottom", ANCHOR_X, ANCHOR_Y),
    "tumble": ("center", CANVAS_W // 2, CANVAS_H // 2),
}

# 名字 -> 源文件
SOURCES = {
    "look": os.path.join(SRC, "gif", "clawd-look.gif"),
    "jump": os.path.join(SRC, "gif", "clawd-jump.gif"),
    "dangle": os.path.join(SRC, "gif", "clawd-dangle.gif"),
    "tumble": os.path.join(SRC, "gif", "clawd-tumble.gif"),
    "parachute": os.path.join(SRC, "gif", "clawd-parachute.gif"),
    "umbrella": os.path.join(SRC, "gif", "clawd-umbrella.gif"),
    "sleep": os.path.join(SRC, "gif", "clawd-sleep.gif"),
    "zap": os.path.join(SRC, "gif", "clawd-zap.gif"),
    "ghost": os.path.join(SRC, "clips", "ghost.gif"),
    # 官方 clawd-on-desk 的“敲电脑”（代码窗口 + 键盘），来自 vendor（不入 git）
    "typing": os.path.join(ROOT, "vendor", "clawd-gif", "clawd-typing.gif"),
}

# 更高的画布（借用窗口头顶空间，避免为了装下道具而把角色缩小）
CLIP_CANVAS_H = {
    "typing": 208,
}


def orange_bbox(rgba):
    """寻找角色身体（橘色）的包围盒。"""
    px = rgba.load()
    w, h = rgba.size
    x0 = y0 = 10 ** 9
    x1 = y1 = -1
    for y in range(h):
        for x in range(w):
            r, g, b, a = px[x, y]
            if a and abs(r - 215) < 40 and abs(g - 119) < 40 and abs(b - 87) < 45:
                if x < x0: x0 = x
                if y < y0: y0 = y
                if x > x1: x1 = x
                if y > y1: y1 = y
    return None if x1 < 0 else (x0, y0, x1 + 1, y1 + 1)


def content_bbox(rgba):
    """非透明像素的包围盒。"""
    return rgba.getbbox()


def key_background(rgba):
    """把米色背景和地面线（低饱和浅色）抠成透明。"""
    px = rgba.load()
    w, h = rgba.size
    for y in range(h):
        for x in range(w):
            r, g, b, a = px[x, y]
            if not a:
                continue
            lo, hi = min(r, g, b), max(r, g, b)
            if hi - lo < 32 and lo > 185:
                px[x, y] = (0, 0, 0, 0)
    return rgba


def remove_cursor(rgba):
    """去掉演示录屏里带进来的鼠标指针（白色箭头 + 深灰描边）。

    只处理尺寸像指针的白色连通块（面积>=50、高>=10、宽>=5），
    再把该块外扩 3px 内的中性色（白/灰/黑）清掉，保留橘色身体和蓝色 Zzz。
    """
    px = rgba.load()
    w, h = rgba.size
    mask = [False] * (w * h)
    for y in range(h):
        for x in range(w):
            r, g, b, a = px[x, y]
            if a and r > 225 and g > 225 and b > 225:
                mask[y * w + x] = True

    seen = [False] * (w * h)
    for i in range(w * h):
        if not mask[i] or seen[i]:
            continue
        stack = [i]
        seen[i] = True
        n = 0
        minx = miny = 10 ** 9
        maxx = maxy = -1
        while stack:
            k = stack.pop()
            y, x = divmod(k, w)
            n += 1
            if x < minx: minx = x
            if x > maxx: maxx = x
            if y < miny: miny = y
            if y > maxy: maxy = y
            for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                nx, ny = x + dx, y + dy
                if 0 <= nx < w and 0 <= ny < h:
                    j = ny * w + nx
                    if mask[j] and not seen[j]:
                        seen[j] = True
                        stack.append(j)
        bw = maxx - minx + 1
        bh = maxy - miny + 1
        if n >= 50 and bh >= 10 and bw >= 5:
            for yy in range(max(0, miny - 3), min(h, maxy + 4)):
                for xx in range(max(0, minx - 3), min(w, maxx + 4)):
                    r, g, b, a = px[xx, yy]
                    if not a:
                        continue
                    if max(r, g, b) - min(r, g, b) < 60:
                        px[xx, yy] = (0, 0, 0, 0)


def load_frames(path):
    """返回 [(rgba_frame, delay_ms)], transparent。"""
    im = Image.open(path)
    transparent = "transparency" in im.info
    frames = []
    for frame in ImageSequence.Iterator(im):
        delay = frame.info.get("duration")
        if delay is None:
            delay = im.info.get("duration", 50)
        rgba = frame.convert("RGBA")
        frames.append([rgba, int(delay or 50)])
    return frames, transparent


def main():
    if not os.path.isdir(SRC):
        raise SystemExit("找不到参考素材目录: " + SRC)

    os.makedirs(OUT, exist_ok=True)
    manifest = {"canvas": [CANVAS_W, CANVAS_H], "anchor": [ANCHOR_X, ANCHOR_Y], "clips": {}}

    for name, path in SOURCES.items():
        if not os.path.exists(path):
            print("跳过（不存在）:", path)
            continue
        frames, transparent = load_frames(path)
        if not transparent:
            for f in frames:
                key_background(f[0])
        for f in frames:
            remove_cursor(f[0])

        char_boxes = []
        char_heights = []
        union = None
        for rgba, _ in frames:
            cb = orange_bbox(rgba) if name != "ghost" else None
            if cb:
                char_boxes.append(cb[2] - cb[0])
                char_heights.append(cb[3] - cb[1])
            bb = content_bbox(rgba)
            if bb:
                if union is None:
                    union = list(bb)
                else:
                    union[0] = min(union[0], bb[0]); union[1] = min(union[1], bb[1])
                    union[2] = max(union[2], bb[2]); union[3] = max(union[3], bb[3])
        if union is None:
            print("跳过（全透明）:", name)
            continue

        uw, uh = union[2] - union[0], union[3] - union[1]
        canvas_h = CLIP_CANVAS_H.get(name, CANVAS_H)
        per_frame_mode = PER_FRAME.get(name)     # None 或 (mode, target_x, target_y)
        target_x = target_y = None
        if per_frame_mode is not None:
            _, target_x, target_y = per_frame_mode
            median_char_w = statistics.median(char_boxes) if char_boxes else 144.0
            median_char_h = statistics.median(char_heights) if char_heights else 90.0
            scale = min(TARGET_CHAR_W / median_char_w, 160.0 / median_char_h)
            ax = ay = 0.0    # 每帧单独算
        elif name == "ghost":
            # 幽灵没有橘色身体：按内容整体适配画布
            scale = min(CANVAS_W / uw, canvas_h / uh)
            ax, ay = (union[0] + union[2]) / 2.0, union[3]
        else:
            median_char_w = statistics.median(char_boxes) if char_boxes else 144.0
            scale = min(TARGET_CHAR_W / median_char_w, CANVAS_W / uw, canvas_h / uh)
            # 用橘色身体整体的包围盒做锚点
            ox = oy = 10 ** 9
            ox2 = oy2 = -1
            for rgba, _ in frames:
                cb = orange_bbox(rgba)
                if cb:
                    ox = min(ox, cb[0]); oy = min(oy, cb[1]); ox2 = max(ox2, cb[2]); oy2 = max(oy2, cb[3])
            if ox2 < 0:
                ax, ay = (union[0] + union[2]) / 2.0, union[3]
            else:
                ax, ay = (ox + ox2) / 2.0, oy2

        clip_dir = os.path.join(OUT, name)
        os.makedirs(clip_dir, exist_ok=True)
        for f in os.listdir(clip_dir):
            if f.endswith(".png"):
                os.remove(os.path.join(clip_dir, f))

        delays = []
        last_ax, last_ay = ax, ay
        for i, (rgba, delay) in enumerate(frames):
            if per_frame_mode is not None:
                cb = orange_bbox(rgba)
                if cb:
                    if per_frame_mode[0] == "bottom":
                        ax, ay = (cb[0] + cb[2]) / 2.0, cb[3]
                    else:
                        ax, ay = (cb[0] + cb[2]) / 2.0, (cb[1] + cb[3]) / 2.0
                else:
                    ax, ay = last_ax, last_ay
                last_ax, last_ay = ax, ay

            sw = max(1, int(round(rgba.width * scale)))
            sh = max(1, int(round(rgba.height * scale)))
            scaled = rgba.resize((sw, sh), Image.LANCZOS)
            canvas = Image.new("RGBA", (CANVAS_W, canvas_h), (0, 0, 0, 0))
            if per_frame_mode is not None:
                left = int(round(target_x - ax * scale))
                top = int(round(target_y - ay * scale))
            else:
                left = int(round(ANCHOR_X - ax * scale))
                top = int(round(canvas_h - ay * scale))
            canvas.alpha_composite(scaled, (max(0, left), max(0, top)),
                                   (max(0, -left), max(0, -top)))
            canvas.save(os.path.join(clip_dir, "frame_%03d.png" % i), optimize=True)
            delays.append(int(delay))

        manifest["clips"][name] = {
            "dir": name + "/", "frames": len(frames), "delays": delays,
            "source": os.path.relpath(path, ROOT).replace("\\", "/"),
            "scale": round(scale, 4), "h": canvas_h,
        }
        print("%-10s %3d 帧  scale=%.3f  union=%dx%d" % (name, len(frames), scale, uw, uh))

    with open(os.path.join(OUT, "clips.json"), "w", encoding="utf-8") as f:
        json.dump(manifest, f, ensure_ascii=False, indent=1)
    print("已写:", os.path.join(OUT, "clips.json"))


if __name__ == "__main__":
    main()
