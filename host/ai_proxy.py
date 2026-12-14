#!/usr/bin/env python3
"""
桌宠 · AI 用量计量代理（本机 OpenAI 兼容代理）

思路：让所有 AI 请求先发到本机 8787 端口，由这里转发给真正的服务商。
响应里带着 usage（prompt_tokens / completion_tokens），于是我们拿到的
token 数是**服务商返回的权威值**，不是估算，也不依赖任何 IDE。

启动：
    set UPSTREAM=https://api.deepseek.com      # 或 https://api.openai.com
    python ai_proxy.py

    python ai_proxy.py --mock                  # 没有 API key 时的演示模式

然后把客户端里的 base_url 从
    https://api.deepseek.com/v1
改成
    http://127.0.0.1:8787/v1

临时看统计：
    curl http://127.0.0.1:8787/stats

注意：流式（stream=true）响应默认不带 usage，演示时请用 stream=false，
      或在请求里加 "stream_options": {"include_usage": true}。
"""

import argparse
import json
import os
import threading
import time
import urllib.error
import urllib.request
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

DEFAULT_UPSTREAM = os.environ.get("UPSTREAM", "https://api.deepseek.com")
PORT = int(os.environ.get("PROXY_PORT", "8787"))

# 演示用的报价表（元 / 100 万 token），拿到真实单价后改这里
PRICES = {
    "deepseek-chat":     (2.0, 8.0),
    "deepseek-reasoner": (4.0, 16.0),
    "gpt-4o-mini":       (1.0, 4.0),
    "unknown":           (0.0, 0.0),
}

_lock = threading.Lock()
stats = {
    "prompt_tokens": 0,
    "completion_tokens": 0,
    "total_tokens": 0,
    "requests": 0,
    "errors": 0,
    "in_flight": 0,
    "last_model": "-",
    "cost_cny": 0.0,          # 逐次累加，避免"用最近一次的模型价格重算全部历史"
    "by_model": {},           # model -> {prompt, completion, cost}
    "last_error": "",
    "session_start": time.time(),
}


def snapshot():
    with _lock:
        d = dict(stats)
    d["uptime_s"] = int(time.time() - d["session_start"])
    d["cost_cny"] = round(d.get("cost_cny", 0.0), 4)
    d["by_model"] = {k: {"prompt": v["prompt"], "completion": v["completion"],
                         "cost_cny": round(v["cost"], 4)}
                     for k, v in d.get("by_model", {}).items()}
    return d


def record_usage(usage: dict, model: str):
    """按【本次请求】的模型计价并累加。

    之前是拿"最近一次模型"的价格去乘全部累计 token，一旦混用模型，
    历史费用会被最近一次的价格整体重算 —— 数值会跳。
    """
    prompt = int(usage.get("prompt_tokens") or 0)
    completion = int(usage.get("completion_tokens") or 0)
    price = PRICES.get(model, PRICES["unknown"])
    cost = prompt / 1e6 * price[0] + completion / 1e6 * price[1]
    with _lock:
        stats["prompt_tokens"] += prompt
        stats["completion_tokens"] += completion
        stats["total_tokens"] += int(usage.get("total_tokens") or 0)
        stats["cost_cny"] = stats.get("cost_cny", 0.0) + cost
        bucket = stats.setdefault("by_model", {}).setdefault(
            model or "unknown", {"prompt": 0, "completion": 0, "cost": 0.0})
        bucket["prompt"] += prompt
        bucket["completion"] += completion
        bucket["cost"] += cost
        stats["requests"] += 1
        stats["last_model"] = model or "unknown"


MOCK_REPLY = {
    "id": "mock-1",
    "object": "chat.completion",
    "model": "deepseek-chat",
    "choices": [{"index": 0, "message": {"role": "assistant", "content": "mock reply"}, "finish_reason": "stop"}],
    "usage": {"prompt_tokens": 812, "completion_tokens": 337, "total_tokens": 1149},
}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *args):  # 安静一点
        pass

    def _send_json(self, obj, code=200):
        body = json.dumps(obj, ensure_ascii=False).encode()
        self.send_response(code)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        if self.path.rstrip("/") in ("/stats", "/v1/stats"):
            self._send_json(snapshot())
        elif self.path.rstrip("/") in ("/", "/health"):
            self._send_json({"ok": True, "upstream": UPSTREAM, "mock": MOCK})
        else:
            self._send_json({"error": "not found"}, 404)

    def do_POST(self):
        length = int(self.headers.get("Content-Length") or 0)
        body = self.rfile.read(length) if length else b""

        with _lock:
            stats["in_flight"] += 1
        try:
            if MOCK:
                time.sleep(1.5)                      # 假装在生成，方便看 state=think
                reply = dict(MOCK_REPLY)
                record_usage(reply["usage"], reply["model"])
                self._send_json(reply)
                return

            try:
                payload = json.loads(body or b"{}")
            except Exception:
                payload = {}
            model = payload.get("model", "unknown")

            req = urllib.request.Request(
                UPSTREAM.rstrip("/") + self.path,
                data=body,
                method="POST",
                headers={
                    "Content-Type": self.headers.get("Content-Type", "application/json"),
                    "Authorization": self.headers.get("Authorization", ""),
                },
            )
            with urllib.request.urlopen(req, timeout=120) as r:
                data = r.read()
                code = r.status

            try:
                obj = json.loads(data)
                if isinstance(obj, dict) and obj.get("usage"):
                    record_usage(obj["usage"], obj.get("model", model))
            except Exception:
                pass

            self.send_response(code)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        except urllib.error.HTTPError as e:
            detail = e.read()[:300]
            with _lock:
                stats["errors"] += 1
                stats["last_error"] = f"HTTP {e.code}: {detail!r}"
            self._send_json({"error": "upstream error", "detail": detail.decode("utf-8", "replace")}, e.code)
        except Exception as e:
            with _lock:
                stats["errors"] += 1
                stats["last_error"] = f"{type(e).__name__}: {e}"
            self._send_json({"error": str(e)}, 502)
        finally:
            with _lock:
                stats["in_flight"] = max(0, stats["in_flight"] - 1)


UPSTREAM = DEFAULT_UPSTREAM
MOCK = False


def main():
    global UPSTREAM, MOCK
    p = argparse.ArgumentParser(description="AI 用量计量代理")
    p.add_argument("--port", type=int, default=PORT)
    p.add_argument("--upstream", default=DEFAULT_UPSTREAM)
    p.add_argument("--mock", action="store_true", help="不联网，返回假响应（演示/联调）")
    args = p.parse_args()

    UPSTREAM = args.upstream
    MOCK = args.mock

    srv = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    print(f"[proxy] 监听 http://127.0.0.1:{args.port}")
    print(f"[proxy] 上游   {UPSTREAM}{'   (mock 模式)' if MOCK else ''}")
    print(f"[proxy] 统计   http://127.0.0.1:{args.port}/stats")
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        print("\n[proxy] 已停止")


if __name__ == "__main__":
    main()
