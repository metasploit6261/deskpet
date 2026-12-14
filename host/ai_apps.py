"""观察其它 AI 桌面应用是否正在"干活"。

ChatGPT / Claude 这类 Electron 应用没有公开的事件接口，所以只能从系统层面观察：
生成回答时它的网络收发和 CPU 会持续上涨，空闲时几乎不动。

用到的都是 Windows 原生接口，不需要 psutil 之类的第三方库。
"""

import ctypes
import ctypes.wintypes as w
import time

kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

TH32CS_SNAPPROCESS = 0x00000002
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
INVALID_HANDLE_VALUE = ctypes.c_void_p(-1).value


class PROCESSENTRY32(ctypes.Structure):
    _fields_ = [
        ("dwSize", w.DWORD),
        ("cntUsage", w.DWORD),
        ("th32ProcessID", w.DWORD),
        ("th32DefaultHeapID", ctypes.POINTER(ctypes.c_ulong)),
        ("th32ModuleID", w.DWORD),
        ("cntThreads", w.DWORD),
        ("th32ParentProcessID", w.DWORD),
        ("pcPriClassBase", ctypes.c_long),
        ("dwFlags", w.DWORD),
        ("szExeFile", ctypes.c_char * 260),
    ]


class IO_COUNTERS(ctypes.Structure):
    _fields_ = [
        ("ReadOperationCount", ctypes.c_ulonglong),
        ("WriteOperationCount", ctypes.c_ulonglong),
        ("OtherOperationCount", ctypes.c_ulonglong),
        ("ReadTransferCount", ctypes.c_ulonglong),
        ("WriteTransferCount", ctypes.c_ulonglong),
        ("OtherTransferCount", ctypes.c_ulonglong),
    ]


class FILETIME(ctypes.Structure):
    _fields_ = [("dwLowDateTime", w.DWORD), ("dwHighDateTime", w.DWORD)]


def _filetime_to_int(ft):
    return (ft.dwHighDateTime << 32) | ft.dwLowDateTime


def list_processes():
    """返回 [(pid, exe_name)]，枚举失败时返回空列表。"""
    out = []
    snap = kernel32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
    if snap == INVALID_HANDLE_VALUE:
        return out
    try:
        entry = PROCESSENTRY32()
        entry.dwSize = ctypes.sizeof(PROCESSENTRY32)
        ok = kernel32.Process32First(snap, ctypes.byref(entry))
        while ok:
            name = entry.szExeFile.decode("mbcs", "replace")
            out.append((int(entry.th32ProcessID), name))
            ok = kernel32.Process32Next(snap, ctypes.byref(entry))
    finally:
        kernel32.CloseHandle(snap)
    return out


def process_usage(pid):
    """返回 (io_bytes, cpu_100ns, 创建时间)；拿不到就返回 None。"""
    handle = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid)
    if not handle:
        return None
    try:
        io = IO_COUNTERS()
        ok = kernel32.GetProcessIoCounters(w.HANDLE(handle), ctypes.byref(io))
        if not ok:
            return None
        created, exited, kernel, user = FILETIME(), FILETIME(), FILETIME(), FILETIME()
        ok2 = kernel32.GetProcessTimes(w.HANDLE(handle), ctypes.byref(created), ctypes.byref(exited),
                                       ctypes.byref(kernel), ctypes.byref(user))
        if not ok2:
            return None                      # 拿不到 CPU 时间就别用脏数据
        cpu = _filetime_to_int(kernel) + _filetime_to_int(user)
        created_at = _filetime_to_int(created)
        return (io.ReadTransferCount + io.WriteTransferCount, cpu, created_at)
    finally:
        kernel32.CloseHandle(handle)


class AppWatcher:
    """按进程名监视一组应用，用 I/O 与 CPU 的增速判断是否在生成。

    IO_ENTER_BPS / IO_EXIT_BPS 是进入/退出的滞回阈值，避免边缘抖动。
    """

    IO_ENTER_BPS = 4 * 1024        # 每秒 4KB 以上算"在动"（空闲基线是 0）
    IO_EXIT_BPS = 1024
    CPU_ENTER_PCT = 8              # 或单核占用 8% 以上
    HOLD_SECONDS = 6.0             # 判为活跃后至少保持这么久（避免句子之间闪）

    def __init__(self, names):
        self.names = [n.lower() for n in names]
        self.prev = {}             # pid -> (io, cpu)
        self.prev_ts = 0.0
        self.active_until = 0.0
        self.hot = 0               # 连续超过进入阈值的次数
        self.cold = 0
        self.last_app = ""

    def _sum(self):
        total_io = total_cpu = 0
        seen = False
        name_hit = ""
        for pid, exe in list_processes():
            stem = exe.lower()
            if stem.endswith(".exe"):
                stem = stem[:-4]
            if stem not in self.names:
                continue
            usage = process_usage(pid)
            if usage is None:
                continue
            seen = True
            name_hit = name_hit or stem
            key = (pid, usage[2])          # 进程创建时间不同的同名 PID 视为新进程
            prev = self.prev.get(key)
            if prev:
                total_io += max(0, usage[0] - prev[0])
                total_cpu += max(0, usage[1] - prev[1])
            self.prev[key] = usage
        # 清掉已经退出的进程
        alive_pids = {pid for pid, exe in list_processes()
                      if exe.lower().removesuffix(".exe") in self.names}
        for key in list(self.prev):
            if key[0] not in alive_pids:
                self.prev.pop(key, None)
        return total_io, total_cpu, seen, name_hit

    def poll(self):
        """返回 (active, app_name, 详情dict)。"""
        now = time.time()
        dt = max(1e-3, now - self.prev_ts) if self.prev_ts else 0.0
        first = self.prev_ts == 0.0
        self.prev_ts = now

        io, cpu, seen, name = self._sum()
        if not seen:
            self.hot = self.cold = 0
            self.active_until = 0.0
            return False, "", {"io_bps": 0, "cpu_pct": 0, "running": False}

        io_bps = io / dt if dt else 0.0
        cpu_pct = min((cpu / 1e4 / dt * 100.0), 800.0) if dt else 0.0   # 100ns → 秒，夹紧防脏数据

        if first:
            return False, name, {"io_bps": 0, "cpu_pct": 0, "running": True}

        if io_bps >= self.IO_ENTER_BPS or cpu_pct >= self.CPU_ENTER_PCT:
            self.hot += 1
            self.cold = 0
        else:
            self.cold += 1
            self.hot = 0

        if self.hot >= 2:
            self.active_until = now + self.HOLD_SECONDS
            self.last_app = name
        # 注意：不在这里清 active_until。判定活跃后必须让它自然到期，
        # 否则句子之间一两秒的停顿会立刻把状态打回空闲（会闪）。

        active = now < self.active_until
        return active, (self.last_app or name), {
            "io_bps": int(io_bps), "cpu_pct": round(cpu_pct, 1), "running": True,
        }


def _main():
    import argparse
    import json

    ap = argparse.ArgumentParser(description="观察 AI 应用是否在生成（调试用）")
    ap.add_argument("names", nargs="*", default=["chatgpt"], help="进程名（不含 .exe）")
    ap.add_argument("--seconds", type=float, default=30)
    args = ap.parse_args()

    watcher = AppWatcher(args.names or ["chatgpt"])
    print(f"监视 {watcher.names}，{args.seconds:.0f} 秒…（在应用里发一条消息看数值变化）")
    end = time.time() + args.seconds
    prev_active = None
    while time.time() < end:
        active, name, info = watcher.poll()
        if active != prev_active:
            print(f"  {time.strftime('%H:%M:%S')}  active={active}  app={name}  "
                  f"io={info['io_bps']/1024:.1f}KB/s  cpu={info['cpu_pct']}%")
            prev_active = active
        time.sleep(0.5)


if __name__ == "__main__":
    _main()
