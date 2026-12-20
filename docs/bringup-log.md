# 桌宠项目 · 开发板启用记录

> 这份文件同时是申报书里承诺的「开发踩坑文档」的起点。每天追加，别删历史。

## 1. 硬件事实表

| 项目 | 实测 / 官方值 |
|---|---|
| 型号 | LILYGO T-Display-S3 **触控版**（下单页：2/3 T-Display-S3 带触摸玻璃 焊接排针版 H589） |
| 主控 | ESP32-S3R8（双核 LX7 240MHz） |
| Flash | 16MB |
| PSRAM | 8MB，**OPI**（必须选 OPI，否则 LVGL 大图放不下） |
| 屏幕 | 1.9" ST7789，170×320，8 位并口（不是 SPI） |
| 触摸 | 电容触摸（CST816 系列 / 早期批次 CST328），I2C |
| 电池座 | **JST 1.25mm**，3.7~4.2V，默认充电电流 500mA |
| 串口 | 当前枚举为 **COM6**（USB CDC，Win 免驱） |
| 采购价 | ¥49.97 |

### 引脚（来源：官方 README）

| 功能 | GPIO |
|---|---|
| LCD BL 背光 | 38 |
| LCD D0~D7 | 39, 40, 41, 42, 45, 46, 47, 48 |
| LCD RST / CS / DC / WR / RD | 5 / 6 / 7 / 8 / 9 |
| **外设电源 POWER_ON** | **15**（必须拉高） |
| 按键 BOOT / KEY | 0 / 14 |
| 电池电压 ADC | 4（**插着 USB 读不准**） |
| I2C SCL / SDA | 17 / 18 |
| 触摸 INT / RES | 16 / 21 |

## 2. 环境现状（2026-11-28 核查）

| 组件 | 状态 |
|---|---|
| VS Code 1.148 | ✅ 已装（D:\VSCode） |
| PlatformIO IDE 插件 | ✅ 已装 |
| PlatformIO Core 6.2.0 | ✅ 已装（`~/.platformio/penv`） |
| espressif32 平台 | ⚠️ 目录在，但工具链包未下载（首次编译会下 ~1.5GB） |
| Arduino IDE | ❌ 未装（本项目不需要） |
| Python | ✅ 3.13（用 `py` 启动；`python` 是微软商店占位符，别用） |
| esptool | ❌ 未装（非必需，PIO 烧录时会打印芯片信息） |

## 3. 踩坑记录

### 坑 1：git 走 schannel 报 SEC_E_NO_CREDENTIALS
- 现象：`git clone https://github.com/...` 报 `schannel: AcquireCredentialsHandle failed: SEC_E_NO_CREDENTIALS`
- 原因：系统 gitconfig 强制 `http.sslBackend=schannel`，当前会话拿不到凭证句柄
- 解法：单次覆盖后端 `git -c http.sslBackend=openssl clone ...`（已验证可用）

### 坑 2：pip 安装失败（EACCES，临时目录无法删除）
- 现象：`ERROR: Could not install packages due to an OSError: [Errno 13] Permission denied ... Temp\...\esptool-5.7.0.tar.gz`
- 现状：改用工作区 TMP 后仍失败，**未解决**；当前不影响板端开发（PC 端 Python 需要时再修，届时优先尝试 `--only-binary=:all:` 或换 venv 位置到纯英文路径）

### 坑 3：触摸宏选错 → 触摸能唤醒但读不到坐标（已解决）
- 现象：`touch_test` 烧录后，按 BOOT 能睡，摸屏能唤醒，但屏上始终没有坐标数字
- 原因：`TouchLib` 默认按 CST328（`TOUCH_MODULES_CST_MUTUAL`，地址不同）初始化，失败；唤醒靠的是硬件 INT 线，所以"能醒"不代表"能读"
- **本机实测：这块板是 CST816（自容式）**，改用 `TOUCH_MODULES_CST_SELF`
- 要改两处：`platformio.ini` 的 build_flags + 例程里的 `#define`
- 排查口诀：能唤醒 = INT 线通；读不到坐标 = I2C 驱动/地址不对

### 坑 3b：切换触摸宏时两处必须一起改
- 只改 build_flags 不改 `#define`，`#if defined(TOUCH_MODULES_CST_MUTUAL)` 分支仍然优先命中，白改

### 坑 4：电池供电黑屏
- 必须 `pinMode(15, OUTPUT); digitalWrite(15, HIGH);`，GPIO15 是外设总电源
- 电池供电时把 `USB CDC On Boot` 关掉，否则开机等 USB 卡住

### 坑 5：`Sleep` 例程"反复闪纯色"被误判为故障
- 现象：烧录后屏幕每 15 秒亮一次，红→绿→蓝循环，中间黑屏
- 真相：这是例程设计。`loop()` 里就是 红 1s → 绿 1s → 蓝 1s → 关屏 → `esp_sleep_enable_timer_wakeup(15s)` → 深睡，醒来后从 `setup()` 重新跑
- 附带现象：深睡期间 USB 外设断电，**COM 口会消失**，15 秒后随唤醒回来
- 注意：该例程唤醒源是**定时器**；按键回调里用的是 `PIN_BUTTON_2(GPIO14)` 的 ext0，不是触摸 INT。想验触摸唤醒要看 `touch_test` 例程

### 坑 6：`platformio.ini` 里两行 `default_envs` 同时生效
- 报错：`option 'default_envs' in section 'platformio' already exists`
- 原因：切例程时只放开了新的一行，没注释掉旧的一行
- 规则：**永远只有一行不带分号**

### 坑 7：新建工程引用 vendor 的库，编译报 `Invalid argument` / 找不到头文件
- 现象 1：`fatal error: TFT_eSPI.h: No such file or directory`
- 现象 2：`xtensa-esp32s3-elf-g++: error: D:/<乱码>/.../TFT_eSPI.cpp: Invalid argument`
- 原因：库在工程目录外时，PlatformIO 会传给编译器**带中文的绝对路径**，gcc 处理不了
- 解法：把库复制进 `firmware/lib/`，走工程内相对路径
- 附带：`lib_extra_dirs` 必须写在 `[env:xxx]` 段里，写在 `[platformio]` 段里不生效

### 坑 8：块注释里写路径通配符导致 `does not name a type`
- 现象：`pin_config.h:4:57: error: 'pin_config' does not name a type`
- 原因：注释里写了 `examples` + 星号 + 斜杠 的组合，提前闭合了 `/* ... */`
- 规则：注释里别写"星号紧跟斜杠"

### 坑 9：把 `.platformio` 搬到 D 盘，联接却建不起来
- 现象：`robocopy /MOVE` 之后，`C:\Users\114514\.platformio` 还剩 23 个文件（`.pyd`/`.dll`），`mklink /J` 报"目标已存在"，`pio.exe` 也找不到了
- 原因：搬的时候 VS Code 还开着，占着这些文件，`robocopy` 搬不动就留下了
- 解法：**先关掉所有 VS Code 进程** → 删残留 → `mklink /J`
- 结果：`C:\Users\114514\.platformio` 现在是 `[D:\pio-core]` 的目录联接，2.5 GB 实际存在 D 盘
- 注意：这个目录现在**看起来像普通文件夹**，删它只删链接不删数据；备份时要备份 `D:\pio-core`

### 坑 10：屏幕上半部分偶发"雪花"，按 RST 后恢复
- 现象：BLE 连上并开始收数据后，屏幕上原来显示文字的半屏出现噪点，且不会自愈；停掉 PC 脚本也不消失；按 RST 重启后一直正常
- 排查过程：停脚本无效 → 排除数据流量；插着 USB+电池 → 排除掉电；之前无 BLE 的固件正常 → 排除排线和屏
- **根因：BLE 回调里直接调用了绘制函数**。回调跑在蓝牙协议栈任务（core 0），主循环在 core 1，两边同时操作 8 位并口总线，写序列互相打断，那一行像素就烂掉，而且后续只重画文字区域，坏像素不会被覆盖
- 修法（v0.2.1）：
  1. 回调里**只改数据 + 置 `uiDirty` 标记**，所有绘制都放到 `loop()` 里做（单线程碰屏幕）
  2. 每次绘制用 `tft.startWrite()` / `tft.endWrite()` 包住
  3. 内容没变不重绘，减少写窗口
  4. 连接状态变化时 `invalidateScreen()` 整体重绘，顺便擦掉坏像素
- 教训：**外设回调里不要碰屏幕、不要做重活**。这类问题和电源/排线症状很像，靠"停掉什么会消失"来二分最有效

### 坑 11：屏幕上出现"两个百分号"（残影）
- 现象：`cpu: 100%` 变成 `cpu: 12%` 后，屏上显示 `cpu: 12% %`
- 原因：带背景色的文字绘制只覆盖**新文字占的那一块**，旧文字更长时右侧字符留在屏上
- 修法：重绘前把字符串补空格到固定宽度（如 46 字符）再画；或先用 `fillRect` 擦掉整行
- 附带：`BLE: connected` → `BLE: waiting` 也会残影，标题区用 `fillRect` 整体擦除解决
- 以后换成 LVGL 就不用管了，它自己会做脏矩形重绘

### 坑 12：`git add` 成功了但什么都没提交（子目录里的空仓库）
- 现象：`git add firmware/lib` 退出码 0，但 `git status` 里 `firmware/` 始终是一整条未跟踪项，暂存区文件数一直是 0，`git commit` 也就没内容可提
- 原因：`firmware/` 里有一个**空的嵌套 git 仓库**（`firmware\.git`，0 提交、无远程）。父仓库看到子目录里有 `.git`，会把整个 `firmware/` 当成另一个仓库（gitlink），**里面的文件一律不收录**
- 排查命令：`git check-ignore -v <文件>`（没输出=没被忽略）；真正的方法是看子目录有没有 `.git`
- 修法：确认嵌套仓库是空的（`git -C firmware rev-list --count HEAD` 报错 = 无提交）后删掉 `firmware\.git`，父仓库立刻就能看见 613 个文件
- 教训：**不要在子目录里 `git init`**；VS Code 的「初始化仓库」按钮作用于“当前打开的文件夹”，开错文件夹就会建错仓库

### 坑 13：长按 BOOT 进真深睡，连续三种失败
- **第一轮**：用 OneButton 的 `attachLongPressStop`，按住 4 秒也没触发 → 主循环一帧画脸要占几十毫秒，`tick()` 节奏不稳，长按判定被漏掉
- **第二轮**：改成自己轮询电平判长短按，日志能走到 `step4: 即将深睡, btn_raw=0`，屏幕也灭了，但**一瞬间又亮回来**（典型"睡下去立刻醒"）
- **第三轮**：加 `esp_sleep_disable_wakeup_source(ALL)` + `rtc_gpio_pullup_en(GPIO_NUM_0)`（深睡时普通 GPIO 上拉会断电，BOOT 脚浮空被读成低电平，正好满足 ext0 的低电平唤醒）→ 结果变成**根本不睡**
- 判断依据：`btn_raw=0` 说明按键已松开；屏幕"灭一下就回来"说明深睡进得去但被立刻唤醒；COM 口一直在说明 MCU 没真睡
- **最终决策：放弃真深睡，改软关机**
  - 只关显示（`0x28`）+ 关背光，MCU 和 BLE 继续跑，电流约 2 mA
  - 按 BOOT 唤醒；软关机状态下**触摸不唤醒**（区别于自动息屏，摸屏能醒）
  - 400 mAh 约 5 天，对比赛演示完全够用；而且 BLE 在线，"睡着了还听得见"反而是卖点
- 教训：这块板在"USB 边缘供电 + BLE 常驻 + 电池"的组合下，RTC 深睡细节极难稳定。**先用 2 mA 的软关机拿到确定可用的行为**，比在几十 µA 上反复试错划算得多；真要低功耗再单独写最小测试固件去调

### 坑 14：功能写了、编译过了，但一次都没生效（`return` 截断控制流）
- 现象：息屏后让 AI 干活，屏幕**不会自动亮**；息屏期间 PC 端也收不到心跳（被误判掉线）
- 原因：`loop()` 里"息屏就省电"的提前返回放在了业务逻辑前面
  ```cpp
  if (!screenOn) { delay(10); return; }   // ← 从这里就出去了
  ...
  if (pet.uiDirty) { ...AI 唤醒... }      // ← 永远执行不到
  ```
- 隐蔽之处：**不报错、不崩溃、编译通过**，只能靠"按场景真跑一遍"发现
- 修法：把需要常驻的逻辑（AI 唤醒判断、BLE 心跳）移到提前返回**之前**，并加 `!softOff` 判断，避免用户主动软关机时被 AI 打扰
- 教训：写 `loop()` 里任何提前 `return`/`continue` 时，先问一句"后面还有哪些逻辑是靠持续轮询才有用的？"——心跳、超时、唤醒这类"沉默功能"最容易被它静默切断

### 坑 15：板子"一切正常"但电脑扫不到 DeskPet（BLE 广播自己失效）
- 现象：串口明确打印 `[ble] advertising as DeskPet`，屏幕动画也在跑，但 `py nus_client.py --scan` 扫 8 秒、25 个设备里就是没有 `DeskPet`；按一下 RST 立刻能扫到
- 排查过程：
  1. 读串口 → 固件活着，广播语句正常打印（排除固件没跑 / 烧录失败）
  2. 刚复位后立刻扫 → `[OK] 'DeskPet' D8:85:AC:D0:27:D1 rssi=-38`（排除硬件/天线）
  3. **等几分钟再扫 → 又消失了**（关键证据：不是"扫不到"，是"过一会儿才扫不到"）
- 根因：**ESP32 的 BLE 广播在长时间无人连接后会失效**。板子自己不知道，日志也没有报错，于是表现为"设备正常、但谁也发现不了它"
- 修法：固件里加**广播看门狗**——未连接时每 15 秒重新 `BLEDevice::startAdvertising()`
  ```cpp
  static uint32_t lastAdvPoke = 0;
  if (!pet.connected && millis() - lastAdvPoke > 15000) {
      lastAdvPoke = millis();
      BLEDevice::startAdvertising();
  }
  ```
  效果：广播失效后最多 15 秒自愈，不再需要手动按 RST
- 教训：**BLE 问题要分层排查**，不要一上来就怀疑固件或硬件：
  1. **广播层**：`--scan` 能不能看到？看不到 = 对方没在广播（或被连着）
  2. **连接层**：能看到但连不上 = 被别的设备占用 / 配对记录冲突
  3. **数据层**：连上了但没数据 = 特征值 UUID、MTU、写方式（write/writeNR）
  另外：**Windows 蓝牙设置面板不能当 BLE 扫描器用**，它主要显示已配对/经典蓝牙设备，判断"在不在广播"只认 `--scan`

## 4. 待办

- [x] 首次编译通过（env: Sleep，`[SUCCESS]`，firmware.bin 423KB）
- [x] 烧录 + 屏幕正常显示
- [x] `sleep` 例程：深睡 + 定时唤醒（15s 一轮，实测正常）
- [x] `touch_test` 触摸坐标正常（改为 CST_SELF 后）
- [x] 自建工程 `deskpet/firmware` 编译通过（RAM 6.3% / Flash 5.0%）
- [ ] `deskpet/firmware` 烧录到板子，屏上显示身份证信息
- [ ] `GetBatteryVoltage` 拔 USB 读电池电压
- [ ] 触摸唤醒（`touch_test` 里的 ext0 唤醒，不是 Sleep 例程）
- [ ] 记录亮屏电流 / 深睡电流（需 USB 电流表）

## 5. 参考

### 审批误拒排查（桌宠板端）

- 先用同一条审批 ID 对照 `~/.dsh/deskpet-approval.log`、守护进程控制台和 DSH 结果，区分板端未触达、回执未写入、插件超时回退。
- T-Display-S3 示例只对显示调用 `tft.setRotation(3)`；TouchLib 的 CST816 `getPoint()` 返回触摸芯片寄存器原始坐标。CST Self 驱动只对 rotation 1 交换轴，rotation 3 不做显示坐标映射。
- 当前统一 helper 按 rotation 3 的横屏 320×170 映射：~~`displayX=rawY`、`displayY=319-rawX`~~ → **实机校准后改为 `displayX=319-rawY`、`displayY=rawX`**。
  2026-12-20 实测（点右侧 YES，按钮区 x=162..320, y=84..140）：
  `raw=(118,97)` → 旧公式 `display=(97,169)` → deny；新公式 `display=(222,118)` → allow。
  `raw=(121,88)` → 旧公式 `display=(88,169)` → deny；新公式 `display=(231,121)` → allow。
  若换批次方向相反，只调整 helper 顶部的镜像常量，不要在业务命中判断处补镜像。
- 审批是模态操作：新请求强制切到宠物屏并亮屏；审批期间第一次触摸直接回答，不受普通唤醒触摸抑制窗口影响。
- 串口 `[touch] raw=(...) display=(...)` 与 `[approval] ... decision=...` 可帮助确认 YES 右半屏是否映射为 `x>=160`。已用上述实机数据校准过一次；再换屏幕/批次时需重新验证。

## 6. 参考

- 官方仓库：https://github.com/Xinyuan-LilyGO/T-Display-S3
- 官方文档：https://wiki.lilygo.cc/zh/products/t-display-series/t-display-s3/quick-start.html
