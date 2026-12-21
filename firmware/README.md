# deskpet 固件工程

桌宠项目的**正式固件工程**（ESP32-S3 / LILYGO T-Display-S3 Touch）。
> 不要改 `../vendor/T-Display-S3` 里的例程——那是官方仓库，只当参考资料。

## 怎么用

1. VS Code → **File → Open Folder** → 选 **本文件夹**（`deskpet\firmware`，不是 `deskpet`）
2. 点左下 **✓** 编译；点 **→** 烧录（板子插在 COM6）
   - 或终端：`pio run -e deskpet -t upload`
3. 串口监视器：`pio device monitor -p COM6 -b 115200`

> 打开父目录 `deskpet` 是不会有 PlatformIO 按钮的，因为那里没有 `platformio.ini`。

## 现在这个固件做什么

- **7 套官方 Clawd 状态动画**：IDLE / TYPING / THINKING / HAPPY / SLEEPING / ANNOYED / ERROR
  （96×80、16 色 4bit 索引、每套 10 帧；数据在 `src/pet_states.h`）
- **BLE NUS 通信**：
  - 收：JSON 数据包（token、CPU、AI 状态、审批请求 `ap/ai/at`）、命令 `pause/resume/sleep`
  - 发：ACK、心跳（电池电压/信号）、触摸/按键事件、审批结果 `{"evt":"approval","id":...,"ok":1/0}`
- **触摸交互**：
  - 站立时摸头 → 冒爱心 + 三阶段起跳（预压-腾空-落地）
  - 睡着时摸 → 唤醒；干活/焦虑时摸 → 轻抖反馈
  - 授权时整屏切 `ALLOW?`：左半屏 NO、右半屏 YES（`mapTouchToDisplay()` 已用实机 raw 坐标校准：
    `x = 319 - rawY`、`y = rawX`，详见 `docs/bringup-log.md`）
- **板端审批**：收到 `ap=1` 强制亮屏并切到宠物页；触摸回传 allow/deny，随后收起等待下一包
- **显示**：token 按「万」「亿」缩写（`src/pet_glyphs.h` 自绘 16×16 点阵字形）；
  BOOT 短按在「宠物页 / 数据页」切换；45 秒无操作自动息屏，触摸唤醒；30 秒收不到包显示 Offline
- **按钮**：BOOT 短按切屏 / 长按软关机；KEY 触发 PC 端 AI（`{"evt":"key"}`，板子不做网络请求）
- **可靠性**：BLE 广播 15 秒自愈看门狗；BLE 回调里只置脏标记，绘制全部在主循环
- **调试串口**：开机 banner（构建时间）、`[touch] raw=.. display=..`、`[approval] ... decision=allow/deny`、
  `[ble] rx:` / `[ble] evt ->`

## 目录

```
firmware/
├── platformio.ini      # 工程配置（板子、宏、串口）
├── src/
│   ├── main.cpp        # 主程序（BLE / 触摸 / 界面 / 动画 / 审批）
│   ├── pin_config.h    # 引脚定义
│   ├── pet_states.h    # 7 状态 × 10 帧动画（scripts/make_clawd_states.py 生成）
│   └── pet_glyphs.h    # 万/亿 点阵字形（scripts/make_glyphs.py 生成）
└── lib/                # 从 vendor 复制来的库（36 MB，不用改，但必须入库）
    ├── TFT_eSPI/
    ├── TouchLib/
    └── OneButton/
```

## 几个必须记住的配置点

| 项 | 值 | 为什么 |
|---|---|---|
| `platform` | `espressif32@6.5.0` | 官方测过的版本，配 Arduino core 2.0.14 |
| `board` | `lilygo-t-display-s3` | 自带 16MB 分区表和 `BOARD_HAS_PSRAM` |
| `-DTOUCH_MODULES_CST_SELF` | 必填 | 本机触摸是 CST816；换成 CST328 才用 `_MUTUAL` |
| `-DARDUINO_USB_CDC_ON_BOOT=1` | 调试要 | 电池供电版本要改成 0，否则开机会等 USB |

## 踩过的坑（详见 `../docs/bringup-log.md`）

1. **库必须放在 `lib/` 里**，不能指向 `vendor` 目录。编译器收到带中文的绝对路径会报 `Invalid argument`，而项目内相对路径没事。
2. `lib_extra_dirs` 要写在 `[env:xxx]` 里，写在 `[platformio]` 里不生效。
3. C/C++ 块注释里不要出现"星号紧跟斜杠"的字符组合（比如写路径通配符），会提前终止注释，报 `does not name a type`。
4. 触摸原始坐标和显示方向可能不一致——改映射只改 `mapTouchToDisplay()`，并用串口 `[touch] raw/display` 重新校准。
5. PlatformIO 编译/烧录需要访问用户目录的 `.platformio` 和串口；受限环境下要授权。

## 相关文档

- 协议与项目总览：`../README.md`
- 踩坑记录（16 条）：`../docs/bringup-log.md`
- DSH 插件与审批链路：`../docs/dsh-plugin.md`
- 桌面版：`../desktop-wpf/README.md`
