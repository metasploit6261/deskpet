"""读取 ChatGPT 桌面版（Codex）的本地会话日志，得到精确的"正在生成"与 token 用量。

日志位置：~/.codex/sessions/<年>/<月>/<日>/rollout-*.jsonl
每行一个 {timestamp, ordinal, type, payload}，其中：

  event_msg / task_started   —— 一轮任务开始（= AI 开始干活）
  event_msg / task_complete  —— 一轮任务结束（= 可以休息了）
  event_msg / token_count    —— 累计 token 用量

比"看进程 CPU/IO"可靠得多：那两个只能猜，这个是应用自己写的账。
"""

import json
import os
import glob
import time
from datetime import datetime

CODEX_DIR = os.environ.get("DESKPET_CODEX_DIR") or os.path.expanduser("~/.codex/sessions")
TAIL_BYTES = 256 * 1024        # 只读文件尾部，日志可能很大
# 只有 task_started 没有 task_complete 的“卡住”日志：超过这么久没新事件就当任务已结束
STALE_AFTER_SEC = float(os.environ.get("DESKPET_CODEX_STALE_SEC", "120"))


def newest_rollout():
    """返回最新的 rollout jsonl 路径，没有则 None。"""
    try:
        files = glob.glob(os.path.join(CODEX_DIR, "**", "*.jsonl"), recursive=True)
        if not files:
            return None
        return max(files, key=os.path.getmtime)
    except Exception:
        return None


def tail_records(path, max_bytes=TAIL_BYTES):
    """从文件尾部读若干字节并解析成记录列表（丢弃首行残片）。"""
    try:
        size = os.path.getsize(path)
        with open(path, "rb") as fp:
            if size > max_bytes:
                fp.seek(size - max_bytes)
                fp.readline()          # 丢掉被截断的半行
            raw = fp.read()
    except Exception:
        return []

    out = []
    for line in raw.decode("utf-8", "replace").splitlines():
        line = line.strip()
        if not line:
            continue
        try:
            out.append(json.loads(line))
        except Exception:
            continue
    return out


class CodexSource:
    """监视 ChatGPT 桌面版的当前线程。

    poll() 返回：
        {"running": bool, "tokens": int|None, "path": str, "ts": float}
    """

    def __init__(self):
        self.path = None
        self.seen_size = -1
        self.cache = {"running": False, "tokens": None, "path": "", "ts": 0.0}

    def _parse(self, records):
        """从记录里推出当前状态与累计 token。"""
        state = None            # 最近一次 task_started / task_complete
        tokens = None
        last_ts = 0.0

        for rec in records:
            typ = rec.get("type")
            payload = rec.get("payload") or {}
            ts = rec.get("timestamp")

            if isinstance(ts, str):
                try:
                    # 2026-12-14T08:00:54.078Z（UTC） -> epoch 秒
                    last_ts = datetime.fromisoformat(ts.replace("Z", "+00:00")).timestamp()
                except Exception:
                    try:
                        last_ts = time.mktime(time.strptime(ts[:19], "%Y-%m-%dT%H:%M:%S"))
                    except Exception:
                        pass

            if typ == "event_msg":
                kind = payload.get("type")
                if kind == "task_started":
                    state = "running"
                elif kind == "task_complete":
                    state = "idle"
                elif kind == "token_count":
                    info = payload.get("info") or {}
                    usage = info.get("total_token_usage") or {}
                    value = usage.get("total_tokens")
                    if isinstance(value, (int, float)):
                        tokens = int(value)
            elif typ == "token_usage_record":
                # 有些版本只写这条，里面也有 token 明细
                for key in ("total_tokens", "tokens"):
                    value = payload.get(key)
                    if isinstance(value, (int, float)):
                        tokens = int(value)

        return state, tokens, last_ts

    def poll(self):
        path = newest_rollout()
        if not path:
            return {"running": False, "tokens": None, "path": "", "ts": 0.0, "available": False}

        # 文件没变就不用重新解析（省 CPU）
        try:
            stat = os.stat(path)
        except Exception:
            return self.cache
        key = (path, stat.st_size, int(stat.st_mtime))
        now = time.time()
        if getattr(self, "_key", None) == key:
            self.cache["available"] = True
            # 文件没变也要检查是否已经“安静”太久（只有 task_started 的日志会卡在 running）
            if self.cache.get("running"):
                last_seen = max(self.cache.get("ts") or 0.0, os.path.getmtime(path))
                if now - last_seen > STALE_AFTER_SEC:
                    self.cache["running"] = False
                    self.cache["stale"] = True
            return self.cache
        self._key = key

        records = tail_records(path)
        state, tokens, ts = self._parse(records)
        running = state == "running"
        stale = False
        if running:
            last_seen = max(ts or 0.0, os.path.getmtime(path))
            if now - last_seen > STALE_AFTER_SEC:
                running = False
                stale = True
        self.cache = {
            "running": running,
            "tokens": tokens,
            "path": path,
            "ts": ts,
            "available": True,
            "stale": stale,
        }
        return self.cache


def _main():
    import argparse

    ap = argparse.ArgumentParser(description="读取 ChatGPT 桌面版会话状态（调试用）")
    ap.add_argument("--seconds", type=float, default=30)
    args = ap.parse_args()

    src = CodexSource()
    print(f"监视 {CODEX_DIR}（{args.seconds:.0f} 秒）")
    end = time.time() + args.seconds
    prev = None
    while time.time() < end:
        st = src.poll()
        cur = (st["running"], st["tokens"])
        if cur != prev:
            name = os.path.basename(st["path"]) if st["path"] else "(无日志)"
            print(f"  {time.strftime('%H:%M:%S')}  running={st['running']}  tokens={st['tokens']}  {name[:42]}")
            prev = cur
        time.sleep(0.5)


if __name__ == "__main__":
    _main()
