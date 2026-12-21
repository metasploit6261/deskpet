# 第三方素材与许可说明（NOTICE）

本项目使用了以下第三方/开源内容，感谢原作者：

## physics-clawd-pet（MIT License）
- 仓库：https://github.com/Ramirez0291/physics-clawd-pet
- Copyright (c) 2026 Rami0291，MIT License（完整文本见 `reference/physics-clawd-pet/LICENSE`）
- 用途：
  - 桌面端播片素材：`dangle` / `tumble` / `sleep` / `zap` / `look` / `jump` / `parachute` / `umbrella` / `ghost`
  - 物理参数与算法参考：`throw.ts` 的速度采样（80ms 最小二乘）、`params.ts` 的 `DEFAULT_TUNING`（gravity 2600、floorRestitution 0.38、floorFriction 0.70 等）
- 说明：该仓库的 Clawd 皮肤是同人作品，Clawd 形象权利归 Anthropic，**不在 MIT 许可范围内**；
  `clips/ghost.gif` 来自 Clawd 400 by 风花叶，**CC BY 4.0**。本项目用于校内非商业竞赛。

## Clawd 官方动画（clawd-on-desk 素材）
- 固件 `firmware/src/pet_states.h` 的 7 套状态动画、桌面端 `assets/clawd/typing/` 来自 clawd-on-desk 的官方 Clawd GIF（本地 `vendor/clawd-gif/`）。
- Clawd 形象权利归 Anthropic；仅用于本项目展示。

## 开发板与驱动库
- LILYGO T-Display-S3 仓库/示例：https://github.com/Xinyuan-LilyGO/T-Display-S3
- TFT_eSPI、TouchLib、OneButton、ESP32 BLE Arduino：遵循各自的上游许可。

## 其他
- 易拉宝使用了东南大学官方校徽（原图未作修改，仅用于校内赛事）。
- `reference/physics-clawd-pet/` 的完整代码未打入本压缩包（体积 60MB），可通过上面的 GitHub 地址获取。
