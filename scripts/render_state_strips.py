"""从固件头文件 pet_states.h 还原 7 个状态的动作预览图（每状态一张，10 帧横排）。

用途：给排版/看素材的人快速浏览"固件里实际是什么样"。
运行：python render_state_strips.py <pet_states.h 路径> <输出目录>
"""

import os
import re
import sys

from PIL import Image, ImageDraw

S = 2  # 放大倍数


def main():
    src = sys.argv[1] if len(sys.argv) > 1 else r"D:\大肥鱼\deskpet\firmware\src\pet_states.h"
    out_dir = sys.argv[2] if len(sys.argv) > 2 else r"D:\大肥鱼\deskpet\scripts\_states_strips"
    os.makedirs(out_dir, exist_ok=True)

    text = open(src, encoding="utf-8").read()
    W = int(re.search(r"#define PST_W (\d+)", text).group(1))
    H = int(re.search(r"#define PST_H (\d+)", text).group(1))
    pal_raw = re.search(r"pst_palette\[PST_PALETTE\] = \{(.*?)\};", text, re.S).group(1)
    palette = [int(v, 16) for v in re.findall(r"0x([0-9A-Fa-f]{4})", pal_raw)]

    def rgb565(v):
        return ((v >> 11) << 3, ((v >> 5) & 0x3F) << 2, (v & 0x1F) << 3)

    body = text.split("pst_data[PST_FRAMES][PST_W * PST_H / 2] = {", 1)[1]
    frames = []
    for chunk in re.split(r"\}\s*,\s*\{", body):
        vals = re.findall(r"^\s*([0-9,]+),?\s*$", chunk, re.M)
        if not vals:
            continue
        data = [int(v) for part in vals for v in part.split(",") if v.strip() != ""]
        if len(data) == W * H // 2:
            frames.append(data)

    states = re.findall(r"static const PstState PST_(\w+) = \{(\d+), (\d+), (\d+)\};", text)
    print(f"解析到 {len(frames)} 帧，{len(states)} 个状态")
    for name, first, count, ms in states:
        first, count = int(first), int(count)
        strip = Image.new("RGB", (W * count * S, H * S), (18, 18, 18))
        for k in range(count):
            buf = frames[first + k]
            for y in range(H):
                for x in range(W):
                    pos = y * W + x
                    byte = buf[pos >> 1]
                    idx = (byte >> 4) if (pos & 1) else (byte & 0x0F)
                    if idx == 0:
                        continue
                    r, g, b = rgb565(palette[idx])
                    d = ImageDraw.Draw(strip)
                    d.rectangle([(k * W + x) * S, y * S, (k * W + x) * S + S - 1, y * S + S - 1],
                                fill=(r, g, b))
        out = os.path.join(out_dir, f"{name.lower()}.png")
        strip.save(out)
        print(f"  {name:9s} {count} 帧 × {ms}ms → {out}")


if __name__ == "__main__":
    main()
