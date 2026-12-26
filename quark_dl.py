#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
quark_dl.py — 夸克网盘直链多线程 Range 下载器

为什么用 curl.exe：夸克 CDN 会按 TLS 指纹风控，Windows 自带的 curl.exe 走
Schannel，指纹接近浏览器；Python requests/urllib、BITS、IDM 更容易吃 412。

用法（先拿到完整的 Cookie，必须包含 __puus）：
  python quark_dl.py --url "https://dl-pc-zb.drive.quark.cn/..." \
      --cookie "__pus=...; __puus=...; ..." --out a.dmg --connections 12 --chunk-mb 4
"""
import argparse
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
        _s.reconfigure(encoding="utf-8", errors="replace")
    except Exception:
        pass

PRINT_LOCK = threading.Lock()
CREATE_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def human(n):
    n = float(n)
    for unit in ("B", "KiB", "MiB", "GiB", "TiB"):
        if n < 1024 or unit == "TiB":
            return f"{n:.1f} {unit}" if unit != "B" else f"{int(n)} B"
        n /= 1024.0


def base_cmd(a, lane):
    cmd = [CURL, "-sS", "-L", "-A", lane["ua"], "-e", lane["referer"], "-H", "Accept: */*"]
    if lane.get("cookie_file"):
        if not os.path.isfile(lane["cookie_file"]):
            raise SystemExit(f"Cookie 文件不存在：{lane['cookie_file']}")
        cmd += ["-b", lane["cookie_file"]]
    else:
        cmd += ["-b", lane["cookie"]]
    return cmd


def probe_lane(a, lane, tries=None):
    tries = tries or a.retries
    last_code = None
    tag = lane.get("name", "lane")
    for attempt in range(1, tries + 1):
        cmd = base_cmd(a, lane) + [
            "-r", "0-0", "-D", "-", "-o", os.devnull,
            "--connect-timeout", "15", "--max-time", "45", lane["url"],
        ]
        p = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", creationflags=CREATE_NO_WINDOW)
        out = p.stdout or ""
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
            msg = p.stderr.strip()[:200] if code == 0 else ""
            print(f"[probe] {tag} HTTP {code}（第 {attempt}/{tries} 次）{msg}，{wait:.1f}s 后重试", flush=True)
            time.sleep(wait)
            continue
        raise RuntimeError(f"意外响应 HTTP {code}: {(p.stdout or '')[:200]}")
    raise RuntimeError(f"重试 {tries} 次仍失败（最后 HTTP {last_code}）")


def fetch_chunk(idx, start, end, a, lanes):
    part = f"{a.out}.part{idx:05d}"
    expected = end - start + 1
    if os.path.isfile(part) and os.path.getsize(part) == expected:
        return idx, expected, 0.0, True
    last = ""
    for attempt in range(1, a.retries + 1):
        lane = lanes[(idx + attempt - 1) % len(lanes)]
        tmp = part + ".tmp"
        try:
            os.remove(tmp)
        except OSError:
            pass
        cmd = base_cmd(a, lane) + [
            "-r", f"{start}-{end}", "-o", tmp, "-w", "%{http_code}",
            "--connect-timeout", "15", "--max-time", str(a.timeout), lane["url"],
        ]
        t0 = time.time()
        p = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", creationflags=CREATE_NO_WINDOW)
        dt = time.time() - t0
        code = (p.stdout or "").strip()[-3:]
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
        if attempt < a.retries:
            wait = min(60.0, (1.6 ** (attempt - 1)) * (1 + random.random() * 0.5))
            time.sleep(wait)
    raise RuntimeError(f"分段 {idx} 重试 {a.retries} 次仍失败：{last}")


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
        import json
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

    # 每路先探 0-0，拿到文件大小并剔除失效线路
    valid = []
    totals = set()
    for lane in lanes:
        try:
            t = probe_lane(a, lane, tries=min(a.retries, 4) if len(lanes) > 1 else a.retries)
            valid.append(lane)
            totals.add(t)
            print(f"[probe] {lane['name']}: 206 OK，文件大小 {human(t)}（{t} 字节）", flush=True)
        except Exception as e:
            print(f"[probe] {lane['name']}: 不可用 — {e}", flush=True)
    if not valid:
        raise SystemExit(
            "[probe] 所有线路都失败（412/403 等）。\n"
            "原因通常是：Cookie 里没有有效的 __pus/__puus，UA/Referer 与生成直链时不一致，或出口 IP 被风控。\n"
            "处理：每个号重新登录 -> 重新点下载拿新直链 -> 立刻复制完整 Cookie，保持相同 UA。"
        )
    if len(totals) > 1:
        raise SystemExit(f"[probe] 各线路文件大小不一致：{sorted(totals)}，不能混拼，停止")
    total = totals.pop()
    lanes = valid
    if not a.out:
        q = parse_qs(urlparse(lanes[0]["url"]).query)
        a.out = unquote(q.get("filename", ["quark_download.bin"])[0])

    if a.probe_only:
        return
    if total <= 0:
        raise SystemExit("[dl] 文件大小为 0，停止")

    chunk = max(1, int(a.chunk_mb * 1024 * 1024))
    ranges = [(s, min(s + chunk, total) - 1) for s in range(0, total, chunk)]
    n = len(ranges)
    print(f"[dl] 目标 {human(total)}，{n} 段 × {a.chunk_mb} MiB，{a.connections} 并发，{len(lanes)} 路账号，输出 {a.out}", flush=True)

    t0 = time.time()
    done = 0
    failed = None
    with ThreadPoolExecutor(max_workers=max(1, a.connections)) as ex:
        futs = {ex.submit(fetch_chunk, i, s, e, a, lanes): i for i, (s, e) in enumerate(ranges)}
        try:
            for fut in as_completed(futs):
                idx, nbytes, dt, skipped = fut.result()
                done += nbytes
                el = max(0.001, time.time() - t0)
                with PRINT_LOCK:
                    tag = "已存在" if skipped else f"{human(nbytes / dt if dt else nbytes)}/s"
                    print(f"[dl] {idx + 1}/{n} 段完成 {done / total * 100:5.1f}%  均速 {human(done / el)}/s  本段 {tag}", flush=True)
        except Exception as e:
            failed = e
            for f in futs:
                f.cancel()
            raise SystemExit(f"[dl] 中止：{e}")

    merge = a.out + ".merging"
    if os.path.exists(merge):
        os.remove(merge)
    with open(merge, "wb") as fo:
        for i in range(n):
            with open(f"{a.out}.part{i:05d}", "rb") as fi:
                shutil.copyfileobj(fi, fo, 4 * 1024 * 1024)
    got = os.path.getsize(merge)
    if got != total:
        raise SystemExit(f"[dl] 合并后大小 {got} != {total}，保留 {merge} 与分片供排查")
    os.replace(merge, a.out)
    if not a.keep_parts:
        for i in range(n):
            try:
                os.remove(f"{a.out}.part{i:05d}")
            except OSError:
                pass
    el = max(0.001, time.time() - t0)
    print(f"[done] {a.out}  {human(total)}  用时 {el:.0f}s  平均 {human(total / el)}/s", flush=True)


if __name__ == "__main__":
    main()
