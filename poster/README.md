# 易拉宝源文件（80×180 cm）

这个目录就是"能重排文字、能嵌字体"的**源文件**，不是 PDF 导出物。

## 文件

| 文件 | 作用 |
|---|---|
| **`poster.html`** | **设计源文件**（HTML + 内联 CSS，尺寸/配色/文案都在里面）|
| `img/` | 用到的图片（`char_*.png` 是固件动画的单帧放大版）|
| `poster.pdf` | 浏览器导出的成品（806×1806 mm，矢量文字、字体已嵌入）|
| `poster_preview.png` | 整页预览图（看排版用）|
| `render.ps1` | 一键重新导出 PDF |

## 怎么改

直接改 `poster.html` 里的文字即可——**文字始终是文本**，不存在 PDF 里"拆不开"的问题。

- 标题/副标题/卡片文案：搜对应中文即可
- 尺寸与出血：顶部 `@page { size: 806mm 1806mm; margin: 0; }`
  （成品 800×1800 + 每边 3 mm 出血）
- 安全区：`.page` 的 padding = 50 mm；底部 70 mm（易拉宝底座遮挡）
- 配色：`#0E1420` 底色 / `#D97757` 强调色 / `#C9D5E3` 正文

## 怎么重新导出 PDF

**方法一（推荐，命令行）**

```powershell
powershell -ExecutionPolicy Bypass -File poster\render.ps1
```

**方法二（手动）**

1. 用 **Edge / Chrome** 打开 `poster.html`
2. `Ctrl+P` → 目标「另存为 PDF」
3. 边距：**无**；勾选「背景图形」；缩放 100%；纸张选自定义 806×1806 mm
4. 保存

## 用 ChatGPT 改设计

把 **`poster.html` + `docs/project-brief.md` + `img/` 里的图片**发给它，让它只返回修改后的 HTML。
不要让它返回 PDF——PDF 里文字是字形碎片，改不动。

## 当前字体

`Microsoft YaHei`（系统自带）。导出时浏览器会**子集嵌入**（实测 PDF 中有 4 个
`MicrosoftYaHei` 字体子集）。换电脑/换字体时请检查 PDF 里字体是否仍为嵌入状态。
