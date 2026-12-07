# DSH 状态桥插件（@local/deskpet-bridge）

桌宠需要知道「AI 现在是不是在干活」。靠轮询会话文件只能推断（10 秒窗口、会抖），
所以做了一个 DSH 插件，直接订阅 agent 事件，把状态写到一个小文件。

## 数据流

```
Harness agent 事件
   ↓  (agent/assistant-stream 等)
插件 @local/deskpet-bridge
   ↓  写 ~/.dsh/deskpet-state.json（每 2 秒心跳）
守护进程 nus_client.py --dsh
   ↓  每轮循环读一次
BLE → 板子（敲键盘 / 站立 / 睡觉）
```

## 状态文件格式

```json
{
  "busy": true,
  "updatedAt": "2026-12-07T13:22:27.000Z",
  "updatedAtMs": 1765113747000,
  "lastEvent": "agent/assistant-stream",
  "pid": 9340,
  "version": 1
}
```

守护进程的判断规则：

| 情况 | 处理 |
|---|---|
| 文件存在且 25 秒内更新过 | **信任它**（`busy` 直接决定工作状态） |
| 文件不存在 / 过期 | 退回「文件活动推断」模式 |

这样插件被禁用、卸载、或 Harness 关掉时，桌宠不会卡死，只会降级。

## 安装位置

```
D:\大肥鱼\deskpet\dsh-plugin\          ← 源码（已安装为 link，改完 toggle 一下生效）
```

插件在 **Plugins** 面板里显示为「DeskPet 状态桥」，可随时禁用或删除。

## 实现要点

- **纯观察**：只读事件，从不抛异常、不改参数；waterfall 事件原样透传
- **原子写**：先写 `.tmp` 再 rename，避免读到半截 JSON
- **只有状态变化才写盘**，干活期间每 2 秒刷新一次心跳
- **自愈**：15 秒收不到任何事件自动判定为空闲
- 启动时先把状态写成 idle，避免上次异常退出留下 `busy: true`

## 已知限制

- 实测只有 `agent/assistant-stream` 会到达插件；`turn/end`、`assistant/message` 属于
  session 作用域，插件根 ctx 收不到（事件日志为 0 行）
- 因此「收工」目前靠 **15 秒宽限期** 兜底，而不是精确的 turn 结束信号
- 副作用：工具调用的间隙如果超过 15 秒，会短暂显示为站立

要更精确，需要在 `agent.ctx` 或 session 作用域上挂监听——但 `agent/created` 事件
当前也没有到达插件，所以这一步留待后续版本。

## 离线自测

插件带一个可重入的状态机，可以用 `DESKPET_HOME` 指向临时目录后灌事件验证：

```powershell
$env:DESKPET_HOME = 'D:\大肥鱼\deskpet\vendor\_plugtest'
node 你的测试脚本.mjs
```
