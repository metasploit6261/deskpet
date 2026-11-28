# deskpet 固件工程

桌宠项目的**正式固件工程**，从这里开始写自己的代码。

> 不要改 `../vendor/T-Display-S3` 里的例程——那是官方仓库，只当参考资料。

## 怎么用

1. VS Code → **File → Open Folder** → 选 **本文件夹**（`deskpet\firmware`，不是 `deskpet`）
2. 点左下 **✓** 编译
3. 点 **→** 烧录（板子插在 COM6）

> 打开父目录 `deskpet` 是不会有 PlatformIO 按钮的，因为那里没有 `platformio.ini`。

## 现在这个固件做什么

烧进去后屏幕上会显示一块"身份证"：

```
DESK PET  bring-up  v0.1
chip : ESP32-S3 revX  2 cores
flash: 16 MB   psram: 8192 KB free 8192 KB
mac  : XX:XX:XX:XX:XX:XX
boot : 1
bat  : 4021mV
touch: CST816 init OK
---- 摸一下屏幕 ----
x:123 y:045 p:020  n:1
```

- 手指划过屏幕，最后一行坐标实时更新
- `boot` 每次深睡唤醒 +1（为后面的唤醒逻辑预留）
- `bat` 大于 4300mV 说明读的是 USB 充电电压，要拔掉 USB 才准

## 目录

```
firmware/
├── platformio.ini      # 工程配置（板子、宏、串口）
├── src/
│   ├── main.cpp        # 主程序
│   └── pin_config.h    # 引脚定义
└── lib/                # 从 vendor 复制来的库（36 MB，不用改）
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

## 踩过的坑（都在这台机器上真实发生过）

1. **库必须放在 `lib/` 里**，不能指向 `vendor` 目录。编译器收到带中文的绝对路径会报 `Invalid argument`，而项目内相对路径没事。
2. `lib_extra_dirs` 要写在 `[env:xxx]` 里，写在 `[platformio]` 里不生效。
3. C/C++ 块注释里不要出现"星号紧跟斜杠"的字符组合（比如写路径通配符），会提前终止注释，报 `does not name a type`。
4. 编译时终端里出现 `warning: 'return' with no value` 之类来自 `framework-arduinoespressif32` 的警告，是官方框架的，忽略即可。

## 下一步

- 加 LVGL（把 `vendor/.../lib/lvgl` 复制进来），做桌宠的表情状态机
- 加 BLE（Nordic UART Service），接 PC 端 Python 推过来的 token/CPU 数据
- 深睡 + 触摸唤醒（参考 `vendor/.../examples/touch_test` 的 ext0 写法）
