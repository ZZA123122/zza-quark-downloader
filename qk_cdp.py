#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""qk_cdp.py — 纯 Python 标准库实现的 CDP 客户端（零第三方依赖，替代 Node.js + qk_cdp.mjs）"""
import base64
import json
import os
import socket
import struct
import urllib.request
from urllib.parse import urlparse


class _SimpleWS:
    """最小 RFC 6455 WebSocket 客户端（仅用于连接本机 127.0.0.1 CDP）。"""

    def __init__(self, ws_url, timeout=15.0):
        u = urlparse(ws_url)
        host = u.hostname or "127.0.0.1"
        port = u.port or 80
        path = u.path or "/"
        if u.query:
            path += "?" + u.query

        self.sock = socket.create_connection((host, port), timeout=timeout)
        self.sock.settimeout(timeout)

        key = base64.b64encode(os.urandom(16)).decode("ascii")
        req = (
            f"GET {path} HTTP/1.1\r\n"
            f"Host: {host}:{port}\r\n"
            f"Upgrade: websocket\r\n"
            f"Connection: Upgrade\r\n"
            f"Sec-WebSocket-Key: {key}\r\n"
            f"Sec-WebSocket-Version: 13\r\n"
            f"\r\n"
        )
        self.sock.sendall(req.encode("ascii"))

        buf = b""
        while b"\r\n\r\n" not in buf:
            chunk = self.sock.recv(4096)
            if not chunk:
                raise RuntimeError("CDP WebSocket 握手失败：连接已关闭")
            buf += chunk
        header, rest = buf.split(b"\r\n\r\n", 1)
        first_line = header.split(b"\r\n", 1)[0].decode("latin1", "replace")
        if "101" not in first_line:
            raise RuntimeError(f"CDP WebSocket 握手失败：{first_line}")
        self._buf = bytearray(rest)

    def _recv_exact(self, n):
        while len(self._buf) < n:
            chunk = self.sock.recv(max(4096, n - len(self._buf)))
            if not chunk:
                raise RuntimeError("CDP WebSocket 读取中断")
            self._buf.extend(chunk)
        out = bytes(self._buf[:n])
        del self._buf[:n]
        return out

    def send_text(self, text):
        data = text.encode("utf-8")
        mask = os.urandom(4)
        length = len(data)
        header = bytearray([0x81])  # FIN + text frame
        if length < 126:
            header.append(0x80 | length)
        elif length < 65536:
            header.append(0x80 | 126)
            header.extend(struct.pack("!H", length))
        else:
            header.append(0x80 | 127)
            header.extend(struct.pack("!Q", length))
        header.extend(mask)
        masked = bytes(b ^ mask[i & 3] for i, b in enumerate(data))
        self.sock.sendall(bytes(header) + masked)

    def recv_text(self):
        chunks = []
        while True:
            b1, b2 = self._recv_exact(2)
            fin = (b1 & 0x80) != 0
            opcode = b1 & 0x0F
            masked = (b2 & 0x80) != 0
            length = b2 & 0x7F
            if length == 126:
                length = struct.unpack("!H", self._recv_exact(2))[0]
            elif length == 127:
                length = struct.unpack("!Q", self._recv_exact(8))[0]
            mask = self._recv_exact(4) if masked else None
            payload = self._recv_exact(length)
            if mask:
                payload = bytes(b ^ mask[i & 3] for i, b in enumerate(payload))

            if opcode == 0x8:  # close
                raise RuntimeError("CDP WebSocket 已关闭")
            if opcode == 0x9:  # ping -> pong
                self._send_pong(payload)
                continue
            if opcode == 0xA:  # pong
                continue
            chunks.append(payload)
            if fin:
                return b"".join(chunks).decode("utf-8", "replace")

    def _send_pong(self, payload):
        mask = os.urandom(4)
        length = len(payload)
        header = bytearray([0x8A, 0x80 | length])
        header.extend(mask)
        masked = bytes(b ^ mask[i & 3] for i, b in enumerate(payload))
        self.sock.sendall(bytes(header) + masked)

    def close(self):
        try:
            self.sock.close()
        except Exception:
            pass


def _connect_cdp(port, timeout=15.0):
    with urllib.request.urlopen(f"http://127.0.0.1:{int(port)}/json/version", timeout=timeout) as resp:
        info = json.loads(resp.read().decode("utf-8", "replace"))
    ws_url = info.get("webSocketDebuggerUrl")
    if not ws_url:
        raise RuntimeError("CDP 未返回 webSocketDebuggerUrl")
    return _SimpleWS(ws_url, timeout=timeout)


def _cdp_call(ws, method, params=None, msg_id=1):
    ws.send_text(json.dumps({"id": msg_id, "method": method, "params": params or {}}))
    while True:
        raw = ws.recv_text()
        try:
            msg = json.loads(raw)
        except Exception:
            continue
        if msg.get("id") == msg_id:
            if "error" in msg:
                raise RuntimeError(json.dumps(msg["error"], ensure_ascii=False))
            return msg.get("result") or {}


def get_quark_cookies(port, timeout=20.0):
    ws = _connect_cdp(port, timeout=timeout)
    try:
        res = _cdp_call(ws, "Storage.getCookies", {}, msg_id=1)
        cookies = res.get("cookies") or []
        return [c for c in cookies if "quark" in str(c.get("domain") or "").lower()]
    finally:
        ws.close()


def close_browser(port, timeout=5.0):
    ws = _connect_cdp(port, timeout=timeout)
    try:
        ws.send_text(json.dumps({"id": 1, "method": "Browser.close", "params": {}}))
        try:
            ws.sock.settimeout(1.5)
            ws.recv_text()
        except Exception:
            pass
    finally:
        ws.close()
