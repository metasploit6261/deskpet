/**
 * DeskPet bridge — 把 Harness 的 agent 活动状态写到本地文件，供桌宠守护进程读取。
 *
 * 设计约束：
 *  1) 绝不改变 Harness 行为：只读事件、从不外抛异常、从不修改参数；
 *     若某个事件是 waterfall（最后一个参数是 next），原样透传。
 *  2) 状态文件用「写临时文件 + 改名」保证原子性，避免读到半截 JSON。
 *  3) 只有在状态"变化"时才写盘；高频的流式事件只刷新时间戳，不写文件。
 */

import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'

// 允许用环境变量覆盖状态文件位置（便于离线自测与自定义部署）
const HOME_DIR = process.env.DESKPET_HOME
  ? path.resolve(process.env.DESKPET_HOME)
  : path.join(os.homedir(), '.dsh')
const STATE_FILE = path.join(HOME_DIR, 'deskpet-state.json')
const STATE_TMP = STATE_FILE + '.tmp'
const EVENT_LOG = path.join(HOME_DIR, 'deskpet-events.log')

// 板子审批：插件写"待批"文件，守护进程写完"答复"文件
const APPROVAL_FILE = path.join(HOME_DIR, 'deskpet-approval.json')
const APPROVAL_ANSWER = path.join(HOME_DIR, 'deskpet-approval-answer.json')
const APPROVAL_SEEN = path.join(HOME_DIR, 'deskpet-approval-seen.json')   // 守护进程已收到请求的标记
const APPROVAL_AUDIT = path.join(HOME_DIR, 'deskpet-approval.log')
const APPROVAL_SEEN_MS = Math.max(3000, Number(process.env.DESKPET_APPROVAL_SEEN_MS) || 5000)
const APPROVAL_TIMEOUT_MS = Math.max(20000, Number(process.env.DESKPET_APPROVAL_TIMEOUT_MS) || 30000)
const APPROVAL_POLL_MS = 120

const IDLE_GRACE_MS = 10000     // 普通事件（start/chunk）后 10 秒没新事件才判空闲：盖住思考停顿
const END_COOLDOWN_MS = 8000    // 收到 end 帧后等多久再判空闲：要盖住"思考停顿"和短工具调用
const EVENT_LOG_MAX = 400       // 事件日志行数上限（只用于排查签名）

// 「开始干活」类事件
const BUSY_EVENTS = [
  'agent/assistant-stream',
  'assistant/message',
  'tool/result',
  'agent/status',
  'turn/start',
]
// 「收工」类事件
const IDLE_EVENTS = ['turn/end', 'agent/disposed']

// 高频事件不写排查日志，免得把日志刷爆
const NOISY = new Set(['tool/result'])
const STREAM_LOG_LIMIT = 0       // 流式帧不记日志（结构已确认：frame.type = start/chunk/end）
let streamLogCount = 0

let busy = false
let busyUntil = 0
let lastEvent = ''
let logLines = 0
let lastWriteAt = 0
let lastBusyAt = 0
let sawExplicitStatus = false   // 收到过 agent/status 后，流式帧只作兜底
let runningFlag = false         // agent 当前是否 running
let generatedThisRun = false    // 这一轮 running 里有没有真的生成过

function describe(value, depth = 0) {
  if (value === null) return 'null'
  const t = typeof value
  if (t === 'string') return JSON.stringify(value.length > 60 ? value.slice(0, 60) + '…' : value)
  if (t === 'number' || t === 'boolean' || t === 'undefined') return String(value)
  if (t === 'function') return 'fn'
  if (Array.isArray(value)) {
    return depth > 1 ? `Array(${value.length})` : `[${value.slice(0, 3).map(v => describe(v, depth + 1)).join(',')}]`
  }
  if (t === 'object') {
    if (depth > 1) return 'Object'
    const keys = Object.keys(value).slice(0, 8)
    return `{${keys.map(k => `${k}:${describe(value[k], depth + 1)}`).join(',')}}`
  }
  return t
}

function appendEventLog(name, args) {
  if (NOISY.has(name) && name !== 'agent/assistant-stream') return
  if (name === 'agent/assistant-stream') {
    if (streamLogCount >= STREAM_LOG_LIMIT) return
    streamLogCount++
  }
  if (logLines >= EVENT_LOG_MAX) return
  logLines++
  try {
    fs.appendFileSync(EVENT_LOG, JSON.stringify({
      t: new Date().toISOString(),
      event: name,
      argc: args.length,
      args: args.map(a => describe(a)).slice(0, 4),
    }) + '\n', 'utf8')
  } catch { /* 日志失败不影响主流程 */ }
}

function writeJsonAtomic(file, payload) {
    try {
        fs.mkdirSync(HOME_DIR, { recursive: true })
        const tmp = file + '.tmp'
        fs.writeFileSync(tmp, JSON.stringify(payload), 'utf8')
        fs.renameSync(tmp, file)
        return true
    } catch {
        return false
    }
}

function approvalAudit(id, event, detail = '') {
  try {
    fs.appendFileSync(APPROVAL_AUDIT,
      `${new Date().toISOString()}\tid=${String(id)}\tevent=${event}\t${String(detail).replace(/[\r\n\t]/g, ' ')}\n`, 'utf8')
  } catch { /* audit logging must never change approval behavior */ }
}

/**
 * 板子审批：问板子要不要放行，超时就把问题交回原来的应答者。
 *
 * 安全性：
 *  - 任何异常都不外抛（外抛会让审批 fail-closed 成 unavailable，工具全被拒）
 *  - 超时 / 答复对不上 / 请求被取消 → 一律 next()，让 GUI 照常询问
 *  - 只有明确拿到 allow / deny 才返回结果
 */
async function askBoard(req, next) {
    const id = String(req.callId || req.toolName || 'x') + '-' + Date.now().toString(36)
    const pending = {
        id,
        tool: String(req.toolName || 'tool').slice(0, 24),
        reason: String(req.reason || '').slice(0, 60),
        ts: Date.now(),
    }
    if (!writeJsonAtomic(APPROVAL_FILE, pending)) return next()

    // 先确认有人在收：守护进程读到请求后会写 seen 标记。
    // 没人收（桌宠没连/守护进程没跑）就立刻交回 GUI，避免白等 20 秒。
    const seenDeadline = Date.now() + APPROVAL_SEEN_MS
    let seen = false
    while (Date.now() < seenDeadline) {
        try {
            const s = JSON.parse(fs.readFileSync(APPROVAL_SEEN, 'utf8'))
            if (s && s.id === id) { seen = true; break }
        } catch { /* 还没人取 */ }
        if (req.signal && req.signal.aborted) break
        await new Promise(r => setTimeout(r, 100))
    }
    if (!seen) {
        approvalAudit(id, 'seen-timeout')
        try { fs.rmSync(APPROVAL_FILE, { force: true }) } catch { }
        return next()
    }

    const deadline = Date.now() + APPROVAL_TIMEOUT_MS
    let decision = null
    try {
        while (Date.now() < deadline) {
            if (req.signal && req.signal.aborted) break
            try {
                const ans = JSON.parse(fs.readFileSync(APPROVAL_ANSWER, 'utf8'))
                if (ans && ans.id === id && (ans.decision === 'allow' || ans.decision === 'deny')) {
                    decision = ans.decision
                    approvalAudit(id, `resolved-${decision}`)
                    break
                }
            } catch { /* 还没答复 */ }
            await new Promise(r => setTimeout(r, APPROVAL_POLL_MS))
        }
    } catch { /* 读失败按超时处理 */ }

    if (!decision) approvalAudit(id, req.signal && req.signal.aborted ? 'cancelled-fallback' : 'answer-timeout')

    try { fs.rmSync(APPROVAL_FILE, { force: true }) } catch { }
    try { fs.rmSync(APPROVAL_ANSWER, { force: true }) } catch { }
    try { fs.rmSync(APPROVAL_SEEN, { force: true }) } catch { }

    if (decision === 'allow') return 'allowed-once'
    if (decision === 'deny') return 'rejected'
    return next()
}

function writeState() {
  try {
    fs.mkdirSync(HOME_DIR, { recursive: true })
    fs.writeFileSync(STATE_TMP, JSON.stringify({
      busy,
      updatedAt: new Date().toISOString(),
      updatedAtMs: Date.now(),
      lastEvent,
      pid: process.pid,
      version: 1,
    }), 'utf8')
    fs.renameSync(STATE_TMP, STATE_FILE)
    lastWriteAt = Date.now()
  } catch { /* 写失败时保留上次状态，守护进程会按过期处理 */ }
}

function logTransition(from, to, name, extra) {
  try {
    fs.appendFileSync(EVENT_LOG, JSON.stringify({
      t: new Date().toISOString(),
      transition: `${from}->${to}`,
      event: name,
      ...extra,
    }) + '\n', 'utf8')
  } catch { }
}

function frameInfo(args) {
  try {
    const f = args[0]?.frame
    if (!f) return {}
    return { frame: f.type, turn: f.turn, step: f.step, attempt: f.attemptId }
  } catch {
    return {}
  }
}
function markBusy(name, extra, ttl) {
  lastBusyAt = Date.now()
  busyUntil = lastBusyAt + (ttl || IDLE_GRACE_MS)
  lastEvent = name
  if (!busy) {
    busy = true
    writeState()
    logTransition('idle', 'busy', name, extra || {})
  }
}

function markIdle(name) {
  busyUntil = 0
  lastEvent = name
  if (busy) {
    busy = false
    writeState()
    logTransition('busy', 'idle', name, {})
  }
}

/** 在一个 ctx 上挂监听，返回清理函数。任何异常都不外抛。 */
function attach(ctxLike, disposers) {
  if (!ctxLike || typeof ctxLike.on !== 'function') return
  const names = [...BUSY_EVENTS, ...IDLE_EVENTS, 'agent/created']
  for (const name of names) {
    try {
      const off = ctxLike.on(name, (...args) => {
        const maybeNext = args[args.length - 1]
        try {
          appendEventLog(name, args)
          if (name === 'agent/status') {
            // 权威信号：status = running | idle
            const st = args[0]?.status
            sawExplicitStatus = true
            if (st === 'running') {
              runningFlag = true
              generatedThisRun = false      // 还没看到真正的生成
              // 注意：这里【不】点亮，等第一个流式帧再说
            } else if (st === 'idle') {
              runningFlag = false
              generatedThisRun = false
              markIdle('agent/status:idle')
            } else if (st) {
              runningFlag = true
            }
          } else if (name === 'agent/created') {
            // 顺带把监听挂到该 agent 自己的 ctx 上，覆盖 session 作用域的事件
            try {
              const agent = args.find(a => a && typeof a === 'object' && a.ctx)
              if (agent && agent.ctx !== ctxLike) attach(agent.ctx, disposers)
            } catch { }
            // agent 创建本身不算"干活"
          } else if (IDLE_EVENTS.includes(name)) {
            markIdle(name)
          } else if (name === 'agent/assistant-stream') {
            const t = args[0]?.frame?.type
            if (t === 'end') {
              if (!sawExplicitStatus) {
                busyUntil = Date.now() + END_COOLDOWN_MS
                lastEvent = 'assistant/end'
              }
            } else {
              // 看到真正的生成（start/chunk）才算"在干活"
              generatedThisRun = true
              markBusy(name, frameInfo(args), 10 * 60 * 1000)
            }
          } else {
            markBusy(name, {})
          }
        } catch { /* 自愈 */ }
        if (typeof maybeNext === 'function') {
          try { return maybeNext() } catch { return undefined }
        }
        return undefined
      })
      if (typeof off === 'function') disposers.push(off)
    } catch { /* 事件不存在时跳过 */ }
  }
}

export function apply(ctx) {
  busy = false
  busyUntil = 0
  runningFlag = false
  generatedThisRun = false
  lastEvent = 'plugin-start'
  writeState()
  try { fs.writeFileSync(EVENT_LOG, '', 'utf8') } catch { }

  const disposers = []
  attach(ctx, disposers)

  // 审批 waterfall：板子能应答就由板子决定，否则原样交回 GUI。
  // 注意这个监听必须永不外抛：抛异常会让审批 fail-closed，工具全部被拒。
  try {
    ctx.on('approval/request', async (req, next) => {
      try {
        return await askBoard(req, next)
      } catch {
        try { return await next() } catch { return 'unavailable' }
      }
    })
  } catch { /* 该版本没有审批服务时跳过 */ }

  const timer = setInterval(() => {
    // 注意：不管忙闲都要写心跳。否则空闲一段时间后状态文件"过期"，
    // 守护进程会以为插件挂了、退回"文件活动推断"，从而把后台写盘误判成干活。
    if (busy) {
      if (!runningFlag && Date.now() - lastBusyAt > 10000) {
        markIdle('no-longer-running')      // 漏收 idle 事件时的安全网
        return
      }
      if (Date.now() > busyUntil) {
        markIdle('idle-timeout')
        return
      }
    }
    if (Date.now() - lastWriteAt > 2000) writeState()
  }, 500)
  if (typeof timer.unref === 'function') timer.unref()

  try {
    ctx.effect(() => () => {
      try { clearInterval(timer) } catch { }
      for (const off of disposers) {
        try { off() } catch { }
      }
      markIdle('plugin-stop')
    })
  } catch { /* 老版本没有 effect 时忽略 */ }
}
