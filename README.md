# zza夸克下载器 · 夸克多账号高速下载器（Windows EXE + Android APK + Python）

> 跨端夸克多账号并发下载工具：把你自己的多个夸克网盘账号放进账号池，解析同一个分享链接，为每个账号申请**桌面端加速令牌**并获取独立高速直链，经过 1 MiB 线路测速剔除慢线路后，按分片并发下载、断点续传并自动校验合并。

![Windows](https://img.shields.io/badge/Windows-Native%20EXE%20(.NET%2010)-0078D4) ![Android](https://img.shields.io/badge/Android-7.0%2B%20Native%20APK-3DDC84) ![Python](https://img.shields.io/badge/Python-3.10%2B%20(Zero%20Node.js)-3776AB) ![License](https://img.shields.io/badge/License-MIT-green)

## ✨ 三端特性一览

| 版本 | 形态 | 核心亮点 |
| --- | --- | --- |
| **Windows 原生版** (`windows-app/`) | 单文件 `.exe`（约 270 KB） | 原生 `.NET 10` WinForms，**免 Python / 免 Node.js**，内置 `ClientWebSocket` 直连 Edge CDP 抓 HttpOnly Cookie，高 DPI 适配，通过系统 `curl.exe` 走 Schannel 抗 TLS 风控，无黑窗 |
| **Android 手机版** (`android-app/`) | 原生 `.apk`（约 45 KB） | 零第三方依赖，支持 Android 7.0+；**内置 WebView 一键登录抓完整 Cookie**（每次自动清状态不串号），支持整段夸克分享口令粘贴、前台服务保活、合并后自动保存至 `Download/QuarkDownloader/` |
| **Python 桌面版** (根目录) | Tkinter GUI + CLI | 纯 Python CDP 客户端 (`qk_cdp.py`) 彻底移除 Node.js 依赖，支持直接双击 `start.cmd` 运行或命令行调用 `quark_dl.py` |

## 🧠 核心原理

```mermaid
flowchart TD
    A[添加账号<br/>Win: 独立 Edge CDP / Android: 内置 WebView] --> B[(accounts.json<br/>本地 Cookie 按 __uid 去重)]
    B --> C[解析分享<br/>sharepage/token + detail]
    C --> D[逐账号申请加速令牌<br/>acquire_dl_token]
    D --> E[逐账号免转存取直链<br/>file/download]
    E --> F[线路 1 MiB 测速<br/>剔除 < 50 KiB/s 慢线路]
    F --> G[多线程 Range 分片并发<br/>失败切线 + 指数退避 + 断点续传]
    G --> H[按序合并 + 字节校验]
    H --> I[最终文件]
```

## 🚀 快速构建

### 1. 构建 Windows 独立 `.exe`

需要安装 [.NET 10 SDK](https://dotnet.microsoft.com/)：

```powershell
.\scripts\build_windows.ps1
```

产物输出到 `release\windows\zza夸克下载器.exe`（与 Python 版共用 `%LOCALAPPDATA%\QuarkPoolDownloader\accounts.json`）。

### 2. 构建 Android 原生 `.apk`

需要安装 JDK 11+ 与 Android SDK（`build-tools` + `platforms`），无需 Gradle 联网下载依赖：

```powershell
.\scripts\build_android.ps1
```

产物输出到 `release\android\zza夸克下载器.apk`，可直接传到手机安装或 `adb install` 安装。

### 3. 运行 Python 版

```powershell
pip install -r requirements.txt
python quark_pool_app.py
```

（现已内置纯 Python `qk_cdp.py`，不再依赖 Node.js。）

## 🗂️ 项目结构

```text
zza-quark-downloader/
├─ windows-app/              # Windows 原生 .NET 10 WinForms 源码（单文件 EXE）
│  ├─ QuarkPoolDownloader.csproj
│  ├─ QuarkApi.cs            # 夸克 API + 加速令牌
│  ├─ CdpClient.cs           # 原生 ClientWebSocket CDP Cookie 抓取
│  ├─ DownloadEngine.cs      # 多账号测速 + curl.exe Range 分片并发与合并
│  ├─ MainForm.cs            # 高 DPI 原生桌面界面
│  └─ Program.cs
├─ android-app/              # Android 原生 Java/SDK 源码（零依赖 APK）
│  ├─ AndroidManifest.xml
│  ├─ res/mipmap-xxhdpi/ic_launcher.png
│  └─ src/com/zza/quarkdownloader/
│     ├─ MainActivity.java   # 卡片式主界面 + 多账号调度
│     ├─ LoginActivity.java  # 内置 WebView 登录并抓取 HttpOnly Cookie
│     ├─ QuarkApi.java       # 夸克 API + 加速令牌
│     ├─ DownloadEngine.java # 多账号测速 + Range 分片并发 + MediaStore 导出
│     └─ DownloadService.java# 前台服务通知栏进度 + WakeLock 保活
├─ scripts/
│  ├─ build_windows.ps1      # 一键编译 Windows EXE
│  └─ build_android.ps1      # 一键编译并签名 Android APK
├─ quark_pool_app.py         # Python Tkinter 桌面版主程序
├─ quark_api.py              # Python 夸克 API 模块
├─ quark_dl.py               # Python 多线路下载引擎（支持模块调用与 CLI）
├─ qk_cdp.py                 # 纯 Python 标准库 CDP 客户端（替代 Node.js）
├─ app.ico                   # 应用图标
├─ requirements.txt
└─ LICENSE
```

## 🔒 隐私与声明

- 所有 Cookie 与账号数据仅保存在用户本机，不向除夸克官方接口外的任何第三方发送数据。
- 仅限用于**你自己的账号**和你有权访问的文件。本项目与夸克官方无关，接口机制可能随时变更。

## 📄 License

[MIT](LICENSE)
