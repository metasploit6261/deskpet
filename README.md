# DeskPet · 一个 AI 硬件搭档

给开发者用的桌面硬件桌宠：实时显示 AI 编程用量与工作状态，触摸互动，支持在板子上授权 AI 的工具权限。

- **队伍**：SEU_Token_Guard
- **赛事**：东南大学第一届新生 AI 创客大赛
- **硬件**：LILYGO T-Display-S3 Touch（ESP32-S3，1.9" 170×320 屏，电容触摸）
- **通信**：BLE NUS（Nordic UART Service），1Hz 推送

## 目录结构

| 目录 | 内容 |
|---|---|
| `firmware/` | 板子固件（PlatformIO 工程）。`src/main.cpp` 主逻辑、`src/pet_states.h` 动画帧数据、`src/pet_glyphs.h` 中文字形点阵 |
| `host/` | PC 端 Python 程序：`nus_client.py` 蓝牙守护进程、`codex_source.py` ChatGPT 日志源、`ai_apps.py` 进程 I/O 兜底、`ai_proxy.py` 用量代理、`doctor.py` 链路体检、`gpt_quota.py` 额度查询 |
| `dsh-plugin/` | DeepSeek Harness 状态桥插件（订阅 agent 事件 → 写状态文件；同时实现板端授权） |
| `desktop-wpf/` | Windows 桌面版桌宠（C# WPF：`SEU_Token_Guard.cs` + `ClipLibrary.cs` + `Physics.cs` + 播片素材；原型来自 Gitee 仓库；自包含版在 `publish/win-x64/`） |
| `reference/` | 参考仓库 physics-clawd-pet（MIT，含源码与 UI 素材，见 `reference/README.md`） |
| `poster/` | 易拉宝源文件（HTML + CSS，80×180cm）与导出的 PDF |
| `docs/` | `project-brief.md` 项目简介、`team-plan.md` 角色与协议、`dsh-plugin.md` 插件说明、`bringup-log.md` 踩坑记录 |
| `scripts/` | 素材生成脚本（GIF → 固件帧、字形点阵等） |

**未包含在本包内**（体积大 / 可重新下载）：
- `vendor/`：官方 Clawd GIF 素材、LILYGO 开发板仓库（约 300MB）
- `firmware/lib/`：TouchLib、TFT_eSPI 等第三方库（约 37MB）
- `firmware/.pio/`：PlatformIO 构建产物（约 74MB）
- `.tmp/`、`.venv/`、`.git/`、`dist/`

## 工作原理

```
AI 应用状态（多来源）
   ├─ DSH 插件：agent/status + assistant-stream 事件，精确
   ├─ ChatGPT 桌面版：~/.codex/sessions/rollout-*.jsonl 的 task_started/task_complete/token_count
   └─ 进程 I/O 兜底（用于没有日志的应用）
        ↓  写 ~/.dsh/deskpet-state.json
PC 端守护进程 nus_client.py
   ↓  BLE NUS（JSON，1Hz）
固件（TFT_eSPI 双缓冲 320×120 画布）
   ├─ 7 套 Clawd 状态动画（96×80，16 色 4bit）
   ├─ 触摸：抚摸爱心 / 三阶段起跳（预压-腾空-落地）
   ├─ 板端授权：YES / NO 两栏，审批 waterfall
   └─ token 显示：按「万」「亿」缩写（自绘 16×16 点阵字形）
```

ChatGPT 日志源以 `task_started` / `task_complete` 判定忙闲；如果某一轮只写了 `task_started` 没有 `task_complete`（异常中断等），超过 120 秒没有新事件就按“已结束”处理（`DESKPET_CODEX_STALE_SEC` 可调）。

## 运行

**固件**（VS Code + PlatformIO）：
```powershell
cd firmware
pio run -e deskpet                 # 编译
pio run -e deskpet -t upload       # 烧录
```

**PC 端**：
```powershell
cd host
py nus_client.py --proxy --dsh --codex --daemon   # 蓝牙守护进程（自动重连）
py doctor.py                                       # 链路体检（插件/守护进程/蓝牙）
```

**一键启动（推荐）**：双击仓库根目录的 `启动桌宠.bat` —— 会自动检查并启动 PC 守护进程（最小化窗口），再启动桌面桌宠。

**桌面桌宠**：`desktop-wpf/publish/win-x64/SEU_Token_Guard.exe`（自包含，无需安装 .NET 运行时）。

**易拉宝**：
```powershell
cd poster
powershell -ExecutionPolicy Bypass -File render.ps1   # HTML → PDF
```

## 依赖

- 固件：PlatformIO（`espressif32@6.5.0`）、TFT_eSPI、TouchLib、ESP32 BLE Arduino
- 主机：Python 3 + `bleak`（蓝牙）
- 桌面端：.NET 8 SDK（仅构建/发布 WPF 桌宠需要；直接用 `publish/win-x64/` 的自包含 exe 不需要安装 .NET）

## 协议（BLE NUS）

UUID：Service `6E400001-…` / PC→板 `6E400002-…`（Write） / 板→PC `6E400003-…`（Notify）

数据包（PC → 板）：
```json
{"v":1,"t":12345,"l":-1,"c":37,"s":"Content","ap":1,"ai":"...","at":"bash"}
```
`v` 版本 / `t` token 数 / `l` 额度 / `c` CPU% / `s` 状态（Content/Energetic/Tired/Sleepy）/ `ap` 授权请求标记 / `ai` 请求 id / `at` 工具名

命令（PC → 板）：`{"cmd":"pause"}` `{"cmd":"resume"}` `{"cmd":"sleep"}`

## 参赛提交材料

- `docs/submission/作品说明.txt`（≤500 字，417 字）
- `docs/submission/AI使用说明.md`
- `docs/submission/演示视频拍摄指南.md`
- `docs/submission/提交清单.md`
- 干净源码包：`dist/deskpet-final-code.zip`（本地生成，不入 git）
- 第三方素材许可：`NOTICE.md`

## 关键实测数据

- 开始干活 → 亮起：约 0~1 秒；停下 → 回站立：约 2.2 秒
- 状态文件并发测试：46 万次读取，0 次解析失败
- BLE 广播看门狗：15 秒自愈
- 动画：7 状态 × 10 帧，96×80，16 色 4bit
