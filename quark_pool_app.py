#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""zza夸克下载器 — 夸克账号池 + 分享解析 + 多账号分片下载（Tkinter GUI）"""
import json
import os
import random
import re
import shutil
import socket
import subprocess
import sys
import threading
import time
import uuid
from concurrent.futures import ThreadPoolExecutor, as_completed

import tkinter as tk
from tkinter import ttk, messagebox, scrolledtext, filedialog

HERE = os.path.dirname(os.path.abspath(__file__))
if HERE not in sys.path:
    sys.path.insert(0, HERE)
import quark_api as api  # noqa: E402

APP_DIR = os.path.join(os.environ.get("LOCALAPPDATA", os.path.expanduser("~")), "QuarkPoolDownloader")
ACCOUNTS_FILE = os.path.join(APP_DIR, "accounts.json")
PROFILES_DIR = os.path.join(APP_DIR, "profiles")
TASKS_DIR = os.path.join(APP_DIR, "tasks")
DEFAULT_OUT = os.environ.get("QUARK_OUT_DIR") or (
    r"D:\夸克" if os.path.isdir("D:\\") else os.path.join(os.path.expanduser("~"), "Downloads", "夸克")
)
DOWNLOADER = os.path.join(HERE, "quark_dl.py")
CDP_HELPER = os.path.join(HERE, "qk_cdp.mjs")
CREATE_NO_WINDOW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


def find_edge():
    for p in (
        r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
    ):
        if os.path.isfile(p):
            return p
    return shutil.which("msedge.exe")


def find_node():
    p = shutil.which("node")
    if p:
        return p
    for c in (r"C:\Program Files\nodejs\node.exe", r"C:\Program Files (x86)\nodejs\node.exe"):
        if os.path.isfile(c):
            return c
    return None


def free_port():
    for _ in range(60):
        port = random.randint(9410, 9550)
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        try:
            s.bind(("127.0.0.1", port))
            return port
        except OSError:
            continue
        finally:
            s.close()
    raise RuntimeError("找不到可用端口")


def human(n):
    try:
        n = float(n)
    except Exception:
        return ""
    for u in ("B", "KiB", "MiB", "GiB", "TiB"):
        if n < 1024 or u == "TiB":
            return f"{n:.1f} {u}" if u != "B" else f"{int(n)} B"
        n /= 1024.0
    return ""


def sanitize_name(name):
    name = (name or "").replace("\\", "/").split("/")[-1]
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]', "_", name).strip(" .")
    return name or "quark_download.bin"


def cookies_to_header(cookies):
    """CDP cookies -> Cookie header。优先 path=/ 且 domain=.quark.cn 的值。"""
    best = {}
    for c in sorted(
        cookies or [],
        key=lambda c: (c.get("path") == "/", c.get("domain") == ".quark.cn"),
    ):
        n = c.get("name")
        if n:
            best[n] = c.get("value") or ""
    return "; ".join(f"{k}={v}" for k, v in best.items())


def cookie_uid(cookie):
    for part in (cookie or "").split(";"):
        part = part.strip()
        if part.startswith("__uid="):
            return part.split("=", 1)[1]
    return ""


def load_accounts():
    try:
        with open(ACCOUNTS_FILE, "r", encoding="utf-8") as f:
            data = json.load(f)
        if isinstance(data, dict):
            data = data.get("accounts", [])
        return data if isinstance(data, list) else []
    except Exception:
        return []


def save_accounts(accounts):
    os.makedirs(APP_DIR, exist_ok=True)
    tmp = ACCOUNTS_FILE + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(accounts, f, ensure_ascii=False, indent=1)
    os.replace(tmp, ACCOUNTS_FILE)


class App(tk.Tk):
    def __init__(self):
        super().__init__()
        self.title("zza夸克下载器 · 夸克账号池")
        self.geometry("1000x760")
        self.minsize(900, 680)

        for d in (APP_DIR, PROFILES_DIR, TASKS_DIR, DEFAULT_OUT):
            os.makedirs(d, exist_ok=True)

        self.accounts = load_accounts()
        self.accounts_lock = threading.Lock()
        self.share_state = None
        self.dir_stack = []  # [(fid, name)]
        self.current_files = []
        self.file_by_iid = {}
        self.dl_proc = None
        self.login_proc = None
        self.login_port = None
        self.login_dialog = None
        self.login_status = None
        self.login_capture_btn = None
        self._last_dir_request = 0

        self.edge = find_edge()
        self.node = find_node()

        self._build_ui()
        self._render_accounts()
        self.protocol("WM_DELETE_WINDOW", self.on_close)
        self.log(f"数据目录：{APP_DIR}")
        self.log(f"默认输出：{DEFAULT_OUT}")
        if not self.edge:
            self.log("警告：没找到 Edge，添加账号会失败")
        if not self.node:
            self.log("警告：没找到 Node.js，CDP Cookie 抓取会失败")

    # ---------------- UI ----------------
    def _build_ui(self):
        pad = {"padx": 6, "pady": 4}

        # 账号池
        acc = ttk.LabelFrame(self, text="① 账号池 — 在这里登录你自己的夸克账号", padding=6)
        acc.pack(fill="x", **pad)
        cols = ("nick", "status", "updated")
        self.acc_tree = ttk.Treeview(acc, columns=cols, show="headings", height=6, selectmode="extended")
        self.acc_tree.heading("nick", text="账号昵称")
        self.acc_tree.heading("status", text="状态")
        self.acc_tree.heading("updated", text="更新时间")
        self.acc_tree.column("nick", width=260)
        self.acc_tree.column("status", width=130)
        self.acc_tree.column("updated", width=170)
        self.acc_tree.pack(fill="x")
        btns = ttk.Frame(acc)
        btns.pack(fill="x", pady=(6, 0))
        ttk.Button(btns, text="添加账号（在 Edge 里登录）", command=self.add_login).pack(side="left", padx=3)
        ttk.Button(btns, text="手动粘贴 Cookie", command=self.add_manual).pack(side="left", padx=3)
        ttk.Button(btns, text="刷新登录状态", command=self.refresh_accounts).pack(side="left", padx=3)
        ttk.Button(btns, text="删除所选", command=self.delete_selected).pack(side="left", padx=3)
        ttk.Button(btns, text="打开下载目录", command=self.open_out_dir).pack(side="right", padx=3)

        # 分享链接
        share = ttk.LabelFrame(self, text="② 分享链接 — 解析后选一个文件", padding=6)
        share.pack(fill="both", expand=True, **pad)
        row = ttk.Frame(share)
        row.pack(fill="x")
        ttk.Label(row, text="链接：").pack(side="left")
        self.url_var = tk.StringVar()
        ttk.Entry(row, textvariable=self.url_var).pack(side="left", fill="x", expand=True, padx=4)
        ttk.Label(row, text="提取码：").pack(side="left")
        self.pwd_var = tk.StringVar()
        ttk.Entry(row, textvariable=self.pwd_var, width=8).pack(side="left", padx=4)
        ttk.Button(row, text="解析分享", command=self.parse_share).pack(side="left", padx=4)

        nav = ttk.Frame(share)
        nav.pack(fill="x", pady=(6, 0))
        self.path_var = tk.StringVar(value="根目录")
        ttk.Label(nav, textvariable=self.path_var).pack(side="left")
        ttk.Button(nav, text="上一级", command=self.go_up).pack(side="right")

        fcols = ("name", "size", "type")
        self.file_tree = ttk.Treeview(share, columns=fcols, show="headings", height=7, selectmode="browse")
        self.file_tree.heading("name", text="文件名")
        self.file_tree.heading("size", text="大小")
        self.file_tree.heading("type", text="类型")
        self.file_tree.column("name", width=560)
        self.file_tree.column("size", width=120, anchor="e")
        self.file_tree.column("type", width=100)
        self.file_tree.pack(fill="both", expand=True, pady=(6, 0))
        self.file_tree.bind("<Double-1>", self.on_file_double)
        self.file_tree.bind("<<TreeviewSelect>>", self.on_file_select)

        # 下载
        dl = ttk.LabelFrame(self, text="③ 下载 — 所有账号各自取直链后分片混跑", padding=6)
        dl.pack(fill="x", **pad)
        r1 = ttk.Frame(dl)
        r1.pack(fill="x")
        ttk.Label(r1, text="保存到：").pack(side="left")
        self.out_var = tk.StringVar(value=DEFAULT_OUT)
        ttk.Entry(r1, textvariable=self.out_var, width=46).pack(side="left", padx=4)
        ttk.Button(r1, text="选择", command=self.choose_out).pack(side="left")
        ttk.Label(r1, text="每账号连接数：").pack(side="left", padx=(12, 0))
        self.conn_var = tk.IntVar(value=4)
        ttk.Spinbox(r1, from_=1, to=16, textvariable=self.conn_var, width=5).pack(side="left", padx=4)
        ttk.Label(r1, text="每段 MiB：").pack(side="left")
        self.chunk_var = tk.DoubleVar(value=8.0)
        ttk.Spinbox(r1, from_=1, to=64, textvariable=self.chunk_var, width=5).pack(side="left", padx=4)

        r2 = ttk.Frame(dl)
        r2.pack(fill="x", pady=(6, 0))
        self.sel_var = tk.StringVar(value="未选择文件")
        ttk.Label(r2, textvariable=self.sel_var).pack(side="left")
        self.stop_btn = ttk.Button(r2, text="停止", command=self.stop_download, state="disabled")
        self.stop_btn.pack(side="right", padx=3)
        self.start_btn = ttk.Button(r2, text="开始下载", command=self.start_download)
        self.start_btn.pack(side="right", padx=3)

        self.progress_var = tk.DoubleVar(value=0.0)
        self.progress = ttk.Progressbar(dl, maximum=100, variable=self.progress_var)
        self.progress.pack(fill="x", pady=(8, 2))
        self.status_var = tk.StringVar(value="就绪")
        ttk.Label(dl, textvariable=self.status_var).pack(anchor="w")

        # 日志
        logf = ttk.LabelFrame(self, text="日志", padding=4)
        logf.pack(fill="both", expand=True, **pad)
        self.log_text = scrolledtext.ScrolledText(logf, height=10, state="disabled", wrap="word")
        self.log_text.pack(fill="both", expand=True)

    def log(self, msg):
        if threading.current_thread() is threading.main_thread():
            self._log(msg)
        else:
            self.after(0, self._log, msg)

    def _log(self, msg):
        try:
            self.log_text.configure(state="normal")
            self.log_text.insert("end", f"[{time.strftime('%H:%M:%S')}] {msg}\n")
            self.log_text.see("end")
            self.log_text.configure(state="disabled")
        except Exception:
            pass

    def set_status(self, text):
        if threading.current_thread() is threading.main_thread():
            self.status_var.set(text)
        else:
            self.after(0, self.status_var.set, text)

    def choose_out(self):
        d = filedialog.askdirectory(initialdir=self.out_var.get() or DEFAULT_OUT)
        if d:
            self.out_var.set(d)

    def open_out_dir(self):
        os.makedirs(self.out_var.get() or DEFAULT_OUT, exist_ok=True)
        try:
            os.startfile(self.out_var.get() or DEFAULT_OUT)
        except Exception as e:
            messagebox.showerror("打开失败", str(e))

    # ---------------- accounts ----------------
    def _render_accounts(self):
        self.acc_tree.delete(*self.acc_tree.get_children())
        with self.accounts_lock:
            accs = list(self.accounts)
        for a in accs:
            st = {"ok": "✅ 可用", "expired": "❌ 已失效"}.get(a.get("status"), a.get("status") or "未检查")
            ts = a.get("last_check") or a.get("created")
            tstr = time.strftime("%m-%d %H:%M", time.localtime(ts)) if ts else ""
            self.acc_tree.insert("", "end", iid=a["id"], values=(a.get("nickname") or "-", st, tstr))

    def add_login(self):
        if not self.edge:
            messagebox.showerror("缺少 Edge", "没找到 Microsoft Edge")
            return
        if not self.node:
            messagebox.showerror("缺少 Node.js", "没找到 node.exe，无法抓取 Cookie")
            return
        if self.login_dialog is not None and self.login_dialog.winfo_exists():
            self.login_dialog.lift()
            return
        os.makedirs(PROFILES_DIR, exist_ok=True)
        port = free_port()
        prof = os.path.join(PROFILES_DIR, uuid.uuid4().hex[:10])
        try:
            self.login_proc = subprocess.Popen(
                [
                    self.edge, f"--remote-debugging-port={port}", f"--user-data-dir={prof}",
                    "--no-first-run", "--no-default-browser-check", "--new-window",
                    "https://pan.quark.cn/?fr=pc&platform=pc",
                ],
                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
            )
        except Exception as e:
            messagebox.showerror("启动 Edge 失败", str(e))
            return
        self.login_port = port
        self.login_profile = prof

        dlg = tk.Toplevel(self)
        dlg.title("添加账号")
        dlg.geometry("520x230")
        dlg.transient(self)
        self.login_dialog = dlg
        tk.Label(
            dlg, justify="left", anchor="w",
            text=("1. 在弹出的 Edge 窗口里登录夸克网盘（扫码 / 手机号都行）\n"
                  "2. 等页面进入网盘主页后，回来点下面的按钮\n"
                  "3. 抓取成功后会自动关闭这个专用浏览器窗口"),
        ).pack(fill="x", padx=12, pady=(12, 6))
        self.login_status = tk.StringVar(value="等待登录…")
        tk.Label(dlg, textvariable=self.login_status, fg="#1f5fff", justify="left", wraplength=490).pack(fill="x", padx=12)
        row = ttk.Frame(dlg)
        row.pack(pady=12)
        self.login_capture_btn = ttk.Button(row, text="我已登录，抓取 Cookie", command=self.capture_login)
        self.login_capture_btn.pack(side="left", padx=6)
        ttk.Button(row, text="取消", command=self.cancel_login).pack(side="left", padx=6)
        dlg.protocol("WM_DELETE_WINDOW", self.cancel_login)

    def _close_login_browser(self):
        port, proc = self.login_port, self.login_proc
        self.login_port = None
        self.login_proc = None
        if port and self.node:
            try:
                subprocess.run(
                    [self.node, CDP_HELPER, "close", str(port)],
                    capture_output=True, timeout=10, creationflags=CREATE_NO_WINDOW,
                )
            except Exception:
                pass
        if proc is not None:
            try:
                if proc.poll() is None:
                    subprocess.run(
                        ["taskkill", "/F", "/T", "/PID", str(proc.pid)],
                        capture_output=True, timeout=10, creationflags=CREATE_NO_WINDOW,
                    )
            except Exception:
                pass

    def cancel_login(self):
        self._close_login_browser()
        if self.login_dialog is not None:
            try:
                self.login_dialog.destroy()
            except Exception:
                pass
            self.login_dialog = None

    def capture_login(self):
        if not self.login_port:
            return
        if self.login_capture_btn is not None:
            self.login_capture_btn.configure(state="disabled")
        if self.login_status is not None:
            self.login_status.set("正在抓取 Cookie…")
        threading.Thread(target=self._capture_login_thread, args=(self.login_port,), daemon=True).start()

    def _capture_login_thread(self, port):
        try:
            r = subprocess.run(
                [self.node, CDP_HELPER, "cookies", str(port)],
                capture_output=True, text=True, encoding="utf-8", errors="replace",
                timeout=40, creationflags=CREATE_NO_WINDOW,
            )
            if r.returncode != 0:
                raise RuntimeError(r.stderr.strip() or "CDP 抓取失败")
            cookies = json.loads(r.stdout.strip() or "[]")
            header = cookies_to_header(cookies)
            if "__pus" not in header or "__puus" not in header:
                self.after(0, lambda: self.login_status.set("还没检测到完整登录（缺 __pus/__puus），登录完成后再点一次"))
                return
            info, header = api.account_info(header)
            nickname = info.get("nickname") or "未知账号"
            now = int(time.time())
            uid = cookie_uid(header)
            with self.accounts_lock:
                existing = next(
                    (a for a in self.accounts if uid and cookie_uid(a.get("cookie", "")) == uid), None
                )
                if existing is not None:
                    existing.update({"nickname": nickname, "cookie": header, "status": "ok", "last_check": now})
                    action = "已更新（同一账号不重复添加）"
                else:
                    self.accounts.append({
                        "id": uuid.uuid4().hex[:12], "nickname": nickname, "cookie": header,
                        "status": "ok", "created": now, "last_check": now,
                    })
                    action = "已添加"
                save_accounts(self.accounts)
            self.log(f"账号{action}：{nickname}")
            self._close_login_browser()
            self.after(0, self._close_login_dialog)
            self.after(0, self._render_accounts)
        except Exception as e:
            msg = str(e)
            self.after(0, lambda: self.login_status.set(f"抓取失败：{msg}"))

    def _close_login_dialog(self):
        if self.login_dialog is not None:
            try:
                self.login_dialog.destroy()
            except Exception:
                pass
            self.login_dialog = None

    def add_manual(self):
        dlg = tk.Toplevel(self)
        dlg.title("手动粘贴 Cookie")
        dlg.geometry("640x240")
        dlg.transient(self)
        tk.Label(
            dlg, justify="left", anchor="w",
            text="粘贴完整 Cookie（必须包含 __pus、__puus；可以整段粘贴 Request Headers 里的 Cookie）",
        ).pack(fill="x", padx=10, pady=(10, 4))
        txt = tk.Text(dlg, height=6)
        txt.pack(fill="both", expand=True, padx=10)

        def ok():
            val = txt.get("1.0", "end").strip()
            if not val:
                return
            dlg.destroy()
            threading.Thread(target=self._manual_verify, args=(val,), daemon=True).start()

        row = ttk.Frame(dlg)
        row.pack(pady=8)
        ttk.Button(row, text="验证并添加", command=ok).pack(side="left", padx=6)
        ttk.Button(row, text="取消", command=dlg.destroy).pack(side="left", padx=6)

    def _manual_verify(self, cookie):
        try:
            info, cookie = api.account_info(cookie)
            nickname = info.get("nickname") or "未知账号"
            now = int(time.time())
            uid = cookie_uid(cookie)
            with self.accounts_lock:
                existing = next(
                    (a for a in self.accounts if uid and cookie_uid(a.get("cookie", "")) == uid), None
                )
                if existing is not None:
                    existing.update({"nickname": nickname, "cookie": cookie, "status": "ok", "last_check": now})
                    action = "已更新（同一账号不重复添加）"
                else:
                    self.accounts.append({
                        "id": uuid.uuid4().hex[:12], "nickname": nickname, "cookie": cookie,
                        "status": "ok", "created": now, "last_check": now,
                    })
                    action = "已添加"
                save_accounts(self.accounts)
            self.log(f"账号{action}（手动）：{nickname}")
            self.after(0, self._render_accounts)
        except Exception as e:
            self.after(0, messagebox.showerror, "Cookie 无效", str(e))

    def refresh_accounts(self):
        if not self.accounts:
            return
        self.set_status("正在检查所有账号登录状态…")
        accs = list(self.accounts)

        def work():
            def check(a):
                ck = api.refresh_session(a["cookie"])
                info, ck2 = api.account_info(ck)
                return a, info, ck2

            with ThreadPoolExecutor(max_workers=min(6, len(accs))) as ex:
                futs = {ex.submit(check, a): a for a in accs}
                for fut in as_completed(futs):
                    a = futs[fut]
                    try:
                        _, info, ck2 = fut.result()
                        with self.accounts_lock:
                            a["cookie"] = ck2
                            a["nickname"] = info.get("nickname") or a.get("nickname") or "未知账号"
                            a["status"] = "ok"
                            a["last_check"] = int(time.time())
                        self.log(f"账号可用：{a['nickname']}")
                    except Exception as e:
                        with self.accounts_lock:
                            a["status"] = "expired"
                            a["last_check"] = int(time.time())
                        self.log(f"账号失效：{a.get('nickname') or a['id']} — {e}")
            with self.accounts_lock:
                save_accounts(self.accounts)
            self.after(0, self._render_accounts)
            self.set_status("账号检查完成")

        threading.Thread(target=work, daemon=True).start()

    def delete_selected(self):
        iids = self.acc_tree.selection()
        if not iids:
            return
        if not messagebox.askyesno("删除账号", f"从账号池移除选中的 {len(iids)} 个账号？（不会注销账号）"):
            return
        with self.accounts_lock:
            self.accounts = [a for a in self.accounts if a["id"] not in iids]
            save_accounts(self.accounts)
        self._render_accounts()
        self.log("已移除选中账号")

    # ---------------- share ----------------
    def _pick_account(self):
        with self.accounts_lock:
            for a in self.accounts:
                if a.get("status") == "ok":
                    return a
            return self.accounts[0] if self.accounts else None

    def parse_share(self):
        url = self.url_var.get().strip()
        if not url:
            messagebox.showwarning("缺少链接", "先粘贴夸克分享链接")
            return
        acc = self._pick_account()
        if acc is None:
            messagebox.showwarning("没有账号", "先在账号池里添加并登录一个账号")
            return
        try:
            pwd_id, passcode = api.parse_share_url(url, self.pwd_var.get())
        except Exception as e:
            messagebox.showerror("链接无效", str(e))
            return
        self.set_status("正在解析分享…")

        def work():
            try:
                cookie = api.refresh_session(acc["cookie"])
                stoken, cookie = api.share_token(cookie, pwd_id, passcode)
                files, cookie = api.share_detail(cookie, pwd_id, stoken, "0")
                with self.accounts_lock:
                    acc["cookie"] = cookie
                    acc["status"] = "ok"
                    save_accounts(self.accounts)
                self.share_state = {"pwd_id": pwd_id, "passcode": passcode, "stoken": stoken, "pdir_fid": "0"}
                self.dir_stack = [("0", "根目录")]
                self.after(0, lambda: self._show_files(files, "根目录"))
                self.log(f"分享解析成功，根目录 {len(files)} 项")
            except Exception as e:
                self.log(f"分享解析失败：{e}")
                self.after(0, messagebox.showerror, "解析失败", str(e))
            finally:
                self.set_status("就绪")

        threading.Thread(target=work, daemon=True).start()

    def on_file_select(self, _event=None):
        sel = self.file_tree.selection()
        if not sel or sel[0] not in self.file_by_iid:
            return
        f = self.file_by_iid[sel[0]]
        if f.get("dir"):
            self.sel_var.set("📁 " + (f.get("file_name") or "") + "（双击进入）")
        else:
            self.sel_var.set("📄 " + (f.get("file_name") or "") + "  " + human(f.get("size") or 0))

    def _show_files(self, files, label):
        self.file_tree.delete(*self.file_tree.get_children())
        self.file_by_iid = {}
        self.current_files = files
        self.sel_var.set("未选择文件")
        for i, f in enumerate(files):
            iid = str(i)
            typ = "文件夹" if f.get("dir") else "文件"
            self.file_by_iid[iid] = f
            self.file_tree.insert(
                "", "end", iid=iid,
                values=(f.get("file_name") or "", "" if f.get("dir") else human(f.get("size") or 0), typ),
            )
        self.path_var.set(label)

    def _enter_dir(self, f):
        if not self.share_state:
            return
        acc = self._pick_account()
        if acc is None:
            return
        self.set_status("读取文件夹…")

        def work():
            try:
                cookie = api.refresh_session(acc["cookie"])
                files, cookie = api.share_detail(
                    cookie, self.share_state["pwd_id"], self.share_state["stoken"], f["fid"]
                )
                with self.accounts_lock:
                    acc["cookie"] = cookie
                    save_accounts(self.accounts)
                self.dir_stack.append((f["fid"], f.get("file_name") or f["fid"]))
                name = f.get("file_name") or f["fid"]
                self.share_state["pdir_fid"] = f["fid"]
                self.after(0, lambda: self._show_files(files, "/".join(x[1] for x in self.dir_stack)))
            except Exception as e:
                self.log(f"进入目录失败：{e}")
            finally:
                self.set_status("就绪")

        threading.Thread(target=work, daemon=True).start()

    def go_up(self):
        if len(self.dir_stack) <= 1 or not self.share_state:
            return
        fid = self.dir_stack[-2][0]
        acc = self._pick_account()
        if acc is None:
            return
        self.dir_stack.pop()

        def work():
            try:
                cookie = api.refresh_session(acc["cookie"])
                files, cookie = api.share_detail(cookie, self.share_state["pwd_id"], self.share_state["stoken"], fid)
                with self.accounts_lock:
                    acc["cookie"] = cookie
                    save_accounts(self.accounts)
                self.share_state["pdir_fid"] = fid
                self.after(0, lambda: self._show_files(files, "/".join(x[1] for x in self.dir_stack)))
            except Exception as e:
                self.log(f"返回上级失败：{e}")

        threading.Thread(target=work, daemon=True).start()

    def on_file_double(self, _event=None):
        sel = self.file_tree.selection()
        if not sel:
            return
        f = self.file_by_iid.get(sel[0])
        if f and f.get("dir"):
            self._enter_dir(f)

    # ---------------- download ----------------
    def start_download(self):
        if self.dl_proc is not None and self.dl_proc.poll() is None:
            messagebox.showinfo("正在下载", "已有下载任务在跑")
            return
        if not self.share_state:
            messagebox.showwarning("没有解析", "先解析分享链接")
            return
        sel = self.file_tree.selection()
        if not sel:
            messagebox.showwarning("没选文件", "在列表里选一个文件（双进目录）")
            return
        f = self.file_by_iid.get(sel[0])
        if not f or f.get("dir"):
            messagebox.showwarning("选中的是文件夹", "请选择一个具体文件")
            return
        with self.accounts_lock:
            accounts = [a for a in self.accounts if a.get("cookie")]
        if not accounts:
            messagebox.showwarning("没有账号", "先添加账号")
            return
        try:
            per = int(self.conn_var.get())
            chunk = float(self.chunk_var.get())
        except Exception:
            messagebox.showerror("参数错误", "连接数或分段大小无效")
            return
        per = max(1, min(16, per))
        out_dir = (self.out_var.get() or DEFAULT_OUT).strip()
        try:
            os.makedirs(out_dir, exist_ok=True)
        except Exception as e:
            messagebox.showerror("目录不可用", str(e))
            return
        filename = sanitize_name(f.get("file_name") or "")
        out_path = os.path.join(out_dir, filename)
        if os.path.exists(out_path):
            if not messagebox.askyesno("文件已存在", f"{out_path}\n已存在，继续会续传/覆盖，是否继续？"):
                return
        self.start_btn.configure(state="disabled")
        self.stop_btn.configure(state="normal")
        self.progress_var.set(0.0)
        pwd_id = self.share_state["pwd_id"]
        passcode = self.share_state["passcode"]
        pdir_fid = self.share_state["pdir_fid"]
        fid = f["fid"]
        file_size = int(f.get("size") or 0)
        self.set_status("开始解析各账号直链…")
        threading.Thread(
            target=self._download_worker,
            args=(accounts, pwd_id, passcode, pdir_fid, fid, filename, file_size, out_path, per, chunk),
            daemon=True,
        ).start()

    def _download_worker(self, accounts, pwd_id, passcode, pdir_fid, fid, filename, file_size, out_path, per, chunk):
        # 同一账号只保留一条线路（__uid 相同视为同一账号，保留 Cookie 更完整的那条）
        uniq = {}
        for a in accounts:
            key = cookie_uid(a.get("cookie", "")) or a.get("cookie", "")
            if key not in uniq or len(a.get("cookie", "")) > len(uniq[key].get("cookie", "")):
                uniq[key] = a
        accounts = list(uniq.values())
        self.log(f"参与下载的独立账号：{len(accounts)} 个")

        def one(acc):
            ck = api.refresh_session(acc["cookie"])
            stoken, ck = api.share_token(ck, pwd_id, passcode)
            files, ck = api.share_detail(ck, pwd_id, stoken, pdir_fid)
            t = next((x for x in files if x.get("fid") == fid), None)
            if not t:
                raise RuntimeError("分享列表里找不到该文件")
            tok = t.get("share_fid_token") or ""
            link, ck = api.share_download_link(ck, pwd_id, stoken, fid, tok)
            if file_size and link.get("size") and int(link["size"]) != file_size:
                raise RuntimeError(f"直链大小不一致：{link['size']} != {file_size}")
            return {
                "name": acc.get("nickname") or acc["id"][:6],
                "url": link["url"],
                "cookie": ck,
                "ua": api.CLIENT_UA,
                "referer": "https://pan.quark.cn/",
            }, acc, ck

        lanes = []
        try:
            with ThreadPoolExecutor(max_workers=min(6, max(1, len(accounts)))) as ex:
                futs = {ex.submit(one, a): a for a in accounts}
                for fut in as_completed(futs):
                    a = futs[fut]
                    try:
                        lane, acc, ck = fut.result()
                        lanes.append(lane)
                        with self.accounts_lock:
                            acc["cookie"] = ck
                            acc["status"] = "ok"
                            acc["last_check"] = int(time.time())
                        self.log(f"直链 OK：{lane['name']}")
                    except Exception as e:
                        self.log(f"直链失败：{a.get('nickname') or a['id']} — {e}")
            with self.accounts_lock:
                save_accounts(self.accounts)
            self.after(0, self._render_accounts)

            if not lanes:
                self.log("没有可用账号，下载未启动")
                self.after(0, lambda: self._finish(False))
                return

            # 测速并剔除被限得极慢的线路（同一个账号被风控时只有十几 KiB/s）
            if len(lanes) > 1:
                self.log("对线路做 1 MiB 测速…")

                def measure(lane):
                    t0 = time.time()
                    try:
                        r = subprocess.run(
                            ["curl.exe", "-sS", "-L", "-A", lane["ua"], "-e", lane["referer"],
                             "-H", "Accept: */*", "-b", lane["cookie"], "-r", "0-1048575",
                             "-o", os.devnull, "-w", "%{http_code} %{size_download}",
                             "--connect-timeout", "15", "--max-time", "12", lane["url"]],
                            capture_output=True, text=True, encoding="utf-8", errors="replace",
                            creationflags=CREATE_NO_WINDOW,
                        )
                        parts = (r.stdout or "").strip().split()
                        code = parts[0] if parts else "0"
                        size = int(parts[1]) if len(parts) > 1 and parts[1].isdigit() else 0
                        return lane, code, size, size / max(0.001, time.time() - t0)
                    except Exception:
                        return lane, "0", 0, 0.0

                scored = []
                with ThreadPoolExecutor(max_workers=min(6, len(lanes))) as ex:
                    for lane, code, size, spd in ex.map(measure, lanes):
                        scored.append((lane, code, size, spd))
                        self.log(f"线路测速：{lane['name']}  {spd / 1024:.0f} KiB/s  (HTTP {code})")
                good = [(lane, spd) for lane, code, size, spd in scored if code == "206" and size > 0]
                if good:
                    top = max(spd for _, spd in good)
                    threshold = 50 * 1024
                    kept = [lane for lane, spd in good if spd >= threshold]
                    if not kept:
                        kept = [lane for lane, spd in good if spd >= top * 0.5]
                    if not kept:
                        kept = [max(good, key=lambda x: x[1])[0]]
                    dropped = len(lanes) - len(kept)
                    if dropped > 0:
                        self.log(f"跳过 {dropped} 条慢线路（阈值 50 KiB/s，实测最快 {top / 1024:.0f} KiB/s）")
                    lanes = kept
                else:
                    self.log("测速没拿到有效数据，按原线路继续")

            os.makedirs(TASKS_DIR, exist_ok=True)
            lanes_path = os.path.join(TASKS_DIR, f"lanes_{int(time.time())}.json")
            with open(lanes_path, "w", encoding="utf-8") as fp:
                json.dump(lanes, fp, ensure_ascii=False, indent=1)

            total_conn = max(1, per * len(lanes))
            cmd = [
                sys.executable, "-u", DOWNLOADER, "--lanes", lanes_path,
                "--out", out_path, "--connections", str(total_conn), "--chunk-mb", str(chunk),
            ]
            self.log(f"启动下载：{len(lanes)} 个账号，共 {total_conn} 并发，{chunk:g} MiB/段 → {out_path}")
            self.set_status(f"下载中（{len(lanes)} 个账号）")
            proc = subprocess.Popen(
                cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                text=True, encoding="utf-8", errors="replace", bufsize=1,
                creationflags=CREATE_NO_WINDOW,
            )
            self.dl_proc = proc
            for line in proc.stdout:
                line = line.rstrip("\r\n")
                if not line:
                    continue
                self.log(line)
                m = re.search(r"(\d+(?:\.\d+)?)%", line)
                if m:
                    pct = float(m.group(1))
                    self.after(0, lambda v=pct: self.progress_var.set(v))
                m2 = re.search(r"均速\s+([0-9.]+\s*[KMGT]?i?B/s)", line)
                if m2:
                    self.set_status(f"下载中  {m2.group(1)}")
            code = proc.wait()
            self.dl_proc = None
            try:
                os.remove(lanes_path)
            except OSError:
                pass
            if code == 0:
                self.progress_var.set(100.0)
                self.log(f"下载完成：{out_path}")
            else:
                self.log(f"下载进程结束，退出码 {code}")
            self.after(0, lambda: self._finish(code == 0))
        except Exception as e:
            self.log(f"下载线程异常：{e}")
            self.dl_proc = None
            self.after(0, lambda: self._finish(False))

    def _finish(self, ok):
        self.start_btn.configure(state="normal")
        self.stop_btn.configure(state="disabled")
        self.set_status("完成" if ok else "已停止/失败")

    def stop_download(self):
        proc = self.dl_proc
        if proc is None or proc.poll() is not None:
            return
        self.log("正在停止下载（含 curl 子进程）…")
        try:
            subprocess.run(
                ["taskkill", "/F", "/T", "/PID", str(proc.pid)],
                capture_output=True, timeout=10, creationflags=CREATE_NO_WINDOW,
            )
        except Exception as e:
            self.log(f"停止失败：{e}")

    # ---------------- close ----------------
    def on_close(self):
        if self.dl_proc is not None and self.dl_proc.poll() is None:
            if not messagebox.askyesno("正在下载", "下载还没完成，确定退出？"):
                return
            try:
                subprocess.run(
                    ["taskkill", "/F", "/T", "/PID", str(self.dl_proc.pid)],
                    capture_output=True, timeout=10, creationflags=CREATE_NO_WINDOW,
                )
            except Exception:
                pass
        if self.login_proc is not None:
            self._close_login_browser()
        self.destroy()


if __name__ == "__main__":
    app = App()
    if "--selftest" in sys.argv:
        app.after(800, app.destroy)
    app.mainloop()
