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
import random
import sys
import time
import urllib.request

SERVICE_UUID = "6E400001-B5A3-F393-E0A9-E50E24DCCA9E"
CHAR_RX_UUID = "6E400002-B5A3-F393-E0A9-E50E24DCCA9E"  # PC -> 板子
CHAR_TX_UUID = "6E400003-B5A3-F393-E0A9-E50E24DCCA9E"  # 板子 -> PC
DEVICE_NAME = "DeskPet"

STATES = ["idle", "think", "tool", "done"]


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
        mark = "✔" if _is_target(dev, adv) else " "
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


async def run(args):
    from bleak import BleakClient, BleakScanner

    if args.scan:
        await scan()
        return

    # 先找设备，优先按名字/服务 UUID；找不到就报错退出
    device = await BleakScanner.find_device_by_filter(_is_target, timeout=15.0)
    if device is None:
        log(f"没找到 {DEVICE_NAME}，先跑一次 --scan 看看有哪些设备")
        sys.exit(1)

    log(f"找到 {device.name or device.address} ({device.address})，连接中…")

    disconnected = asyncio.Event()
    ack_event = asyncio.Event()
    last_ack = {"text": ""}

    def on_disconnect(client):
        log("连接断开")
        disconnected.set()

    def on_notify(_char, data: bytearray):
        text = data.decode("utf-8", "replace")
        log(f"← 板子: {text}")
        if '"ack"' in text:
            last_ack["text"] = text
            ack_event.set()

    async with BleakClient(device, disconnected_callback=on_disconnect) as client:
        log(f"已连接（bleak 报告的 MTU={client.mtu_size}，Windows 上这个数字常常不准）")
        await client.start_notify(CHAR_TX_UUID, on_notify)

        # 握手自检：发一条 ping，等板子回 ack。能收到 ack 才说明“写”这条路是通的
        try:
            await client.write_gatt_char(
                CHAR_RX_UUID, json.dumps({"cmd": "ping"}).encode(), response=True
            )
            await asyncio.wait_for(ack_event.wait(), timeout=3.0)
            log(f"✔ 握手成功，双向链路正常：{last_ack['text']}")
        except asyncio.TimeoutError:
            log("⚠ 3 秒内没收到回执：写入可能被截断（MTU 太小），或固件没响应命令")
        except Exception as e:
            log(f"⚠ 握手失败：{e}")

        if args.cmd:
            payload = json.dumps({"cmd": args.cmd}).encode()
            await client.write_gatt_char(CHAR_RX_UUID, payload, response=False)
            log(f"→ 命令: {payload.decode()}")
            await asyncio.sleep(1.5)
            return

        step = 0
        prev_errors = 0
        prev_tokens = 0
        last_ok = 0.0
        while not disconnected.is_set():
            if args.proxy:
                st = fetch_stats(args.proxy_url)
                cpu = real_cpu()
                if cpu < 0:
                    cpu = 0
                now = time.time()
                if st is None:
                    data = {"v": 1, "t": 0, "l": -1, "c": cpu, "s": "Anxious"}
                    print("⚠ 连不上代理，检查 ai_proxy.py 是否在跑", flush=True)
                else:
                    # 情绪词表见 docs/team-plan.md 2.7：映射只在这里做一次
                    if st.get("in_flight", 0) > 0:
                        mood = "Energetic"
                    elif st.get("errors", 0) > prev_errors:
                        mood = "Anxious"
                    elif now - last_ok < 3.0:
                        mood = "Content"
                    elif cpu > 70:
                        mood = "Tired"
                    else:
                        mood = "Sleepy"
                    if st.get("total_tokens", 0) > prev_tokens:
                        last_ok = now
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
                data = fake_payload(step)
                if args.real:
                    c = real_cpu()
                    if c >= 0:
                        data["c"] = c
            raw = json.dumps(data, separators=(",", ":")).encode()
            try:
                await client.write_gatt_char(CHAR_RX_UUID, raw, response=False)
                print(f"→ {raw.decode():60s}  ({len(raw)} B)", flush=True)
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


if __name__ == "__main__":
    main()
