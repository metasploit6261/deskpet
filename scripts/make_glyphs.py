"""把「万」「亿」渲染成 16x16 点阵，生成固件可用的 C 数组。

TFT_eSPI 自带字库没有中文，所以单位字只能自己画。
"""

import os
import sys

from PIL import Image, ImageDraw, ImageFont

SIZE = 16
FONT_CANDIDATES = [
    r"C:\Windows\Fonts\msyh.ttc",
    r"C:\Windows\Fonts\msyhbd.ttc",
    r"C:\Windows\Fonts\simhei.ttf",
    r"C:\Windows\Fonts\simsun.ttc",
]
OUT = r"D:\大肥鱼\deskpet\firmware\src\pet_glyphs.h"
CHARS = {"WAN": "万", "YI": "亿"}


def load_font(size):
    for path in FONT_CANDIDATES:
        if os.path.exists(path):
            try:
                return ImageFont.truetype(path, size)
            except Exception:
                continue
    raise SystemExit("找不到中文字体")


def render(ch, font):
    img = Image.new("L", (SIZE, SIZE), 0)
    d = ImageDraw.Draw(img)
    box = d.textbbox((0, 0), ch, font=font)
    w, h = box[2] - box[0], box[3] - box[1]
    x = (SIZE - w) // 2 - box[0]
    y = (SIZE - h) // 2 - box[1]
    d.text((x, y), ch, font=font, fill=255)

    # 阈值化成 1bpp，再转成 16 行 x 2 字节
    px = img.load()
    rows = []
    for yy in range(SIZE):
        lo = hi = 0
        for xx in range(SIZE):
            if px[xx, yy] >= 110:
                if xx < 8:
                    lo |= 1 << (7 - xx)
                else:
                    hi |= 1 << (15 - xx)
        rows.append(lo)
        rows.append(hi)
    return rows


def main():
    font = load_font(SIZE - 1)
    lines = [
        "// 自动生成：scripts/make_glyphs.py（不要手改）",
        "// 16x16 1bpp 点阵，用于显示中文单位「万」「亿」",
        "#pragma once",
        "#include <stdint.h>",
        "",
        "#define PET_GLYPH_W 16",
        "#define PET_GLYPH_H 16",
        "",
    ]
    for name, ch in CHARS.items():
        rows = render(ch, font)
        lines.append(f"// {ch}")
        lines.append(f"static const uint8_t glyph_{name.lower()}[32] = {{")
        for i in range(0, len(rows), 8):
            chunk = rows[i:i + 8]
            lines.append("  " + ", ".join(f"0x{b:02X}" for b in chunk) + ",")
        lines.append("};")
        lines.append("")

    with open(OUT, "w", encoding="utf-8", newline="\n") as fp:
        fp.write("\n".join(lines))
    print(f"已生成 {OUT}  ({os.path.getsize(OUT)} 字节)")

    # 预览
    prev = Image.new("1", (SIZE * len(CHARS) + 8, SIZE + 8), 0)
    for i, (name, ch) in enumerate(CHARS.items()):
        rows = render(ch, font)
        for yy in range(SIZE):
            for xx in range(SIZE):
                bit = (rows[yy * 2 + (0 if xx < 8 else 1)] >> (7 - (xx % 8))) & 1
                if bit:
                    prev.putpixel((4 + i * SIZE + xx, 4 + yy), 1)
    prev.resize((prev.width * 6, prev.height * 6), Image.NEAREST).save(
        r"D:\大肥鱼\deskpet\scripts\_glyphs_preview.png")
    print("预览: scripts/_glyphs_preview.png")


if __name__ == "__main__":
    main()
