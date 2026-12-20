# SEU_Token_Guard 桌面桌宠（WPF / C#）

与 `firmware/`（ESP32 硬件桌宠）配套的 **Windows 桌面版桌宠**：一个透明、置顶的 WPF 窗口，
用颜色、呼吸、光晕、嘴和眼睛表达情绪；情绪来自真实 CPU / 内存占用以及 AI 额度 / agent 进度数据源。

## 来源

本目录内容从原仓库复制：

- 原仓库（Gitee）：<https://gitee.com/xuchanganseu/seu-token-guard-code-library.git>
- 作者：xuchanganseu
- 文件：`SEU_Token_Guard.cs`（936 行）

放到 GitHub 的 `deskpet` 仓库里，是为了让后续开发（含 AI 辅助）能直接访问。

## 结构

只有一个源文件：

| 文件 | 内容 |
|---|---|
| `SEU_Token_Guard.cs` | 全部逻辑：`DeskPetWindow` 窗口、`Mood` 枚举、绘制与交互 |

命名空间：`DeskPet`。文件头部注释：

```
// The pet window: a transparent, always-on-top WPF window.
// Body language (colour, breathing, glow, mouth, eyes) reflects mood, which is
// derived from real CPU / memory plus an AI-quota / agent-progress feed.
// The numeric panel is hidden by default and toggled with a single click.
```

## 与硬件版的关系

- **硬件版**：`firmware/` + `host/` + `dsh-plugin/`，ESP32-S3 小屏、BLE、cute Clawd 像素动画
- **桌面版**：本目录，Windows WPF 透明窗，矢量绘制（椭圆/路径/线条）
- 两者共享同一套情绪词：`Sleepy / Energetic / Content / Tired / Anxious`

## 已知问题（待处理）

1. **没有工程文件**：目录里只有 `.cs`，没有 `.csproj` / `.sln`，也没有资源文件。
   直接用 Visual Studio 打开无法编译，需要先建一个 WPF 项目（.NET 6/7/8）把该文件加进去。
2. **已修一处**：原文件第 36–37 行重复声明了 `const double PetSize = 260;`（C# 不允许），
   复制时删掉了不带注释的那行（保留带注释的版本）。这是本目录与 Gitee 原版唯一的差异。
3. 其余逻辑（数据源、托盘、快捷键等）尚未在本仓库内验证。

## 后续开发建议

- 补齐 `SEU_Token_Guard.csproj`（`OutputType=WinExe`、`UseWPF=true`、`TargetFramework=net8.0-windows`）
- 统一数据源：可参考 `host/nus_client.py` 的状态采集逻辑（DSH 插件 / ChatGPT 日志 / I/O 兜底）
- 在 README 里补一张桌面版运行截图
