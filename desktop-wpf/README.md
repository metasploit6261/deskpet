# SEU_Token_Guard 桌面桌宠（WPF / C#）

与 `firmware/`（ESP32 硬件桌宠）配套的 **Windows 桌面版桌宠**：一个透明、置顶的 WPF 窗口，
用颜色、呼吸、光晕、嘴和眼睛表达情绪；情绪来自真实 CPU / 内存占用以及 AI 额度 / agent 进度数据源。

## 状态（2026-12-20）

| 项 | 状态 |
|---|---|
| 编译（net8.0-windows） | ✅ **已通过**：0 警告 0 错误 |
| 离线渲染预览 | ✅ **已验证**：`SEU_Token_Guard.exe --shot out.png panel` 产出 `preview_panel.png` |
| 实时窗口运行 | ⏳ 未在本机实际运行观察（需桌面会话） |
| PetState 数据源 | ✅ **已接入**：`host/daemon-status.json` + `~/.dsh/deskpet-state.json`（旧 txt 作兜底）|

## 怎么构建

需要 .NET 8 SDK（`dotnet`）。本机已把 SDK 下载解压到 `D:\大肥鱼\.dotnet\sdk`（不改系统 PATH）。

```powershell
$env:DOTNET_ROOT = 'D:\大肥鱼\.dotnet\sdk'
$env:DOTNET_CLI_HOME = 'D:\大肥鱼\.dotnet\cli-home'
$env:NUGET_PACKAGES = 'D:\大肥鱼\.dotnet\nuget'
cd D:\大肥鱼\deskpet\desktop-wpf
& 'D:\大肥鱼\.dotnet\sdk\dotnet.exe' build -c Release
```

> 在受限沙箱中构建时，还需把 `APPDATA` / `LOCALAPPDATA` / `TEMP` / `TMP` 指到工作区（NuGet 与 MSBuild 会用它们）。

## 怎么运行

```powershell
# 实时桌宠窗口
bin\Release\net8.0-windows\SEU_Token_Guard.exe

# 离线渲染一张预览（不显示窗口）
bin\Release\net8.0-windows\SEU_Token_Guard.exe --shot preview_panel.png panel thinking
```

## 目录

| 文件 | 内容 |
|---|---|
| `SEU_Token_Guard.cs` | 全部窗口逻辑（原 Gitee 文件，已修若干编译错误）|
| `DesktopSupport.cs` | 补全缺失的 `SystemMonitor` / `PetState`（最小实现）|
| `Program.cs` | 入口（原文件没有 Main），支持 `--shot` 离线渲染 |
| `SEU_Token_Guard.csproj` | 新写的 WPF 工程文件（`net8.0-windows`）|
| `app.manifest` | 高 DPI 感知 |
| `NuGet.config` | 清空包源（无外部依赖，便于离线构建）|
| `preview_panel.png` | 离线渲染的验证截图 |

## 对原代码的修复记录

原 Gitee 文件本身就有多处编译不通过的问题（复制到本仓库后修复）：

1. 第 36–37 行重复声明 `const double PetSize = 260;` → 删掉重复的一行
2. `PanelX`/`PanelY`/`FullH` 各声明两次 → 保留带 `+ Head` 的版本
3. `double _stretch;` 声明两次 → 保留带注释的版本
4. `SetMouth(double, double)` 只有签名没有函数体 → 补为调用三参版本
5. `if (squiggle > 0.5)` 后面缺语句块（残留的空 if）→ 删除
6. 连续两次 `SetMouth(...)` 重复调用 → 保留三参调用
7. `RenderTo` 里 `double h` 声明两次 → 保留 `FullH : CollapsedH`
8. 两处 `Height = PetSize;` 与 `Height = CollapsedH;` 重复 → 保留 `CollapsedH`
9. 缺少类型 `SystemMonitor`、`PetState` → 新建 `DesktopSupport.cs` 提供最小实现

## 来源

- 原仓库（Gitee）：<https://gitee.com/xuchanganseu/seu-token-guard-code-library.git>
- 作者：xuchanganseu
- 参考实现：`reference/physics-clawd-pet/`（MIT，TypeScript + Tauri，物理交互参考）

## 已知限制

- 桌面版与硬件版**尚未共享数据源**：`PetState` 目前只读一个 `deskpet_state.txt`（key=value），
  需要接入 `host/nus_client.py` 的状态采集逻辑（DSH 插件 / ChatGPT 日志 / I/O 兜底）
- `SystemMonitor` 用 Win32 的 `GetSystemTimes` / `GlobalMemoryStatusEx`（系统级），不是进程级
- 实时窗口只做了编译与离线渲染验证，未做真人交互测试

## 数据源（实时接入）

`PetState` 每次更新按以下优先级读取（各自带新鲜度校验）：

| 优先级 | 文件 | 写入者 | 新鲜阈值 |
|---|---|---|---|
| 1 | `host/daemon-status.json` | `host/nus_client.py` | 8 秒 |
| 2 | `~/.dsh/deskpet-state.json` | DSH 状态桥插件 | 12 秒 |
| 3 | `deskpet_state.txt`（key=value）| 旧格式，兜底 | — |

`host/daemon-status.json` 的定位：从 exe 所在目录向上最多 8 层找 `host/daemon-status.json`，也可用环境变量 `DESKPET_HOST_DIR` 指定。

状态映射：

| 数据源 state | Progress | 情绪 |
|---|---|---|
| `Energetic` / DSH `busy=true` | generating | Energetic（活力）|
| `Tired` | stuck | Tired（疲惫）|
| `Anxious` | error | Anxious（焦虑）|
| `Sleepy` / `Content` / `busy=false` | idle | Content / Sleepy |
| 数据过期 | idle + FileLive=false | 回落到 CPU/内存规则 |

面板新增一行 **Token**：显示自蓝牙连接以来的 token（`12.8万` / `1.2亿` 缩写）。

调试：

```powershell
# 打印一次实时状态读取结果到文本文件
bin\Release\net8.0-windows\SEU_Token_Guard.exe --state out.txt
# 合成数据测试：设置 DESKPET_HOST_DIR 指向含 daemon-status.json 的目录
```

## 运行注意

本机系统只装了 .NET 7 运行时（无 SDK）。要用工作区里的 .NET 8 运行 exe：

```powershell
$env:DOTNET_ROOT = 'D:\大肥鱼\.dotnet\sdk'
bin\Release\net8.0-windows\SEU_Token_Guard.exe
```

或安装 .NET 8 Desktop Runtime。
## 双击运行（自包含发布）

系统只装了 .NET 7 运行时，而项目目标是 net8.0；直接双击 `bin\Release\net8.0-windows\SEU_Token_Guard.exe`
会弹出 **"You must install or update .NET to run this application"**。

解决：使用**自包含发布**版本（把 .NET 8 运行时一起打进去）：

```
desktop-wpf\publish\win-x64\SEU_Token_Guard.exe      ← 双击这个
```

生成方式：

```powershell
& 'D:\大肥鱼\.dotnet\sdk\dotnet.exe' publish -c Release -r win-x64 --self-contained true -o publish\win-x64
```

也已在 `dist\desktop-pet-win-x64.zip`（67MB）打包好，可直接分发。
注意 `publish/` 不在 git 里（.gitignore 已忽略），体积约 160MB（展开后）。