# SEU_Token_Guard 桌面桌宠（WPF / C#）

与 `firmware/`（ESP32 硬件桌宠）配套的 **Windows 桌面版桌宠**：一个透明、置顶的 WPF 窗口，
主形象是按像素网格绘制的 **Clawd**（橘红身体、钳臂、四条腿、深色眼睛），
表情与呼吸/浮动/抖动/拉伸动画反映真实 CPU / 内存与 AI 状态数据源。

## 状态（2026-12-20）

| 项 | 状态 |
|---|---|
| 编译（net8.0-windows） | ✅ **已通过**：0 警告 0 错误 |
| 主形象 | ✅ **已改为 Clawd**（16×10 像素网格，矢量矩形） |
| 表情映射 | ✅ **已实现**：Mood → skin.json 的 faces（含眨眼/泪） |
| 离线渲染预览 | ✅ **已验证**：`--shot out.png panel <progress>`；播片用 `--clip out.png <name> [frame]` |
| 实时窗口运行 | ✅ 已实机运行验证（拖动/抛掷、敲电脑、审批联动）；关闭播片浮动修复已提交，待实机复测 |
| PetState 数据源 | ✅ **已接入**：`host/daemon-status.json` + `~/.dsh/deskpet-state.json`（旧 txt 兜底） |

## 主形象：Clawd

素材来自 `reference/physics-clawd-pet/skins/clawd/skin.json`（MIT，只读引用）：

- 16×10 像素网格，每格 9px（`Pixel` 常量），舞台 260×260
- 颜色：身体 `#D77757`、眼睛 `#141413`、眼泪 `#8FD0FF`
- 部件：身体 12×8、左右钳臂 2×2、四条腿 1×2
- 眼睛：5×8 像素图案，按 skin.json 的 `faces` 绘制

情绪 → 表情（`FaceFor`）：

| Mood | 表情 | 触发（真实数据源） |
|---|---|---|
| Energetic | happy | AI 生成中 / 思考中 |
| Tired | yawn | 卡住了 / 额度低 |
| Anxious | wince（报错时 cry，带泪） | AI 报错 / CPU 过高 |
| Sleepy | sleep | 休眠 |
| Content | default | 空闲 |

眨眼时短暂切到闭眼图案（yawn 的横线眼）；`_stretch` 拉伸、呼吸缩放、浮动、焦虑抖动都作用在像素部件上。

## 怎么构建

需要 .NET 8 SDK（`dotnet`）。本机开发时 SDK 解压在 `D:\大肥鱼\.dotnet\sdk`（不改系统 PATH）；已安装 SDK 的机器直接用 `dotnet` 即可。

```powershell
# 本机专用：把 SDK 指到工作区（其他机器可跳过这几行）
$env:DOTNET_ROOT = 'D:\大肥鱼\.dotnet\sdk'
$env:DOTNET_CLI_HOME = 'D:\大肥鱼\.dotnet\cli-home'
$env:NUGET_PACKAGES = 'D:\大肥鱼\.dotnet\nuget'
cd D:\大肥鱼\deskpet\desktop-wpf
& 'D:\大肥鱼\.dotnet\sdk\dotnet.exe' build -c Release
```

> 首次构建会自动 restore；自包含发布（win-x64）需要联网拉取运行时包，之后可离线 `--no-restore`。
> 本机系统只装了 .NET 7 运行时，所以双击 exe 需要下面的自包含发布版。

## 怎么运行（双击）

使用**自包含发布**版本（.NET 8 运行时已打包）：

```
D:\大肥鱼\deskpet\启动桌宠.bat    ← 推荐：一键启动 PC 守护进程 + 桌面桌宠
desktop-wpf\publish\win-x64\SEU_Token_Guard.exe      ← 或直接双击这个
```

`bin\Release\net8.0-windows\` 下的是框架依赖版，本机会弹
"You must install or update .NET to run this application"。

生成自包含版：

```powershell
& 'D:\大肥鱼\.dotnet\sdk\dotnet.exe' publish -c Release -r win-x64 --self-contained true -o publish\win-x64
```

`publish/` 不进 git（`.gitignore`），展开约 160MB；`dist\desktop-pet-win-x64.zip`（约 70MB）可直接分发。

## 离线渲染 / 调试

```powershell
# 离线渲染一张预览（不显示窗口）：progress = idle/thinking/generating/stuck/error
SEU_Token_Guard.exe --shot out.png panel thinking
SEU_Token_Guard.exe --shot out.png panel error      # 看 wince 脸
SEU_Token_Guard.exe --shot out.png panel stuck      # 看 yawn（闭眼）脸

# 打印一次实时状态读取结果到文本文件
SEU_Token_Guard.exe --state out.txt
```

预览模式（`--shot`）下情绪直接由 progress 决定，方便逐个验证表情。

## 目录

| 文件 | 内容 |
|---|---|
| `SEU_Token_Guard.cs` | 窗口逻辑、Clawd 像素绘制、表情、播片触发与动画 |
| `ClipLibrary.cs` | 加载 `assets/clawd/clips.json` 并按帧延时播放 |
| `Physics.cs` | 移植自 physics-clawd-pet 的 `VelocitySampler`（抛掷速度最小二乘拟合）|
| `DesktopSupport.cs` | `SystemMonitor` / `PetState`（真实数据源读取）|
| `Program.cs` | 入口（原文件没有 Main），支持 `--shot` / `--state` / `--clip` |
| `SEU_Token_Guard.csproj` | WPF 工程（`net8.0-windows`）|
| `app.manifest` | 高 DPI 感知 |
| `NuGet.config` | NuGet 源（nuget.org；发布自包含版时需要拉 win-x64 运行时包）|
| `assets/clawd/` | 播片帧序列 + `clips.json`（见 `assets/clawd/README.md`）|
| `preview_panel.png` / `clip_*.png` 等 | 离线渲染的验证截图 |

## 数据源（实时接入）

`PetState` 每次更新按以下优先级读取（各自带新鲜度校验）：

| 优先级 | 文件 | 写入者 | 新鲜阈值 |
|---|---|---|---|
| 1 | `host/daemon-status.json` | `host/nus_client.py` | 8 秒 |
| 2 | `~/.dsh/deskpet-state.json` | DSH 状态桥插件 | 12 秒 |
| 3 | `deskpet_state.txt`（key=value）| 旧格式，兜底 | — |

`host/daemon-status.json` 的定位：从 exe 所在目录向上最多 8 层找 `host/daemon-status.json`，
也可用环境变量 `DESKPET_HOST_DIR` 指定。

| 数据源 state | Progress | 情绪 |
|---|---|---|
| `Energetic` / DSH `busy=true` | generating | Energetic（活力）|
| `Tired` | stuck | Tired（疲惫）|
| `Anxious` | error | Anxious（焦虑）|
| `Sleepy` / `Content` / `busy=false` | idle | Content / Sleepy |
| 数据过期 | idle + FileLive=false | 回落到 CPU/内存规则 |

面板的 **Token** 行显示自蓝牙连接以来的 token（`12.8万` / `1.2亿` 缩写）。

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
9. 缺少类型 `SystemMonitor`、`PetState` → 新建 `DesktopSupport.cs` 提供实现

## 来源

- 原仓库（Gitee）：<https://gitee.com/xuchanganseu/seu-token-guard-code-library.git>，作者 xuchanganseu
- Clawd 像素素材：`reference/physics-clawd-pet/skins/clawd/`（MIT，Rami0291）
- 参考实现：`reference/physics-clawd-pet/`（MIT，TypeScript + Tauri，物理交互参考）

## 已知限制

- `SystemMonitor` 用 Win32 的 `GetSystemTimes` / `GlobalMemoryStatusEx`（系统级），不是进程级
- `Quota`（AI 额度百分比）暂无真实接口，面板显示 `--`
- 未做单实例防护：重复启动会出现多只桌宠（右键菜单「退出」可结束）
- 窗口固定铺满主屏工作区（透明、空白处点击穿透），多显示器/DPI 变化的专门适配未做
- 暂无托盘图标；统一启动用仓库根目录的 `启动桌宠.bat`（守护进程 + 桌宠）

## Clawd 播片动画（2026-12-20）

素材大部分来自 `reference/physics-clawd-pet` 的演示动画；`typing` 来自 `vendor/clawd-gif/clawd-typing.gif`（官方 Clawd）。
统一成透明底帧序列（共 505 帧、约 3MB；`typing` 画布 240×208，其余 240×168），放在 `assets/clawd/`，
由 `ClipLibrary` 加载、`SEU_Token_Guard.cs` 按帧延时播放。生成脚本：`scripts/make_desktop_clips.py`
（重新生成 `typing` 需要 vendor 里的官方 GIF；其余来自 reference）。

| 触发 | 播片 |
|---|---|
| 按住拖动 | `dangle`（循环）|
| 松手后在空中 | `tumble`（循环）|
| 休眠（Sleepy）| `sleep`（循环）|
| 进入 Anxious 的瞬间 | `zap`（一次性）|
| AI 干活（Energetic） | `typing`（敲电脑，循环；240×208 画布）|

`look` / `jump` / `parachute` / `umbrella` / `ghost` 已生成素材但暂未接入；`typing` 用于 AI 干活状态。

离线验证：

```powershell
SEU_Token_Guard.exe --clip out.png sleep 60
SEU_Token_Guard.exe --clip out.png typing 22
```

抛掷速度改用参考项目的 `VelocitySampler`（`Physics.cs`，80ms 窗口最小二乘拟合，
屏幕坐标采样），重力/弹性/摩擦对齐 `params.ts` 的 `DEFAULT_TUNING`
（gravity 2600、floorRestitution 0.38、floorFriction 0.70）。

素材与许可说明见 `assets/clawd/README.md`（Clawd 形象为同人作品，不属 MIT 范围）。
## 2026-12-20 修复（拖动重影 / 拖动缩水 / 越界 / 面板误拖）

- **窗口架构**：窗口固定铺满主屏工作区（`AllowsTransparency`、背景为 null、空白处点击穿透），
  宠物在窗口内用 `_petX/_petY` 移动，**不再移动窗口本身**，规避分层窗口拖动时的残影。
  右键菜单改为跟随鼠标（`PlacementMode.MousePoint`）。
- **越界**：拖动和抛出全程把宠物夹紧在工作区内（夹紧高度按面板是否展开取 `CollapsedH/FullH`），
  不再把面板或宠物拖出屏幕。
- **拖动动画**：`dangle` / `tumble` 素材改为逐帧按角色身体对齐（角色保持约 144px 宽），
  拖动时不再缩水；点击面板不再触发拖动/开关面板。
- 生成脚本 `scripts/make_desktop_clips.py` 已同步更新。