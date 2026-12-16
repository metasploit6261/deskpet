r"""查看 ChatGPT 桌面版（Codex）的额度用量。

数据来源：~/.codex/sessions/**/rollout-*.jsonl 里最近一条
event_msg / token_count 的 payload.rate_limits 字段。

用法：
    py gpt_quota.py
    py gpt_quota.py --json
"""

import glob
import json
import os
import sys
import time

SESSIONS_DIR = os.path.expanduser("~/.codex/sessions")


def newest_logs(limit=3):
    files = glob.glob(os.path.join(SESSIONS_DIR, "**", "*.jsonl"), recursive=True)
    return sorted(files, key=os.path.getmtime, reverse=True)[:limit]


def last_rate_limits(path):
    """返回该文件里最后一条 rate_limits，以及它所在记录的时间戳。"""
    result = None
    try:
        with open(path, encoding="utf-8", errors="replace") as fp:
            for line in fp:
                if "rate_limits" not in line:
                    continue
                try:
                    rec = json.loads(line)
                except Exception:
                    continue
                payload = rec.get("payload") or {}
                rl = payload.get("rate_limits") if payload.get("type") == "token_count" else None
                if rl:
                    result = (rl, rec.get("timestamp"))
    except Exception:
        pass
    return result


def fmt_ts(epoch):
    try:
        return time.strftime("%Y-%m-%d %H:%M:%S", time.localtime(epoch))
    except Exception:
        return "?"


def show(data, rec_time=None):
    windows = []
    for key in ("primary", "secondary"):
        w = data.get(key)
        if not w:
            continue
        used = w.get("used_percent")
        mins = w.get("window_minutes")
        reset = w.get("resets_at")
        remaining = None if used is None else max(0.0, 100.0 - float(used))
        windows.append({
            "window": key,
            "window_minutes": mins,
            "used_percent": used,
            "remaining_percent": remaining,
            "resets_at": reset,
            "resets_at_text": fmt_ts(reset) if reset else None,
        })
    return windows


def main():
    as_json = "--json" in sys.argv
    files = newest_logs()
    if not files:
        print("没找到 Codex 会话日志：", SESSIONS_DIR)
        return

    for path in files:
        hit = last_rate_limits(path)
        if not hit:
            continue
        rl, rec_time = hit
        windows = show(rl, rec_time)
        if as_json:
            print(json.dumps({"file": path, "time": rec_time, "rate_limits": rl,
                              "windows": windows}, ensure_ascii=False, indent=2))
            return
        print(f"日志: {os.path.basename(path)}")
        print(f"记录时间: {rec_time}")
        print(f"limit_id: {rl.get('limit_id')}   plan: {rl.get('plan_type')}")
        for w in windows:
            m = w["window_minutes"]
            label = f"{m // 60} 小时" if m and m < 1440 else (f"{m // 1440} 天" if m else "?")
            print(f"  [{label}] 已用 {w['used_percent']}%   剩余 {w['remaining_percent']:.1f}%"
                  f"   重置 {w['resets_at_text']}")
        credits = rl.get("credits") or {}
        if credits.get("balance") is not None:
            print(f"  余额: {credits.get('balance')}")
        return

    print("日志里没有 rate_limits 记录（可能还没有产生过请求）")


if __name__ == "__main__":
    main()
