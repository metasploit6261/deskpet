# Clawd 播片素材（assets/clawd）

来源于 `reference/physics-clawd-pet/skins/clawd/` 的官方演示动画，由
`scripts/make_desktop_clips.py` 统一处理生成。

## 内容

| 名称 | 来源 | 帧数 | 时长 | 用途 |
|---|---|---|---|---|
| `dangle` | `gif/clawd-dangle.gif` | 72 | 3.6s | 被拎起来甩 |
| `sleep` | `gif/clawd-sleep.gif` | 136 | 6.8s | 睡觉 |
| `tumble` | `gif/clawd-tumble.gif` | 16 | 1.0s | 抛出后翻滚 |
| `zap` | `gif/clawd-zap.gif` | 45 | 1.5s | 报错电击（一次性）|
| `look` | `gif/clawd-look.gif` | 6 | 2.9s | 东张西望（暂未接入）|
| `jump` | `gif/clawd-jump.gif` | 12 | 0.9s | 跳一下（暂未接入）|
| `parachute` | `gif/clawd-parachute.gif` | 90 | 4.5s | 降落伞（暂未接入）|
| `umbrella` | `gif/clawd-umbrella.gif` | 66 | 3.3s | 掏错伞（暂未接入）|
| `ghost` | `clips/ghost.gif`（CC BY 4.0）| 16 | 2.3s | 彩蛋（暂未接入）|
| `typing` | `vendor/clawd-gif/clawd-typing.gif`（官方 Clawd）| 45 | 3.15s | **AI 干活时敲电脑**（240×208，循环）|

## 处理步骤（make_desktop_clips.py）

1. 带米色背景/地面线的帧（look/jump/tumble/zap）用颜色阈值抠成透明底
2. 自动去掉演示录屏里带进来的鼠标指针（白色箭头 + 深灰描边）
3. 所有帧统一裁到 **240×168**，角色（橘色身体）用中位宽度缩放到 **144px**，
   包围盒底边中点对齐到画布 (120, 168)
4. 逐帧输出为 PNG，并写 `clips.json`（每帧的毫秒延时）

重新生成（仓库根目录）：

```powershell
python scripts/make_desktop_clips.py
```

## 许可（重要）

- 引擎代码是 MIT（见 `reference/physics-clawd-pet/LICENSE`）
- **Clawd 形象是同人作品，形象权利归 Anthropic，不在 MIT 许可范围内**
  （见 `reference/physics-clawd-pet/skins/clawd/README.md`）
- `ghost` 来自 Clawd 400 by 风花叶，**CC BY 4.0**，需署名

本项目用于校内竞赛（非商用）；如果公开分发或商用，请先确认 Anthropic 的品牌使用规范。

> `typing` 来自 vendor 的官方 Clawd 动画（不入 git 的第三方素材），画布 240×208：
> 为装下“代码窗口 + 键盘”且不缩小角色，向上借用了窗口头顶的 46px 空间。