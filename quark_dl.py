#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
quark_dl.py — 夸克网盘直链多线程 Range 下载器

为什么用 curl.exe：夸克 CDN 会按 TLS 指纹风控，Windows 自带的 curl.exe 走
Schannel，指纹接近浏览器；Python requests/urllib、BITS、IDM 更容易吃 412。

既支持作为模块调用 run_download(...)（适配 PyInstaller 单文件 EXE），
也支持命令行直接运行：
  python quark_dl.py --url "https://dl-pc-zb.drive.quark.cn/..." \
      --cookie "__pus=...; __puus=...; ..." --out a.dmg --connections 12 --chunk-mb 4
"""
import argparse
import json
import os
import random
import re
import shutil
import subprocess
import sys
import threading
import time
from concurrent.futures import ThreadPoolExecutor, as_completed
from urllib.parse import parse_qs, unquote, urlparse

CURL = shutil.which("curl.exe") or shutil.which("curl") or r"C:\Windows\System32\curl.exe"
DEFAULT_UA = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
    "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36"
)

for _s in (sys.stdout, sys.stderr):
    try:
        if _s is not None:
            _s.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

PRINT_LOCK = threading.Lock()
CREATE_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


class DownloadCancelled(Exception):
    """用户主动取消下载。"""


def human(n):
    n = float(n)
    for unit in ("B", "KiB", "MiB", "GiB", "TiB"):
        if n < 1024 or unit == "TiB":
            return f"{n:.1f} {unit}" if unit != "B" else f"{int(n)} B"
        n /= 1024.0


def base_cmd(lane):
    cmd = [CURL, "-sS", "-L", "-A", lane["ua"], "-e", lane["referer"], "-H", "Accept: */*"]
    if lane.get("cookie_file"):
        if not os.path.isfile(lane["cookie_file"]):
            raise RuntimeError(f"Cookie 文件不存在：{lane['cookie_file']}")
        cmd += ["-b", lane["cookie_file"]]
    else:
        cmd += ["-b", lane["cookie"]]
    return cmd


class _ProcTracker:
    """追踪所有活跃 curl.exe 子进程，支持立即取消。"""

    def __init__(self, stop_event=None):
        self.stop_event = stop_event or threading.Event()
        self._lock = threading.Lock()
        self._procs = set()

    def is_stopped(self):
        return self.stop_event.is_set()

    def sleep(self, seconds):
        end = time.time() + seconds
        while time.time() < end:
            if self.is_stopped():
                raise DownloadCancelled("用户已停止")
            time.sleep(min(0.2, max(0.0, end - time.time())))

    def run_curl(self, cmd):
        if self.is_stopped():
            raise DownloadCancelled("用户已停止")
        p = subprocess.Popen(
            cmd,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
            text=True,
            encoding="utf-8",
            errors="replace",
            creationflags=CREATE_NO_WINDOW,
        )
        with self._lock:
            if self.is_stopped():
                try:
                    p.kill()
                except Exception:
                    pass
                raise DownloadCancelled("用户已停止")
            self._procs.add(p)
        try:
            out, err = p.communicate()
            if self.is_stopped():
                raise DownloadCancelled("用户已停止")
            return p.returncode, out or "", err or ""
        finally:
            with self._lock:
                self._procs.discard(p)

    def cancel_all(self):
        self.stop_event.set()
        with self._lock:
            procs = list(self._procs)
        for p in procs:
            try:
                p.kill()
            except Exception:
                pass


def probe_lane(lane, retries=6, tracker=None, log_cb=print):
    tracker = tracker or _ProcTracker()
    last_code = None
    tag = lane.get("name", "lane")
    for attempt in range(1, retries + 1):
        if tracker.is_stopped():
            raise DownloadCancelled("用户已停止")
        cmd = base_cmd(lane) + [
            "-r", "0-0", "-D", "-", "-o", os.devnull,
            "--connect-timeout", "15", "--max-time", "45", lane["url"],
        ]
        _, out, err = tracker.run_curl(cmd)
        status = re.search(r"HTTP/\S+\s+(\d{3})", out)
        code = int(status.group(1)) if status else 0
        last_code = code
        if code == 206:
            m = re.search(r"(?i)content-range:\s*bytes\s+0-0/(\d+)", out)
            if not m:
                raise RuntimeError("返回 206 但缺 Content-Range")
            return int(m.group(1))
        if code in (412, 403, 429, 500, 502, 503, 504) or code == 0:
            wait = min(30.0, (1.6 ** (attempt - 1)) * (1 + random.random() * 0.5))
            msg = err.strip()[:200] if code == 0 else ""
            log_cb(f"[probe] {tag} HTTP {code}（第 {attempt}/{retries} 次）{msg}，{wait:.1f}s 后重试")
            tracker.sleep(wait)
            continue
        raise RuntimeError(f"意外响应 HTTP {code}: {out[:200]}")
    raise RuntimeError(f"重试 {retries} 次仍失败（最后 HTTP {last_code}）")


def fetch_chunk(idx, start, end, out_path, lanes, retries=6, timeout=600, tracker=None):
    tracker = tracker or _ProcTracker()
    part = f"{out_path}.part{idx:05d}"
    expected = end - start + 1
    if os.path.isfile(part) and os.path.getsize(part) == expected:
        return idx, expected, 0.0, True
    last = ""
    for attempt in range(1, retries + 1):
        if tracker.is_stopped():
            raise DownloadCancelled("用户已停止")
        lane = lanes[(idx + attempt - 1) % len(lanes)]
        tmp = part + ".tmp"
        try:
            os.remove(tmp)
        except OSError:
            pass
        cmd = base_cmd(lane) + [
            "-r", f"{start}-{end}", "-o", tmp, "-w", "%{http_code}",
            "--connect-timeout", "15", "--max-time", str(timeout), lane["url"],
        ]
        t0 = time.time()
        _, out, _ = tracker.run_curl(cmd)
        dt = time.time() - t0
        code = out.strip()[-3:]
        ok = os.path.isfile(tmp) and os.path.getsize(tmp) == expected and code == "206"
        if ok and expected <= 16384:
            with open(tmp, "rb") as f:
                head = f.read().lower()
            if b"<!doctype" in head or b"412 precondition" in head or b"<html" in head:
                ok = False
        if ok:
            os.replace(tmp, part)
            return idx, expected, dt, False
        last = f"{lane.get('name', 'lane')} HTTP {code}，{os.path.getsize(tmp) if os.path.isfile(tmp) else 0} 字节（期望 {expected}）"
        try:
            os.remove(tmp)
        except OSError:
            pass
        if attempt < retries:
            wait = min(60.0, (1.6 ** (attempt - 1)) * (1 + random.random() * 0.5))
            tracker.sleep(wait)
    raise RuntimeError(f"分段 {idx} 重试 {retries} 次仍失败：{last}")


def run_download(
    lanes,
    out_path=None,
    connections=8,
    chunk_mb=8.0,
    retries=6,
    timeout=600,
    probe_only=False,
    keep_parts=False,
    log_cb=None,
    progress_cb=None,
    tracker=None,
):
    """可嵌入调用的下载主流程，返回最终输出路径。"""
    if log_cb is None:
        def log_cb(msg):
            with PRINT_LOCK:
                print(msg, flush=True)
    tracker = tracker or _ProcTracker()

    # 每路先探 0-0，拿到文件大小并剔除失效线路
    valid = []
    totals = set()
    for lane in lanes:
        if tracker.is_stopped():
            raise DownloadCancelled("用户已停止")
        try:
            t = probe_lane(
                lane,
                retries=min(retries, 4) if len(lanes) > 1 else retries,
                tracker=tracker,
                log_cb=log_cb,
            )
            valid.append(lane)
            totals.add(t)
            log_cb(f"[probe] {lane['name']}: 206 OK，文件大小 {human(t)}（{t} 字节）")
        except DownloadCancelled:
            raise
        except Exception as e:
            log_cb(f"[probe] {lane['name']}: 不可用 — {e}")

    if not valid:
        raise RuntimeError(
            "[probe] 所有线路都失败（412/403 等）。\n"
            "原因通常是：Cookie 里没有有效的 __pus/__puus，UA/Referer 与生成直链时不一致，或出口 IP 被风控。\n"
            "处理：每个号重新登录 -> 重新点下载拿新直链 -> 立刻复制完整 Cookie，保持相同 UA。"
        )
    if len(totals) > 1:
        raise RuntimeError(f"[probe] 各线路文件大小不一致：{sorted(totals)}，不能混拼，停止")
    total = totals.pop()
    lanes = valid
    if not out_path:
        q = parse_qs(urlparse(lanes[0]["url"]).query)
        out_path = unquote(q.get("filename", ["quark_download.bin"])[0])

    if probe_only:
        return out_path
    if total <= 0:
        raise RuntimeError("[dl] 文件大小为 0，停止")

    chunk = max(1, int(chunk_mb * 1024 * 1024))
    ranges = [(s, min(s + chunk, total) - 1) for s in range(0, total, chunk)]
    n = len(ranges)
    log_cb(f"[dl] 目标 {human(total)}，{n} 段 × {chunk_mb:g} MiB，{connections} 并发，{len(lanes)} 路账号，输出 {out_path}")

    t0 = time.time()
    done = 0
    with ThreadPoolExecutor(max_workers=max(1, connections)) as ex:
        futs = {
            ex.submit(fetch_chunk, i, s, e, out_path, lanes, retries, timeout, tracker): i
            for i, (s, e) in enumerate(ranges)
        }
        try:
            for fut in as_completed(futs):
                idx, nbytes, dt, skipped = fut.result()
                done += nbytes
                el = max(0.001, time.time() - t0)
                pct = done / total * 100.0
                avg_spd = done / el
                tag = "已存在" if skipped else f"{human(nbytes / dt if dt else nbytes)}/s"
                log_cb(f"[dl] {idx + 1}/{n} 段完成 {pct:5.1f}%  均速 {human(avg_spd)}/s  本段 {tag}")
                if progress_cb:
                    progress_cb(pct, f"{human(avg_spd)}/s")
        except DownloadCancelled:
            tracker.cancel_all()
            for f in futs:
                f.cancel()
            raise
        except Exception as e:
            tracker.cancel_all()
            for f in futs:
                f.cancel()
            raise RuntimeError(f"[dl] 中止：{e}") from e

    if tracker.is_stopped():
        raise DownloadCancelled("用户已停止")

    log_cb(f"[merge] 正在合并 {n} 个分片…")
    merge = out_path + ".merging"
    if os.path.exists(merge):
        os.remove(merge)
    with open(merge, "wb") as fo:
        for i in range(n):
            if tracker.is_stopped():
                raise DownloadCancelled("用户已停止")
            with open(f"{out_path}.part{i:05d}", "rb") as fi:
                shutil.copyfileobj(fi, fo, 4 * 1024 * 1024)
    got = os.path.getsize(merge)
    if got != total:
        raise RuntimeError(f"[dl] 合并后大小 {got} != {total}，保留 {merge} 与分片供排查")
    os.replace(merge, out_path)
    if not keep_parts:
        for i in range(n):
            try:
                os.remove(f"{out_path}.part{i:05d}")
            except OSError:
                pass
    el = max(0.001, time.time() - t0)
    log_cb(f"[done] {out_path}  {human(total)}  用时 {el:.0f}s  平均 {human(total / el)}/s")
    if progress_cb:
        progress_cb(100.0, f"平均 {human(total / el)}/s")
    return out_path


def main():
    ap = argparse.ArgumentParser(description="夸克直链多线程 Range 下载器（经 curl.exe）")
    ap.add_argument("--url", default="", help="夸克直链（完整 URL）；用 --lanes 时可省略")
    ap.add_argument("--lanes", default=None, help="多账号线路 JSON 文件：[{name,url,cookie,ua,referer}, ...]")
    ap.add_argument("--out", default=None, help="输出文件名（默认取 URL 里的 filename）")
    ap.add_argument("--cookie", default=os.environ.get("QUARK_COOKIE", ""), help="Cookie 字符串，或设置环境变量 QUARK_COOKIE")
    ap.add_argument("--cookie-file", default=None, help="Cookie 文件：Netscape cookies.txt 或单行 name=value; ...")
    ap.add_argument("--ua", default=DEFAULT_UA, help="User-Agent，必须与生成直链时一致")
    ap.add_argument("--referer", default="https://pan.quark.cn/")
    ap.add_argument("--connections", type=int, default=8, help="并发连接数，建议 8-16")
    ap.add_argument("--chunk-mb", type=float, default=4.0, help="每段大小（MiB），风控期可降到 4")
    ap.add_argument("--retries", type=int, default=6, help="单段最大重试次数")
    ap.add_argument("--timeout", type=int, default=600, help="单段 curl 超时（秒）")
    ap.add_argument("--probe-only", action="store_true", help="只探测链接是否可用")
    ap.add_argument("--keep-parts", action="store_true", help="完成后保留分片文件")
    a = ap.parse_args()

    lanes = []
    if a.lanes:
        with open(a.lanes, "r", encoding="utf-8-sig") as f:
            raw = json.load(f)
        if isinstance(raw, dict):
            raw = raw.get("lanes") or []
        for i, l in enumerate(raw):
            if not isinstance(l, dict) or not l.get("url"):
                continue
            lanes.append({
                "name": l.get("name") or f"lane{i + 1}",
                "url": l["url"],
                "cookie": l.get("cookie") or a.cookie,
                "cookie_file": l.get("cookie_file"),
                "ua": l.get("ua") or a.ua,
                "referer": l.get("referer") or a.referer,
            })
        if not lanes:
            ap.error("--lanes 文件里没有有效线路（需要 url）")
    else:
        if not a.cookie and not a.cookie_file:
            ap.error("必须提供 --cookie / --cookie-file，或 --lanes 多账号文件")
        if not a.url:
            ap.error("必须提供 --url 或 --lanes")
        lanes = [{
            "name": "lane1",
            "url": a.url,
            "cookie": a.cookie,
            "cookie_file": None if a.cookie else a.cookie_file,
            "ua": a.ua,
            "referer": a.referer,
        }]

    try:
        run_download(
            lanes=lanes,
            out_path=a.out,
            connections=a.connections,
            chunk_mb=a.chunk_mb,
            retries=a.retries,
            timeout=a.timeout,
            probe_only=a.probe_only,
            keep_parts=a.keep_parts,
        )
    except Exception as e:
        raise SystemExit(str(e))


if __name__ == "__main__":
    main()
