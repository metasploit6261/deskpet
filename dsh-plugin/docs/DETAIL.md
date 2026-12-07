# DeskPet 状态桥

把 DeepSeek Harness 里 agent 的活动状态写成一个小文件，桌面宠物（LILYGO T-Display-S3）的守护进程读它来决定「敲键盘 / 站着 / 睡觉」。

## 它做什么

- 订阅 Harness 的通知型事件（`agent/created`、`agent/status`、`turn/start`、`turn/end`、`assistant/message`、`tool/result`）
- 收到「开始干活」类事件 → 写 `busy: true`
- 收到 `turn/end` → 立刻写 `busy: false`
- 3 秒收不到任何事件 → 自动回落为空闲（防止卡在 busy）
- 输出文件：`~/.dsh/deskpet-state.json`

```json
{ "busy": true, "updatedAt": "2026-12-07T13:20:11.000Z", "updatedAtMs": 1765113611000, "lastEvent": "assistant/message", "pid": 12345, "version": 1 }
```

## 它不做什么

- 不修改任何 agent 行为：只读事件，从不抛异常，从不改写参数
- 不写 session 事件、不改 prompt、不动工具权限
- 不联网

## 使用

安装并启用后无需操作。守护进程（`host/nus_client.py --dsh`）会优先读取这个文件；文件不存在或过旧时自动退回「文件活动推断」模式。

## 限制

- 只有 Host 侧事件，看不到子 agent 的独立进程（跨进程不共享）
- 事件名依赖当前 Harness 版本；升级后若事件改名，会退化为「推断模式」而不是报错
- 插件卸载时会把状态置为空闲
