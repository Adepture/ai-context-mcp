"""Minimal MCP stdio client used by the smoke test."""
import json, subprocess, sys

class Client:
    def __init__(self, cmd, elicit=None):
        self.p = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8", bufsize=1)
        self.id = 0
        self.elicit = elicit  # callable(params) -> result, or None for no elicitation support
        caps = {"elicitation": {}} if elicit else {}
        r = self.request("initialize", {"protocolVersion": "2025-06-18", "capabilities": caps,
                                        "clientInfo": {"name": "smoke", "version": "1"}})
        self.init = r
        self.send({"jsonrpc": "2.0", "method": "notifications/initialized"})

    def send(self, msg):
        self.p.stdin.write(json.dumps(msg) + "\n"); self.p.stdin.flush()

    def request(self, method, params=None):
        self.id += 1
        my = self.id
        self.send({"jsonrpc": "2.0", "id": my, "method": method, "params": params or {}})
        while True:
            line = self.p.stdout.readline()
            if not line: raise RuntimeError("server exited")
            msg = json.loads(line)
            if "method" in msg and "id" in msg:  # server -> client request
                result = self.elicit(msg["params"]) if self.elicit else None
                self.send({"jsonrpc": "2.0", "id": msg["id"], "result": result})
                continue
            if msg.get("id") == my:
                if "error" in msg: raise RuntimeError(msg["error"])
                return msg["result"]

    def call(self, _tool, **args):
        r = self.request("tools/call", {"name": _tool, "arguments": args})
        return r["content"][0]["text"], r.get("isError", False)

    def close(self):
        self.p.stdin.close(); self.p.wait(timeout=10)
