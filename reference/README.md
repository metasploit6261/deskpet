# 参考仓库

## physics-clawd-pet

**上游**：<https://github.com/Ramirez0291/physics-clawd-pet>
**许可**：MIT（Copyright (c) 2026 Rami0291，见 `physics-clawd-pet/LICENSE`）
**版本**：2.7.3
**拷贝日期**：2026-12-20

这是把上游仓库**原样复制**到本仓库的 `reference/physics-clawd-pet/`，用于：

1. 让 AI 辅助开发（ChatGPT 等）能直接读取它的源码与 UI 素材
2. 参考它的物理交互（抓起、抛掷、落地、表情）来丰富我们的桌面桌宠

### 内容

| 目录/文件 | 说明 |
|---|---|
| `src/` | TypeScript 源码（37 个文件）|
| `src-tauri/` | Tauri 桌面壳（48 个文件）|
| `skins/` | 皮肤与 UI 素材（78 个文件，约 60 MB），含 clawd、gemini、codex、miss-claude 等 9 套皮肤 |
| `scripts/` | 皮肤/图标生成脚本 |
| `tests/` | 测试（24 个文件）|
| `index.html` 等 | 演示页面 |

### 与上游的差异

移除了三类与功能无关的文件，其余保持原样：

- `.github/`（上游 CI）
- `.claude/`（上游 Clawd Code 的本地配置）
- `scripts/__pycache__/`（Python 缓存）

### 注意

- 本目录**是参考代码，不是我们要改的工程**。我们的桌面桌宠在 `desktop-wpf/`，硬件版在 `firmware/`。
- 上游皮肤目录较多（clawd 仅 0.4 MB，gemini/miss-claude/codex 各约 17~20 MB）。
- 如需保持仓库精简，后续可以把 `reference/` 移出主仓库，改为只留链接。
