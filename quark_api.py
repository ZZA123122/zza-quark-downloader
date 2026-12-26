#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""quark_api.py — 夸克网盘网页 API（分享取 token / 文件列表 / 免转存取直链）"""
import random
import re
import time
from urllib.parse import parse_qs, urlsplit

import requests

BASE = "https://drive-pc.quark.cn"
API_UA = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
    "quark-cloud-drive/2.5.20 Chrome/100.0.4896.160 Electron/18.3.5.12-a038f7b798 "
    "Safari/537.36 Channel/pckk_other_ch"
)
WEB_UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36"
CLIENT_UA = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) "
    "Chrome/130.0.0.0 Safari/537.36 QuarkPC/6.9.7.761 QuarkCloudDrivePC/6.9.7.761 "
    "quark-cloud-drive/2.5.40"
)
ACCEL_URL = (
    "https://drive-social-api.quark.cn/1/clouddrive/chat/conv/file/acquire_dl_token"
    "?pr=ucpro&fr=pc&sys=win32&ve=6.9.7.761&fr=win&la=zh-CN&ch=pckk%40product_guanwan"
)


class QuarkError(Exception):
    def __init__(self, message, code=None, status=None):
        super().__init__(message)
        self.code = code
        self.status = status


def _now():
    ms = int(time.time() * 1000)
    return ms % 9900 + 100, ms


def parse_share_url(url, passcode=""):
    text = (url or "").strip()
    m_url = re.search(r"https?://[^\s<>\"'）】\]，。]+", text)
    target = m_url.group(0) if m_url else text
    u = urlsplit(target)
    m = re.search(r"/s/([A-Za-z0-9]+)", u.path or "")
    if not m:
        raise QuarkError("链接里找不到 /s/<分享ID>")
    pwd_id = m.group(1)
    q = parse_qs(u.query or "")
    pwd = (passcode or "").strip() or (q.get("pwd", [""])[0] or "")
    if not pwd:
        m_pwd = re.search(r"(?:提取码|密码|pwd)\s*[:：=]?\s*([A-Za-z0-9]{4,8})", text, re.IGNORECASE)
        if m_pwd:
            pwd = m_pwd.group(1)
    return pwd_id, pwd


def cookie_to_dict(cookie):
    d = {}
    for part in (cookie or "").split(";"):
        part = part.strip()
        if not part or "=" not in part:
            continue
        k, v = part.split("=", 1)
        d[k.strip()] = v.strip()
    return d


def cookie_header(d):
    return "; ".join(f"{k}={v}" for k, v in d.items())


def merge_response_cookies(d, resp):
    for c in getattr(resp, "cookies", []) or []:
        try:
            d[c.name] = c.value
        except Exception:
            pass


def _request(cookie_dict, method, url, *, json_body=None, params=None, ua=API_UA, timeout=30):
    headers = {
        "Cookie": cookie_header(cookie_dict),
        "User-Agent": ua,
        "Origin": "https://pan.quark.cn",
        "Referer": "https://pan.quark.cn/",
        "Accept": "application/json, text/plain, */*",
    }
    try:
        r = requests.request(method, url, params=params, json=json_body, headers=headers, timeout=timeout)
    except requests.RequestException as e:
        raise QuarkError(f"网络错误：{e}") from e
    merge_response_cookies(cookie_dict, r)
    text = r.text
    if r.status_code >= 400 and not text.lstrip().startswith("{"):
        raise QuarkError(f"HTTP {r.status_code}: {text[:160]}", status=r.status_code)
    try:
        j = r.json()
    except Exception:
        raise QuarkError(f"非 JSON 响应 HTTP {r.status_code}: {text[:160]}", status=r.status_code)
    return j, r.status_code


def refresh_session(cookie):
    """触发服务端下发新的 __puus 等 cookie；失败不抛异常。"""
    d = cookie_to_dict(cookie)
    try:
        _request(d, "GET", f"{BASE}/1/clouddrive/config", params={"pr": "ucpro", "fr": "pc"}, timeout=20)
    except Exception:
        pass
    return cookie_header(d)


def account_info(cookie):
    d = cookie_to_dict(cookie)
    j, _ = _request(d, "GET", "https://pan.quark.cn/account/info", params={"fr": "pc", "platform": "pc"}, ua=WEB_UA, timeout=20)
    if not j.get("success"):
        raise QuarkError(j.get("message") or "登录态无效")
    data = j.get("data") or {}
    return {"nickname": data.get("nickname") or ""}, cookie_header(d)


def _check(j, what):
    if j.get("code") not in (0, None) or (j.get("status") not in (200, 0, None) and j.get("code") != 0):
        code = j.get("code")
        msg = j.get("message") or j.get("msg") or f"{what}失败"
        raise QuarkError(f"{what}：{msg} (code={code})", code=code, status=j.get("status"))


def share_token(cookie, pwd_id, passcode=""):
    d = cookie_to_dict(cookie)
    dt, ms = _now()
    j, _ = _request(
        d, "POST", f"{BASE}/1/clouddrive/share/sharepage/token",
        params={"pr": "ucpro", "fr": "pc", "uc_param_str": "", "__dt": dt, "__t": ms},
        json_body={"pwd_id": pwd_id, "passcode": passcode},
    )
    _check(j, "获取分享令牌")
    data = j.get("data") or {}
    stoken = data.get("stoken")
    if not stoken:
        raise QuarkError("分享令牌为空（链接失效或需要提取码）", code=j.get("code"))
    return stoken, cookie_header(d)


def share_detail(cookie, pwd_id, stoken, pdir_fid="0"):
    d = cookie_to_dict(cookie)
    all_files = []
    page = 1
    total = None
    while True:
        dt, ms = _now()
        params = {
            "pr": "ucpro", "fr": "pc", "uc_param_str": "",
            "pwd_id": pwd_id, "stoken": stoken, "pdir_fid": pdir_fid,
            "force": "0", "_page": page, "_size": 50,
            "_fetch_banner": 0, "_fetch_share": 0, "_fetch_total": 1,
            "_sort": "file_type:asc,updated_at:desc", "ver": "2",
            "fetch_share_full_path": 0, "__dt": dt, "__t": ms,
        }
        j, _ = _request(d, "GET", f"{BASE}/1/clouddrive/share/sharepage/detail", params=params)
        _check(j, "获取分享列表")
        data = j.get("data") or {}
        lst = data.get("list") or []
        all_files.extend(lst)
        meta = j.get("metadata") or {}
        total = meta.get("_total", len(all_files))
        if not lst or len(all_files) >= int(total or 0):
            break
        page += 1
    return all_files, cookie_header(d)


def acquire_dl_token(cookie):
    """向夸克要一个下载加速令牌；没有它 file/download 会分到限速节点。"""
    d = cookie_to_dict(cookie)
    sec = int(time.time())
    j, _ = _request(
        d, "POST", ACCEL_URL,
        json_body={
            "conversation_id": "300000" + str(sec),
            "conversation_type": 3,
            "msg_id": str(sec) + "000",
        },
        ua=CLIENT_UA,
    )
    data = j.get("data") or {}
    tok = data.get("token") or ""
    if not tok:
        raise QuarkError(f"获取加速令牌失败：{j.get('message') or j}", code=j.get("code"))
    return tok, cookie_header(d)


def share_download_link(cookie, pwd_id, stoken, fid, fid_token, accel_token=None):
    """免转存取直链：把分享凭证 + 加速令牌交给 file/download。"""
    if accel_token is None:
        try:
            accel_token, cookie = acquire_dl_token(cookie)
        except Exception:
            accel_token = ""
    d = cookie_to_dict(cookie)
    j, _ = _request(
        d, "POST", f"{BASE}/1/clouddrive/file/download",
        params={"pr": "ucpro", "fr": "pc", "sys": "win32", "ve": "6.9.7.761"},
        json_body={
            "fids": [fid], "fids_token": [fid_token],
            "pwd_id": pwd_id, "stoken": stoken,
            "speedup_session": "", "token": accel_token,
        },
        ua=CLIENT_UA,
    )
    code = j.get("code")
    if (j.get("status") not in (200, 0, None)) and code != 0:
        raise QuarkError(f"获取直链：{j.get('message')} (code={code})", code=code, status=j.get("status"))
    data = j.get("data") or []
    if not data:
        raise QuarkError(f"未返回直链：{j.get('message') or j}", code=code)
    item = data[0]
    url = item.get("download_url")
    if not url:
        raise QuarkError("download_url 为空", code=code)
    return {
        "url": url,
        "fid": item.get("fid") or fid,
        "name": item.get("file_name") or item.get("filename") or "",
        "size": int(item.get("size") or 0),
    }, cookie_header(d)
