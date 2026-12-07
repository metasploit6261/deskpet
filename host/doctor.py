r"""DeskPet 链路体检：插件 → 守护进程 → 蓝牙 → 板子。

双击 host\doctor.bat 运行，或：
    py doctor.py
"""

import asyncio
import json
import os
import subprocess
import sys
import time

STATE_FILE = os.path.expanduser("~/.dsh/deskpet-state.json")
STATUS_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "daemon-status.json")
STATE_MAX_AGE = 25.0
TARGET_NAME = "DeskPet"

OK = "[OK]  "
BAD = "[!!]  "
WARN = "[??]  "


def line(tag: str, text: str) -> None:
    print(f"{tag}{text}")


def check_plugin() -> bool:
    print("\n=== ① DSH 状态桥插件 ===")
    if not os.path.exists(STATE_FILE):
        line(BAD, f"状态文件不存在：{STATE_FILE}")
        line("", "    → 插件没安装或没启用；在 Plugins 面板确认「DeskPet 状态桥」已打开")
        return False
    try:
        with open(STATE_FILE, encoding="utf-8") as fp:
            data = json.load(fp)
    except Exception as exc:
        line(BAD, f"状态文件读不出来：{exc}")
        return False

    age = (time.time() * 1000.0 - float(data.get("updatedAtMs", 0))) / 1000.0
    busy = bool(data.get("busy"))
    line(OK, f"插件在跑（busy={busy}, 最后事件 {data.get('lastEvent')}）")
    if age > STATE_MAX_AGE:
        line(WARN, f"文件已 {age:.0f} 秒没更新（> {STATE_MAX_AGE:.0f} 秒会被当成插件离线）")
        line("", "    → 没有 AI 活动时这是正常的：空闲时不写心跳")
    else:
        line("", f"    心跳新鲜（{age:.1f} 秒前）")
    return True


def check_daemon() -> bool:
    print("\n=== ② 守护进程 ===")
    found = []
    try:
        out = subprocess.run(
            ["powershell", "-NoProfile", "-Command",
             "Get-CimInstance Win32_Process -Filter \"Name='python.exe'\" | "
             "Select-Object -ExpandProperty CommandLine"],
            capture_output=True, text=True, timeout=15,
        ).stdout
        found = [ln.strip() for ln in out.splitlines() if "nus_client.py" in ln]
    except Exception as exc:
        line(WARN, f"无法查询进程：{exc}")

    if found:
        line(OK, f"守护进程在跑：{found[0][:100]}")
        return True
    line(BAD, "没有 nus_client.py 在运行")
    line("", "    → 双击 deskpet_daemon_anywhere.bat")
    return False


async def check_ble() -> bool:
    print("\n=== ③ 蓝牙链路 ===")

    # 先看守护进程自报的状态——它在连着的时候，板子本来就不会广播，
    # 此时扫描失败是假警报。
    status = None
    if os.path.exists(STATUS_FILE):
        try:
            with open(STATUS_FILE, encoding="utf-8") as fp:
                status = json.load(fp)
        except Exception:
            status = None

    if status and status.get("connected"):
        age = (time.time() * 1000.0 - float(status.get("updatedAtMs", 0))) / 1000.0
        if age <= 10:
            line(OK, f"守护进程已连接板子（{age:.1f} 秒前还在推数据）")
            line("", "    已连接时板子不广播，扫描不到属于正常现象")
            return True
        line(WARN, f"守护进程标记已连接，但 {age:.0f} 秒没有推数据了")
    elif status:
        line("", f"守护进程报告未连接（{status.get('note')}）")
    else:
        line("", "没有 daemon-status.json：守护进程没启动过，或版本较旧")

    try:
        from bleak import BleakScanner
    except Exception as exc:
        line(BAD, f"bleak 不可用：{exc}")
        return False

    line("", "扫描 6 秒…")
    try:
        devices = await BleakScanner.discover(timeout=6.0)
    except Exception as exc:
        line(BAD, f"扫描失败：{exc}")
        return False

    hit = None
    for dev in devices:
        name = (dev.name or "").strip()
        if TARGET_NAME.lower() in name.lower():
            hit = dev
            break

    if hit:
        line(OK, f"扫到 {hit.name} ({hit.address})  —— 板子在广播但没被连接")
        return True

    line(BAD, f"扫不到 {TARGET_NAME}（共发现 {len(devices)} 个蓝牙设备）")
    line("", "    → 按一下板子的 RST；或在 设置→蓝牙 里删除已配对的 DeskPet")
    line("", "    → 若固件还没烧「广播看门狗」，广播失效后必须手动复位")
    return False


def summary(results: list) -> None:
    print("\n=== 结论 ===")
    names = ["插件", "守护进程", "蓝牙广播"]
    for name, ok in zip(names, results):
        print(f"  {name}: {'正常' if ok else '异常'}")
    if all(results):
        print("\n三环全通。现在让 AI 干活，板子应切到敲键盘。")
    else:
        print("\n按上面 [!!] 的提示逐条处理，再重新体检。")


def main() -> None:
    print("=" * 46)
    print(" DeskPet 链路体检")
    print("=" * 46)
    results = [
        check_plugin(),
        check_daemon(),
        asyncio.run(check_ble()),
    ]
    summary(results)
    sys.exit(0 if all(results) else 1)


if __name__ == "__main__":
    main()
