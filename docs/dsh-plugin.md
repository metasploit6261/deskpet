# DSH 状态桥插件（@local/deskpet-bridge）

## 板端授权排障

审批默认等待守护进程确认接收 5 秒，等待板端答复 30 秒；可用 `DESKPET_APPROVAL_SEEN_MS` 与
`DESKPET_APPROVAL_TIMEOUT_MS` 调整（下限分别为 3 秒和 20 秒）。仅收到匹配请求 ID 的明确
`allow` 才返回 `allowed-once`，明确 `deny` 才返回 `rejected`；超时、取消或文件异常仍回到
原 GUI 应答链路。

守护进程把请求接收与板端回执追加到 `~/.dsh/deskpet-approval.log`，每行含时间、请求 ID、事件和工具/决定。
排查时用同一个 ID 比较日志、守护进程的「板子审批: 允许/拒绝」输出与 Harness 最终结果。
板端串口同时打印触摸原始坐标、rotation(3) 映射坐标和最终 allow/deny；先校准四角，再验证 YES 位于显示坐标右半边。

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

## 精确的「收工」信号（实测确认）

`agent/assistant-stream` 的载荷结构是：

```js
{ frame: { type: 'start' | 'chunk' | 'end', attemptId, revision, turn, step }, agent: { ... } }
```

`frame.type === 'end'` 表示**这一次生成结束**。插件据此在 **2.5 秒后**判定空闲，
而不是等 15 秒超时：

| 事件 | 处理 |
|---|---|
| `frame.type = 'start'` / `'chunk'` | `busy = true` |
| `agent/status: idle` | **立即** `busy = false` |
| `agent/status: running` 但从未产生流式帧 | 视为后台维护，**不点亮** |

冷却时间存在的理由：`end` 之后可能紧接工具调用、思考和下一轮 `start`，
立刻置空闲会让桌宠在"思考 → 出字 → 调工具"之间反复闪。
8 秒的取值覆盖了常见的思考停顿与短工具调用，代价是真正收工后还会多敲 8 秒。
调 `END_COOLDOWN_MS` 可权衡"跟手"与"稳定"。

## 已知限制

- 实测只有 `agent/assistant-stream` 会到达插件；`turn/end`、`assistant/message` 属于
  session 作用域，插件根 ctx 收不到（事件日志为 0 行）
- 所以「整轮结束」仍然推断自「最后一次 end 帧 + 冷却」，不是 turn 级别的精确信号
- 副作用：工具调用间隙如果超过 2.5 秒，桌宠会短暂站立（看起来像"它在等工具返回"）

要更精确，需要在 `agent.ctx` 或 session 作用域上挂监听——但 `agent/created` 事件
当前也没有到达插件，所以这一步留待后续版本。

## 离线自测

插件带一个可重入的状态机，可以用 `DESKPET_HOME` 指向临时目录后灌事件验证：

```powershell
$env:DESKPET_HOME = 'D:\大肥鱼\deskpet\vendor\_plugtest'
node 你的测试脚本.mjs
```

## 累计 token（自蓝牙连接起）

板子顶部那一行 `TOK` 显示的是**本次连接以来消耗的 token 总数**，数据来源不是我们的代理，
而是 DSH 自己的用量账本 `~/.dsh/.dshw-usage.json`：

```json
{ "events": [ { "ts": 1796652162003, "model": "deepseek-flash", "cost": 0.0877, "tokens": 3322807 } ] }
```

守护进程在建立 BLE 连接时记下 `connect_ms`，之后每轮把
`sum(tokens where ts >= connect_ms)` 推给板子，同时用一个 `q` 字段附带请求次数。

显示做了缩写，避免撑爆一行：`TOK 46.9M`、`TOK 860.3K`、`TOK 512`。

**为什么不用代理统计**：DSH 走的是自己的 API 通道，不经过我们本地代理，
代理只有把它设成 base_url 时才能看到请求。而用量账本是 DSH 自己写的，最准。
