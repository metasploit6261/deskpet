#!/usr/bin/env python3
"""
【历史脚本】把 PNG 序列帧打包成板子直接能用的二进制资源（非最终流程）。

用法：
    python make_pet_frames.py --src <逐帧PNG根目录>

输入（默认路径，可用 --src 或环境变量 PET_FRAMES_SRC 改）：
    <根目录>/wink/*.png      3 帧
    <根目录>/weak/*.png      5 帧
    <根目录>/smoking/*.png   5 帧

输出：
    firmware/src/pet_frames.bin

二进制格式（小端）：
    "PET1"
    u16 width, u16 height, u16 frame_count
    每帧:  u16 rgb565[width*height]     —— 逐行，左上开始
           u8  alpha_mask[(w*h+7)/8]   —— 1 = 不透明

帧顺序固定为：wink(3) → weak(5) → smoking(5)，固件里按下标引用。
"""

import argparse
import glob
import os
import struct
import sys

from PIL import Image

DEFAULT_SRC = os.environ.get("PET_FRAMES_SRC", r"D:\frames")
GROUPS = [("wink", 3), ("weak", 5), ("smoking", 5)]


def to_rgb565(pixel):
    r, g, b, _ = pixel
    return ((r & 0xF8) << 8) | ((g & 0xFC) << 3) | (b >> 3)


# 素材背景不是透明的，而是"纯黑 + alpha≈255"。
# 所以遮罩的判据不是 alpha，而是"这个像素够不够亮"：
# 够亮 = 角色本体，会把光晕盖住；不够亮 = 背景，让光晕透出来。
BG_LUMA_THRESHOLD = 14


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--src", default=DEFAULT_SRC)
    ap.add_argument("--out", default=os.path.join("..", "firmware", "src", "pet_frames.bin"))
    args = ap.parse_args()

    here = os.path.dirname(os.path.abspath(__file__))
    out_path = args.out if os.path.isabs(args.out) else os.path.join(here, args.out)

    frames = []
    width = height = None

    for name, expect in GROUPS:
        files = sorted(glob.glob(os.path.join(args.src, name, "*.png")))
        if len(files) != expect:
            print(f"!! {name}: 期望 {expect} 帧，实际 {len(files)} 帧", file=sys.stderr)
            return 1
        for f in files:
            im = Image.open(f).convert("RGBA")
            if width is None:
                width, height = im.size
            elif im.size != (width, height):
                print(f"!! {f} 尺寸 {im.size} 与首帧 {(width, height)} 不一致", file=sys.stderr)
                return 1
            frames.append((os.path.basename(f), im))

    rgb_all = []
    mask_all = []
    opaque_ratios = []

    for fname, im in frames:
        px = im.load()
        rgb = [0] * (width * height)
        mask = bytearray((width * height + 7) // 8)
        opaque = 0
        for y in range(height):
            for x in range(width):
                r, g, b, a = px[x, y]
                i = y * width + x
                if max(r, g, b) > BG_LUMA_THRESHOLD:      # 角色像素
                    opaque += 1
                    rgb[i] = to_rgb565((r, g, b, a))
                    mask[i >> 3] |= 0x80 >> (i & 7)
                else:                                      # 背景：置黑 + 遮罩位 0
                    rgb[i] = 0
        rgb_all.append(rgb)
        mask_all.append(mask)
        opaque_ratios.append(opaque / (width * height))

    with open(out_path, "wb") as fp:
        fp.write(b"PET1")
        fp.write(struct.pack("<HHH", width, height, len(frames)))
        for rgb, mask in zip(rgb_all, mask_all):
            fp.write(struct.pack("<%dH" % len(rgb), *rgb))
            fp.write(bytes(mask))

    size = os.path.getsize(out_path)
    print(f"输出: {out_path}")
    print(f"尺寸: {width}x{height}   帧数: {len(frames)}   文件: {size/1024:.1f} KB")
    print(f"不透明比例: 最低 {min(opaque_ratios):.1%}  最高 {max(opaque_ratios):.1%}")
    for (fname, _), ratio in zip(frames, opaque_ratios):
        print(f"  {fname:16s} 不透明 {ratio:5.1%}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
