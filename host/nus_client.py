#!/usr/bin/env python3
"""
桌宠 · PC 端数据守护（最小版）

作用：扫描并连接板子的 BLE 外设（Nordic UART Service），
      每秒钟把一条 JSON 推过去，板子屏幕实时显示。

用法：
    pip install bleak
    python nus_client.py            # 发假数据（默认，用来验证链路）
    python nus_client.py --scan     # 只扫描，看看能不能发现 DeskPet
    python nus_client.py --real     # 发真实 CPU（需要 psutil），token 仍是假的

协议（与 docs/team-plan.md 一致）：
    {"v":1,"t":已用token,"l":额度,"c":CPU%,"s":"状态"}
    状态取值：idle / think / tool / err / done
命令：
    python nus_client.py --cmd pause    # 让桌宠暂停
"""

import argparse
import asyncio
import json
import os
import random
import sys
import time
import urllib.request

try:
    from ai_apps import AppWatcher          # 与本文件同目录
except Exception:                            # 缺文件时降级为"不监视其它应用"
    AppWatcher = None

try:
    from codex_source import CodexSource     # ChatGPT 桌面版会话日志
except Exception:
    CodexSource = None

SERVICE_UUID = "6E400001-B5A3-F393-E0A9-E50E24DCCA9E"
CHAR_RX_UUID = "6E400002-B5A3-F393-E0A9-E50E24DCCA9E"  # PC -> 板子
CHAR_TX_UUID = "6E400003-B5A3-F393-E0A9-E50E24DCCA9E"  # 板子 -> PC
DEVICE_NAME = "DeskPet"

STATES = ["Content", "Energetic", "Tired", "Sleepy"]
DSH_BUSY_WINDOW = 10.0   # DSH 文件多久没动就认为它闲下来了
DESKPET_STATE_FILE = os.path.expanduser("~/.dsh/deskpet-state.json")
DESKPET_APPROVAL = os.path.expanduser("~/.dsh/deskpet-approval.json")
DESKPET_APPROVAL_ANSWER = os.path.expanduser("~/.dsh/deskpet-approval-answer.json")
DESKPET_APPROVAL_SEEN = os.path.expanduser("~/.dsh/deskpet-approval-seen.json")
DESKPET_APPROVAL_LOG = os.path.expanduser("~/.dsh/deskpet-approval.log")
_approval_logged_ids = set()


def approval_log(event: str, req_id: str, detail: str = "") -> None:
    """Append a timestamped audit line without affecting the approval path."""
    try:
        os.makedirs(os.path.dirname(DESKPET_APPROVAL_LOG), exist_ok=True)
        stamp = time.strftime("%Y-%m-%dT%H:%M:%S%z")
        with open(DESKPET_APPROVAL_LOG, "a", encoding="utf-8") as fp:
            fp.write(f"{stamp}\tid={req_id}\tevent={event}\t{detail}\n")
    except Exception:
        pass
DSH_USAGE_FILE = os.path.expanduser("~/.dsh/.dshw-usage.json")   # DSH 自己的用量账本
DESKPET_STATE_MAX_AGE = 25.0   # 状态文件多久没刷新就认为插件没在跑
IDLE_SLEEP_AFTER = 90.0   # 连续多少秒没有任何活动才进入 Sleepy


def log(msg: str) -> None:
    print(f"[{time.strftime('%H:%M:%S')}] {msg}", flush=True)


def _dev_name(dev, adv) -> str:
    """不同 bleak 版本取名字的方式不一样，这里统一一下。"""
    name = None
    if adv is not None:
        name = getattr(adv, "local_name", None)
    if not name:
        name = getattr(dev, "name", None)
    return name or ""


def _dev_uuids(adv) -> list:
    if adv is None:
        return []
    return [str(u).lower() for u in (getattr(adv, "service_uuids", None) or [])]


def _is_target(dev, adv) -> bool:
    if _dev_name(dev, adv) == DEVICE_NAME:
        return True
    return SERVICE_UUID.lower() in _dev_uuids(adv)


async def _discover(timeout: float):
    """返回 [(device, adv_or_None)]，兼容新旧 bleak。"""
    from bleak import BleakScanner

    try:
        result = await BleakScanner.discover(timeout=timeout, return_adv=True)
        return list(result.values())  # dict: address -> (device, adv)
    except TypeError:
        devs = await BleakScanner.discover(timeout=timeout)
        return [(d, None) for d in devs]


async def scan(timeout: float = 8.0):
    log(f"扫描 {timeout} 秒，找名为 {DEVICE_NAME} 的设备…")
    items = await _discover(timeout)
    found = False
    for dev, adv in items:
        name = _dev_name(dev, adv)
        rssi = getattr(adv, "rssi", None) if adv else getattr(dev, "rssi", "?")
        mark = "[OK]" if _is_target(dev, adv) else "   "
        print(f"   {mark} {name or '(无名)'!r:30s} {dev.address}  rssi={rssi}", flush=True)
        if _is_target(dev, adv):
            found = True
    print(f"   共发现 {len(items)} 个设备")
    if not found:
        log("没找到 DeskPet。检查：板子是否在跑带 BLE 的固件 / 电脑蓝牙是否打开 / 是否被别的设备占用")
    return found


def fake_payload(step: int) -> dict:
    """假数据：token 缓慢增长，CPU 随机抖动，状态轮换。"""
    return {
        "v": 1,
        "t": 12000 + step * 137,
        "l": 200000,
        "c": random.randint(5, 85),
        "s": STATES[(step // 8) % len(STATES)],
    }


def dsh_signature():
    """DSH 的活动指纹：会话缓存 / 回合计数 / 会话日志的（路径, mtime, 大小）。

    实测 DSH 不是逐字写盘，而是每次工具调用或回合边界才更新，
    所以只能"指纹变了 → 说明它在干活"，再用时间窗口衰减。
    """
    base = os.path.expanduser("~/.dsh")
    sig = []
    try:
        cache_dir = os.path.join(base, "storages", "session_projcache", "sessions")
        files = [os.path.join(cache_dir, f) for f in os.listdir(cache_dir) if f.endswith(".json")]
        if files:
            newest = max(files, key=os.path.getmtime)
            st = os.stat(newest)
            sig.append((newest, st.st_mtime, st.st_size))
    except Exception:
        pass
    try:
        turn = os.path.join(base, ".dshw-turn.json")
        st = os.stat(turn)
        sig.append((turn, st.st_mtime, st.st_size))
    except Exception:
        pass
    return sig


DAEMON_VERSION = 3          # 3 = 支持插件状态 + 状态文件
STATUS_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "daemon-status.json")


def write_status(connected: bool, note: str = "", state: str = "", source: str = "", tokens: int = -1, app: str = "") -> None:
    """把链路真实状态写给 doctor.py，避免"扫不到 = 没连上"的误判。"""
    tmp = STATUS_FILE + ".tmp"
    try:
        with open(tmp, "w", encoding="utf-8") as fp:
            json.dump({
                "connected": connected,
                "version": DAEMON_VERSION,
                "note": note,
                "state": state,
                "source": source,
                "tokens": tokens,
                "app": app,
                "pid": os.getpid(),
                "updatedAtMs": int(time.time() * 1000),
            }, fp, ensure_ascii=False)
        # 原子替换。Windows 上读方正持有句柄时会失败，重试几次；
        # 仍失败就退回直接覆盖（小文件，风险可接受），保证状态不会停更。
        replaced = False
        for _ in range(5):
            try:
                os.replace(tmp, STATUS_FILE)
                replaced = True
                break
            except PermissionError:
                time.sleep(0.02)
        if not replaced:
            # 宁可这次不更新（旧数据只差一秒），也不要退化成直接覆盖而写坏文件
            os.remove(tmp)
    except Exception:
        try:
            os.remove(tmp)
        except Exception:
            pass

def dsh_session_tokens():
    """当前会话的累计 token 总数（实时，来自会话投影缓存）。

    缓存里有 tokenUsage.totals，每次请求结束就更新，比 .dshw-usage.json 及时得多。
    返回 None 表示读不到。
    """
    try:
        cache_dir = os.path.expanduser("~/.dsh/storages/session_projcache/sessions")
        files = [os.path.join(cache_dir, f) for f in os.listdir(cache_dir) if f.endswith(".json")]
        if not files:
            return None
        newest = max(files, key=os.path.getmtime)
        with open(newest, encoding="utf-8") as fp:
            data = json.load(fp)
        totals = data["record"]["rows"]["tokenUsage"]["val"]["totals"]
        return (int(totals.get("uncachedInputTokens", 0))
                + int(totals.get("outputTokens", 0))
                + int(totals.get("cacheReadTokens", 0)))
    except Exception:
        return None


def dsh_tokens_since(since_ms: float):
    """统计"某个时刻之后"消耗的 token 数（DSH 自己的用量账本）。

    返回 (tokens, 请求数)；文件读不到时返回 (None, 0)。
    """
    try:
        with open(DSH_USAGE_FILE, encoding="utf-8") as fp:
            data = json.load(fp)
        total = 0
        count = 0
        for evt in data.get("events", []):
            ts = evt.get("ts")
            if isinstance(ts, (int, float)) and ts >= since_ms:
                total += int(evt.get("tokens", 0) or 0)
                count += 1
        return total, count
    except Exception:
        return None, 0


def pending_approval():
    """读插件写下的待批请求；没有则返回 None。"""
    try:
        with open(DESKPET_APPROVAL, encoding="utf-8") as fp:
            data = json.load(fp)
        # 超过 30 秒的旧请求不再展示（大概率插件已经超时收回了）
        if time.time() * 1000.0 - float(data.get("ts", 0)) > 30000:
            rid = str(data.get("id", ""))
            if rid and rid not in _approval_logged_ids:
                approval_log("expired-before-board", rid)
                _approval_logged_ids.add(rid)
            return None
        rid = str(data.get("id", ""))
        if rid and rid not in _approval_logged_ids:
            approval_log("request-seen-by-daemon", rid, str(data.get("tool", "")))
            _approval_logged_ids.add(rid)
        # 标记"我收到了"：插件据此确认有人在收，否则它 3 秒后就交回 GUI
        try:
            with open(DESKPET_APPROVAL_SEEN, "w", encoding="utf-8") as fp:
                json.dump({"id": data.get("id", ""), "ts": int(time.time() * 1000)}, fp)
        except Exception:
            pass
        return data
    except Exception:
        return None


def answer_approval(req_id: str, allow: bool) -> None:
    """把板子的决定写回给插件（原子写）。"""
    tmp = DESKPET_APPROVAL_ANSWER + ".tmp"
    try:
        with open(tmp, "w", encoding="utf-8") as fp:
            json.dump({"id": req_id, "decision": "allow" if allow else "deny",
                       "ts": int(time.time() * 1000)}, fp)
        os.replace(tmp, DESKPET_APPROVAL_ANSWER)
        approval_log("board-answer", req_id, "allow" if allow else "deny")
    except Exception:
        pass

def dsh_plugin_state():
    """读 DeskPet 插件写的状态文件。

    返回 True/False 表示忙/闲；返回 None 表示"插件不可用"（没装、没启用、
    或文件太久没更新），此时调用方退回"文件活动推断"。
    """
    try:
        with open(DESKPET_STATE_FILE, encoding="utf-8") as fp:
            data = json.load(fp)
        age = (time.time() * 1000.0 - float(data.get("updatedAtMs", 0))) / 1000.0
        if age > DESKPET_STATE_MAX_AGE:
            # 文件在、但心跳停了：按"空闲"处理，【不要】退回推断模式。
            # 推断模式会把 DSH 的后台写盘误判成干活，出现"任务结束又复活"。
            return False
        return bool(data.get("busy"))
    except Exception:
        return None


def real_cpu() -> int:
    try:
        import psutil  # pip install psutil
        return int(psutil.cpu_percent(interval=None))
    except Exception:
        return -1


def fetch_stats(url: str, timeout: float = 2.0):
    """从 ai_proxy.py 拉一次累计用量，拉不到返回 None。"""
    try:
        with urllib.request.urlopen(url, timeout=timeout) as r:
            return json.loads(r.read().decode())
    except Exception:
        return None


def _ask_blocking(url: str, key: str, model: str, prompt: str) -> None:
    body = json.dumps({
        "model": model,
        "messages": [{"role": "user", "content": prompt}],
        "stream": False,          # 流式响应不带 usage，代理统计不到 token
    }).encode()
    headers = {"Content-Type": "application/json"}
    if key:
        headers["Authorization"] = f"Bearer {key}"
    req = urllib.request.Request(url, data=body, headers=headers, method="POST")
    with urllib.request.urlopen(req, timeout=120) as r:
        data = r.read()
    try:
        usage = json.loads(data).get("usage") or {}
        log(f"AI 回复完成，用量 {usage.get('total_tokens', '?')} tokens")
    except Exception:
        log("AI 回复完成（无法解析用量）")


async def run(args):
    """入口：--scan 单次扫描；否则连一次（或 daemon 模式下永远重连）。"""
    if args.scan:
        await scan()
        return

    attempt = 0
    while True:
        attempt += 1
        try:
            await run_session(args)
            if not args.daemon:
                return
            log("会话结束，准备重连…")
        except KeyboardInterrupt:
            raise
        except SystemExit:
            raise
        except Exception as e:
            log(f"会话异常（第 {attempt} 次）：{type(e).__name__}: {e}")
        if not args.daemon:
            return
        await asyncio.sleep(3)


async def ask_ai(args):
    """按键触发的真实请求：必须走代理地址，token 才会被统计进 /stats。"""
    try:
        await asyncio.to_thread(_ask_blocking, args.ask_url, args.ask_key,
                                args.ask_model, args.ask_prompt)
    except Exception as e:
        log(f"[!] AI 请求失败: {type(e).__name__}: {e}")


async def run_session(args):
    from bleak import BleakClient, BleakScanner

    # 先找设备，优先按名字/服务 UUID；找不到就报错退出
    device = await BleakScanner.find_device_by_filter(_is_target, timeout=15.0)
    if device is None:
        log(f"没找到 {DEVICE_NAME}")
        if args.daemon:
            return          # 交给外层重试
        sys.exit(1)

    log(f"找到 {device.name or device.address} ({device.address})，连接中…")

    disconnected = asyncio.Event()
    ack_event = asyncio.Event()
    key_event = asyncio.Event()
    touch_ts = {"t": 0.0}      # 板子报告"被摸醒"的时间戳
    last_ack = {"text": ""}
    work_until = 0.0          # 模拟"AI 干活"到什么时候

    def on_disconnect(client):
        log("连接断开")
        write_status(False, "disconnected")
        disconnected.set()

    def on_notify(_char, data: bytearray):
        text = data.decode("utf-8", "replace")
        log(f"<- 板子: {text}")
        if '"ack"' in text:
            last_ack["text"] = text
            ack_event.set()
        # 板子上的 KEY 键被按下 → 触发一次 AI 请求
        if '"evt":"key"' in text.replace(" ", ""):
            key_event.set()
        # 板子对审批的答复
        if '"evt":"approval"' in text.replace(" ", ""):
            try:
                evt = json.loads(text)
                rid = evt.get("id", "")
                ok = bool(evt.get("ok", 0))
                if rid:
                    answer_approval(rid, ok)
                    log(f"板子审批: {'允许' if ok else '拒绝'} ({rid[:20]})")
            except Exception:
                pass
        # 睡着时被摸了一下 → 立刻当作"有活动"
        if '"evt":"touch"' in text.replace(" ", ""):
            touch_ts["t"] = time.time()

    async with BleakClient(device, disconnected_callback=on_disconnect) as client:
        log(f"已连接（bleak 报告的 MTU={client.mtu_size}，Windows 上这个数字常常不准）")
        write_status(True, "ble connected")
        connect_ms = time.time() * 1000.0   # 从这一刻开始累计 token
        baseline_tokens = dsh_session_tokens()   # 连接瞬间的会话累计值
        # ChatGPT 桌面版：读它的会话日志（精确状态 + token）
        codex_src = None
        codex_baseline = None
        if args.codex and CodexSource is not None:
            codex_src = CodexSource()
            st0 = codex_src.poll()
            codex_baseline = st0["tokens"]
            log(f"已接入 ChatGPT 桌面版日志（基线 token={codex_baseline}）")
        # 其它 AI 应用（ChatGPT 等）：没有事件接口，只能看进程 I/O 与 CPU
        app_watcher = None
        if args.apps and AppWatcher is not None:
            names = [s.strip().lower() for s in args.apps.split(",") if s.strip()]
            if names:
                app_watcher = AppWatcher(names)
                log(f"同时监视应用: {', '.join(names)}")
        sent_tokens = 0
        sent_requests = 0
        await client.start_notify(CHAR_TX_UUID, on_notify)

        # 握手自检：发一条 ping，等板子回 ack。能收到 ack 才说明“写”这条路是通的
        try:
            await client.write_gatt_char(
                CHAR_RX_UUID, json.dumps({"cmd": "ping"}).encode(), response=True
            )
            await asyncio.wait_for(ack_event.wait(), timeout=3.0)
            log(f"[OK] 握手成功，双向链路正常：{last_ack['text']}")
        except asyncio.TimeoutError:
            log("[!] 3 秒内没收到回执：写入可能被截断（MTU 太小），或固件没响应命令")
        except Exception as e:
            log(f"[!] 握手失败：{e}")

        if args.cmd:
            payload = json.dumps({"cmd": args.cmd}).encode()
            await client.write_gatt_char(CHAR_RX_UUID, payload, response=False)
            log(f"-> 命令: {payload.decode()}")
            await asyncio.sleep(1.5)
            return

        step = 0
        prev_errors = 0
        prev_tokens = 0
        last_ok = 0.0
        last_activity = time.time()   # 最近一次有活动的时间
        prev_sig = dsh_signature() if args.dsh else None   # 先取一次基线，避免"一启动就算在干活"
        last_dsh_change = 0.0
        was_working = False
        warned_no_proxy = False
        while not disconnected.is_set():
            # ---- KEY 键事件：真实请求 或 模拟干活 ----
            if key_event.is_set():
                key_event.clear()
                if args.ask_url:
                    log("KEY 按下 -> 向 AI 发起真实请求")
                    asyncio.create_task(ask_ai(args))
                else:
                    log("KEY 按下（未配置 --ask-url，不触发请求，只当作用户活动）")
                    last_activity = time.time()

            if touch_ts["t"] > last_activity:
                last_activity = touch_ts["t"]
            # 优先读插件写的真实状态；插件不可用时退回"文件活动推断"
            plugin_busy = dsh_plugin_state() if args.dsh else None
            if plugin_busy is not None:
                working = plugin_busy or time.time() < work_until
                source = "plugin"
            else:
                if args.dsh:
                    sig = dsh_signature()
                    if sig != prev_sig:
                        prev_sig = sig
                        last_dsh_change = time.time()
                working = time.time() < work_until or (
                    args.dsh and (time.time() - last_dsh_change) < DSH_BUSY_WINDOW)
                source = "infer"

            # 其它 AI 应用是否在生成：并进 working（任一来源在忙就算忙）
            app_active, app_name, app_info = (False, "", {})
            # 有精确日志源（ChatGPT 的 rollout 日志）时，不再使用 I/O 推断：
            # 后者在应用空闲时也会偶发尖峰，会造成"任务结束后又亮几秒"。
            if app_watcher is not None and not args.codex:
                try:
                    app_active, app_name, app_info = app_watcher.poll()
                except Exception:
                    app_active = False
            if app_active:
                working = True

            # ChatGPT 桌面版：日志说它在跑就是真在跑
            codex_delta = None
            codex_running = False
            if codex_src is not None:
                try:
                    cst = codex_src.poll()
                    codex_running = bool(cst.get("running"))
                    if cst.get("tokens") is not None:
                        if codex_baseline is None or cst["tokens"] < codex_baseline:
                            codex_baseline = cst["tokens"]
                        codex_delta = max(0, cst["tokens"] - codex_baseline)
                    if codex_running:
                        working = True
                except Exception:
                    pass
            # 关键：正在干活时也算"有活动"，否则窗口一过就会直接掉进 Sleepy
            if working:
                last_activity = time.time()

            # 忙/闲切换时打一行日志，方便对着板子核对时序
            if working != was_working:
                was_working = working
                log("DSH 状态 -> " + ("干活中" if working else "空闲"))

            if args.proxy:
                st = fetch_stats(args.proxy_url)
                cpu = real_cpu()
                if cpu < 0:
                    cpu = 0
                now = time.time()
                if st is None:
                    # 代理没开：退回假 token，但情绪仍然按真实规则算
                    # （之前这里是轮换四种状态，导致"空闲 90 秒才睡"的规则根本不生效）
                    if not warned_no_proxy:
                        log("[!] 连不上代理，先用假 token 跑着（要真 token 请启动 start_proxy.bat）")
                        warned_no_proxy = True
                    if working:
                        mood = "Energetic"
                    elif now - last_activity > IDLE_SLEEP_AFTER:
                        mood = "Sleepy"
                    elif cpu > 70:
                        mood = "Tired"
                    else:
                        mood = "Content"
                    data = {"v": 1, "t": 12000 + step * 137, "l": 200000,
                            "c": cpu, "s": mood}
                else:
                    warned_no_proxy = False
                    # 情绪词表见 docs/team-plan.md 2.7：映射只在这里做一次
                    if working or st.get("in_flight", 0) > 0:
                        mood = "Energetic"          # 干活
                    elif st.get("errors", 0) > prev_errors:
                        mood = "Anxious"            # 出错
                    elif now - last_ok < 3.0:
                        mood = "Content"            # 刚干完活，得意一下
                    elif now - last_activity > IDLE_SLEEP_AFTER:
                        mood = "Sleepy"             # 长时间没人理才睡
                    elif cpu > 70:
                        mood = "Tired"              # 机器忙，它也累
                    else:
                        mood = "Content"            # 常态：站着
                    if st.get("total_tokens", 0) > prev_tokens:
                        last_ok = now
                        last_activity = now
                        prev_tokens = st.get("total_tokens", 0)
                    prev_errors = st.get("errors", 0)
                    data = {
                        "v": 1,
                        "t": st.get("total_tokens", 0),
                        "l": -1,
                        "c": cpu,
                        "s": mood,
                    }
            else:
                # 不带 --proxy 的纯假数据模式：情绪也按同一套规则算
                cpu = 0
                if args.real:
                    c = real_cpu()
                    if c >= 0:
                        cpu = c
                now = time.time()
                if working:
                    mood = "Energetic"
                elif now - last_activity > IDLE_SLEEP_AFTER:
                    mood = "Sleepy"
                elif cpu > 70:
                    mood = "Tired"
                else:
                    mood = "Content"
                data = {"v": 1, "t": 12000 + step * 137, "l": 200000,
                        "c": cpu, "s": mood}
            # 用 DSH 用量账本覆盖 token 数：必须在发送【之前】完成，
            # 否则重新编码的 payload 根本发不出去（曾经踩过这个坑）。
            tok_value = None
            if codex_running and codex_delta is not None:
                tok_value = codex_delta          # ChatGPT 在干活：显示它的用量
            if args.dsh:
                cur = dsh_session_tokens()
                if cur is not None:
                    # 换了会话或缓存被重置时，重新建立基线而不是显示负数
                    if baseline_tokens is None or cur < baseline_tokens:
                        baseline_tokens = cur
                    if tok_value is None:
                        tok_value = min(max(cur - baseline_tokens, 0), 2_000_000_000)
                else:
                    # 兜底：退回 DSH 用量账本（有几分钟延迟）
                    tok, nreq = dsh_tokens_since(connect_ms)
                    if tok is not None and tok_value is None:
                        tok_value = min(int(tok), 2_000_000_000)

            if tok_value is not None:
                data["t"] = tok_value

            # 有待批请求就把请求信息一起发给板子
            req = pending_approval()
            if req is not None:
                data["ap"] = 1
                data["ai"] = str(req.get("id", ""))
                data["at"] = str(req.get("tool", ""))[:16]

            raw = json.dumps(data, separators=(",", ":")).encode()
            try:
                await client.write_gatt_char(CHAR_RX_UUID, raw, response=False)
                print(f"-> {raw.decode():60s}  ({len(raw)} B)", flush=True)
                write_status(True, "pushing", str(data.get("s", "?")), source, int(data.get("t", -1)),
                             ("codex" if codex_running else (app_name if app_active else "")))
            except Exception as e:
                log(f"发送失败: {e}")
                break
            step += 1
            await asyncio.sleep(1.0)


def main():
    p = argparse.ArgumentParser(description="桌宠 PC 端 BLE 数据守护")
    p.add_argument("--scan", action="store_true", help="只扫描设备")
    p.add_argument("--real", action="store_true", help="用真实 CPU 占用（需 psutil）")
    p.add_argument("--proxy", action="store_true",
                   help="从 ai_proxy.py 读真实 token 用量（先启动代理）")
    p.add_argument("--proxy-url", default="http://127.0.0.1:8787/stats")
    p.add_argument("--cmd", choices=["pause", "resume", "sleep"], help="发一条控制命令")
    p.add_argument("--ask-url", default="",
                   help="KEY 键触发时请求的地址，例如 http://127.0.0.1:8787/v1/chat/completions")
    p.add_argument("--ask-key", default=os.environ.get("ASK_API_KEY", ""), help="AI 服务的 API key")
    p.add_argument("--ask-model", default="deepseek-chat", help="模型名")
    p.add_argument("--ask-prompt", default="用一句话说明你现在在做什么。", help="按键时发送的提示词")
    p.add_argument("--dsh", action="store_true", help="监视 DSH 桌面端，AI 干活时让桌宠敲键盘")
    p.add_argument("--apps", default="", help="另外监视的应用进程名（I/O 推断），例如 chatgpt")
    p.add_argument("--codex", action="store_true", help="读取 ChatGPT 桌面版会话日志（精确状态与 token）")
    p.add_argument("--daemon", action="store_true", help="守护模式：断线自动重连，适合开机自启")
    args = p.parse_args()

    try:
        import bleak  # noqa: F401
    except ImportError:
        print("缺少 bleak，请先安装：\n    pip install bleak")
        sys.exit(1)

    try:
        asyncio.run(run(args))
    except KeyboardInterrupt:
        log("已停止")


# 控制台可能是 GBK，遇到 ✔ ⚠ 这类符号会抛 UnicodeEncodeError，先把输出通道放宽
for _s in (sys.stdout, sys.stderr):
    try:
        _s.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

if __name__ == "__main__":
    main()
