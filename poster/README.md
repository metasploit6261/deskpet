# 易拉宝源文件（80×180 cm）

> 本版按参考稿 `一个AI硬件搭档_易拉宝_Clawd正版素材版.pdf` 的结构重建为 HTML 源文件，
> 并在右上角加入**东南大学校徽 + 醒目短句**（AI 在忙？看一眼就知道）。
> 队名沿用参考稿的 `SEU_Token_Guard`；文案结构与参考稿一致。

这个目录就是"能重排文字、能嵌字体"的**源文件**，不是 PDF 导出物。

## 文件

| 文件 | 作用 |
|---|---|
| **`poster.html`** | **设计源文件**（HTML + 内联 CSS，尺寸/配色/文案都在里面）|
| `img/` | 用到的图片（`char_*.png` 是固件动画的单帧放大版，`seu-emblem.png` 是东南大学校徽）|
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

## 校徽来源

`img/seu-emblem.png` 取自**东南大学官网**校标介绍页的原始 PNG（578×578，透明底）：
<https://www.seu.edu.cn/_upload/article/images/99/67/fecb6e794dc3afe3442ad7e1ef8b/b5e2b5d5-a230-462a-b22b-dff07dfd3875.png>

官网声明：校标不得任意修改，不得用于与学校无关的用途。本图仅原样放置（未改色/变形/重绘），用于校内赛事海报。
对外发布前建议按赛事要求确认校徽使用规范。