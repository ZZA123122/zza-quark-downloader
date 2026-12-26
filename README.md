# zza夸克下载器 · 夸克多账号下载器

> Windows 桌面小工具：把你自己的多个夸克网盘账号放进账号池，解析同一个分享链接，为每个账号获取**带加速令牌**的独立直链，再按分片并发下载、断点续传并自动合并。适合用来把大文件下到本地。

[English summary](#english)

![Python](https://img.shields.io/badge/Python-3.10%2B-3776AB) ![Node](https://img.shields.io/badge/Node.js-22%2B-339933) ![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11-0078D4) ![License](https://img.shields.io/badge/License-MIT-green)

## ✨ 功能

- **账号池**：每个账号一个独立的 Edge 配置目录（`--user-data-dir` + 独立调试端口），你扫码/手机号登录后，通过 CDP 抓取完整 Cookie（含 HttpOnly），按 `__uid` 自动去重。
- **分享解析**：粘贴夸克分享链接（和提取码），像文件管理器一样进入目录、选文件。
- **加速令牌**：为每个账号向夸克申请 `acquire_dl_token`，在 `file/download` 请求体里带上 `token`，避免被分配到限速节点。
- **多账号并发**：每个账号生成**自己的**直链（链接与账号绑定，不能混用）；文件切成 8 MiB 分片，按账号轮询分配。
- **线路测速**：开始下载前每条线路测 1 MiB，太慢的自动跳过，避免一个被风控的号拖垮整个任务。
- **容错与续传**：单段失败会指数退避并切换账号线路；已完成的 `part` 文件会被复用；中断后重跑即可续传。
- **自动合并**：全部分片完成后按顺序拼接，校验总字节数，再改名为最终文件。
- **无黑窗**：所有 `curl.exe` 子进程使用 `CREATE_NO_WINDOW` 启动，不会满屏弹控制台。
- **本地优先**：Cookie、配置、日志都在本机；除夸克官方接口外不向任何服务器发送数据。

## 🚀 实测速度

同一台 Windows 11 电脑、同一个普通账号、同一个大文件，2026-12 实测（随网络、时段、账号状态变化）：

| 场景 | 速度 |
| --- | --- |
| 不带加速 token，单连接 | 100–200 KiB/s |
| 带加速 token，单连接 | **1.4–1.6 MiB/s** |
| 带 token，一个账号 4 连接 | **约 3.3 MiB/s** |
| 带 token，一个账号 16 连接 | 约 4.0 MiB/s |

> 速度是夸克服务端按账号/连接调度的结果，多账号理论上可以叠加，但会受宽带和同一 IP 的调度影响。所有数字仅供参考，不构成速度承诺。

## 🧠 工作原理

```mermaid
flowchart TD
    A[添加账号<br/>独立 Edge 配置目录] -->|CDP Storage.getCookies| B[(accounts.json<br/>本地 Cookie)]
    B --> C[解析分享<br/>sharepage/token + detail]
    C --> D[逐账号 acquire_dl_token]
    D --> E[逐账号 file/download<br/>返回各自直链]
    E --> F[线路 1 MiB 测速<br/>剔除慢线路]
    F --> G[quark_dl.py<br/>8 MiB Range 分片并发]
    G --> H[按序合并 + 校验总大小]
    H --> I[最终文件]
```

1. **账号接入**
   点“添加账号”会启动一个带独立配置目录的 Edge，登录完成后程序通过 `qk_cdp.mjs` 调用 CDP 的 `Storage.getCookies`，拿到该会话在 `.quark.cn` 下的完整 Cookie（包括 `document.cookie` 读不到的 HttpOnly 项），保存到本地 `accounts.json`。专用浏览器窗口随后自动关闭，但配置目录保留。
2. **解析分享**
   用任意可用账号调用夸克分享接口：`share/sharepage/token` 取 `stoken`，`share/sharepage/detail` 列出目录；文件浏览器支持进入子目录与返回上级。
3. **加速令牌（关键）**
   每个账号单独请求：

   ```
   POST https://drive-social-api.quark.cn/1/clouddrive/chat/conv/file/acquire_dl_token
       ?pr=ucpro&fr=pc&sys=win32&ve=6.9.7.761&fr=win&la=zh-CN&ch=pckk%40product_guanwan
   ```

   ```json
   {"conversation_id": "300000<秒级时间戳>", "conversation_type": 3, "msg_id": "<秒级时间戳>000"}
   ```

   使用桌面客户端 UA（`... QuarkPC/6.9.7.761 QuarkCloudDrivePC/6.9.7.761 quark-cloud-drive/2.5.40`）并带该账号 Cookie，取回 `data.token`。
4. **换取直链**
   调用 `POST https://drive-pc.quark.cn/1/clouddrive/file/download?pr=ucpro&fr=pc&sys=win32&ve=6.9.7.761`，请求体同时带分享凭证与加速令牌：

   ```json
   {
     "fids": ["<文件 fid>"], "fids_token": ["<分享 fid_token>"],
     "pwd_id": "<分享 ID>", "stoken": "<stoken>",
     "speedup_session": "", "token": "<加速 token>"
   }
   ```

   带 token 会返回高速节点（如 `dl-c-zb-u.drive.quark.cn`）；不带 token 会落到限速节点，速度通常只有 100–200 KiB/s。直链与生成它的账号 Cookie 绑定，所以每条线路都用自己账号的链接。
5. **分片下载**
   `quark_dl.py` 先对每条线路发 `Range: bytes=0-0` 探测并确认文件大小一致，再按 `每段 MiB`（默认 8）切分；第 i 段优先交给第 i % N 条线路，失败时换下一条线路重试并退避。每段校验 HTTP 206、字节数精确、非 HTML 错误页。
6. **自动合并**
   所有分片完成后按分片序号（`part00000`、`part00001`……）顺序写入 `<文件名>.merging`，校验总字节数后重命名为最终文件，并删除分片。

## 📥 安装

### 前置要求

- Windows 10 / 11
- Python 3.10+（含 Tkinter；python.org 安装包默认带）
- Node.js 22+（`qk_cdp.mjs` 使用内置 `WebSocket`）
- Microsoft Edge（安装在默认路径即可）
- `curl.exe`（Windows 10 1803+ 自带）

### 步骤

```powershell
git clone https://github.com/<your-name>/zza-quark-downloader.git
cd zza-quark-downloader
pip install -r requirements.txt
```

然后双击 `start.cmd`，或：

```powershell
python quark_pool_app.py
```

程序首次启动会在 `%LOCALAPPDATA%\QuarkPoolDownloader` 创建数据目录（账号、Edge 配置、临时任务文件）。

## 🎮 使用

### 1. 添加账号

1. 点 **添加账号（在 Edge 里登录）**。
2. 在自动弹出的 Edge 窗口里登录你的夸克账号（扫码或手机号）。
3. 等页面进入网盘主页后，回到小窗口点 **我已登录，抓取 Cookie**。
4. 看到“账号已添加”即可。重复添加同一个账号会自动更新，不会产生重复线路。

> 账号登录态只保存在本机 `accounts.json` 与专用 Edge 配置目录中；程序不保存密码。

### 2. 解析分享

1. 粘贴分享链接（支持 `https://pan.quark.cn/s/xxxx`，需要提取码时填在“提取码”框）。
2. 点 **解析分享**。
3. 在文件列表里双击文件夹进入（如 `Mac` 目录），用 **上一级** 返回。
4. 选中一个文件（不能是文件夹）。

### 3. 开始下载

- **保存到**：默认 `D:\夸克`（如果存在 D 盘）；没有 D 盘时为 `%USERPROFILE%\Downloads\夸克`。也可以点“选择”或用环境变量 `QUARK_OUT_DIR` 覆盖。
- **每账号连接数**：默认 4。建议 2–8；不要开太大，夸克对单账号连接数有软上限，过高反而会排队超时。
- **每段 MiB**：默认 8。断点续传依赖这个值，续传时保持 8。
- 点 **开始下载**。日志会依次显示：
  - 参与下载的独立账号数
  - 每条线路 1 MiB 测速结果（KiB/s）
  - 被跳过的慢线路
  - 分片完成进度与均速
- 下载过程中可点 **停止**；再次点开始会从已完成分片继续。

### 4. 分片与合并

下载目录里会出现：

```
DaVinci Resolve Studio 21.2.2 macOS.dmg.part00000
DaVinci Resolve Studio 21.2.2 macOS.dmg.part00001
...
DaVinci Resolve Studio 21.2.2 macOS.dmg.part00012.tmp
```

- `*.partNNNNN`（没有 `.tmp`）是**已完成**的 8 MiB 分片，请保留以供续传。
- `*.tmp` 是下到一半的分片；重试时会被覆盖，不用管。
- 全部完成后程序自动生成 `DaVinci Resolve Studio 21.2.2 macOS.dmg`，并删除分片。**不要手动合并未下完的分片**——缺片或乱序拼出来的是坏文件。

## 🖥️ 命令行用法

主程序是 GUI，但下载核心 `quark_dl.py` 可以单独使用。

### 多账号线路（推荐）

`lanes.json`：

```json
[
  {"name": "acc1", "url": "https://dl-c-zb-u.drive.quark.cn/...", "cookie": "__pus=...; __puus=...", "ua": "Mozilla/5.0 ... QuarkPC/6.9.7.761 ...", "referer": "https://pan.quark.cn/"},
  {"name": "acc2", "url": "https://...", "cookie": "__pus=...; __puus=...", "ua": "...", "referer": "https://pan.quark.cn/"}
]
```

```powershell
python quark_dl.py --lanes lanes.json --out "D:\夸克\file.dmg" --connections 8 --chunk-mb 8
```

注意：`url` 必须是用对应账号 Cookie + 加速 token 生成的直链，否则会走限速节点。

### 单账号

```powershell
python quark_dl.py --url "https://..." --cookie "__pus=...; __puus=..." --ua "..." --out "file.dmg" --connections 4 --chunk-mb 8
```

常用参数：`--probe-only` 只探测链接，`--retries` 单段重试次数，`--timeout` 单段超时，`--keep-parts` 完成后保留分片。

## 🗂️ 项目结构

```
zza-quark-downloader/
├─ quark_pool_app.py    # Tkinter GUI 主程序：账号池 / 分享解析 / 下载调度
├─ quark_api.py         # 夸克 API：分享 token、目录、加速令牌、file/download
├─ quark_dl.py          # 多线路 Range 下载器（探测、分片、重试、续传、合并）
├─ qk_cdp.mjs           # 通过 CDP 从独立 Edge 抓 Cookie / 关闭实例
├─ start.cmd            # Windows 启动脚本
├─ requirements.txt
├─ LICENSE
└─ .gitignore
```

## ⚙️ 配置

- `QUARK_OUT_DIR`：覆盖默认下载目录（例如 `set QUARK_OUT_DIR=E:\Downloads\quark`）。
- 账号与缓存目录固定在 `%LOCALAPPDATA%\QuarkPoolDownloader`：
  - `accounts.json`：账号昵称与完整 Cookie
  - `profiles\`：每个账号独立的 Edge 配置目录
  - `tasks\`：下载开始时的临时线路文件（含 Cookie，任务结束后自动删除）

## 🔒 隐私与安全

- 所有 Cookie 只保存在本机；程序不会把它们发送到夸克以外的服务。
- **不要**把 `accounts.json`、`lanes_*.json`、`profiles\` 或带 Cookie 的日志提交到 Git / 发给别人。
- 仅用于**你自己的账号**和你有权下载的文件。本项目与夸克官方无关；接口、令牌机制随时可能变化，失效时需要更新代码。
- 账号越多、并发越高，越容易触发风控。请从小规模开始测试。

## ❓ FAQ

**Q：直链返回 412？**
Cookie 缺失/过期、UA 或 Referer 不匹配，或出口 IP 被风控。重新添加账号拿新 Cookie / 新直链后再试。

**Q：为什么日志显示某个号只有几十 KiB/s？**
该号可能被夸克限速。程序会在下载前做 1 MiB 测速，低于阈值（50 KiB/s）的线路会被自动跳过；如果所有线路都慢，则会保留最快的。

**Q：为什么账号池里少了号？**
同一个夸克账号的 `__uid` 相同，程序只会保留一份（优先保留更完整的 Cookie），避免同一账号开多条线路互相竞争。

**Q：下载到一半停了，分片文件怎么办？**
保留它们，再次点“开始下载”，程序会跳过已完成分片接着下。`*.tmp` 会被重新下载。

**Q：怎么合并？**
不用手动合并。全部完成后自动合并并校验大小；也可以用命令行观察 `[done]` 日志确认。

**Q：提示找不到 Edge / Node.js？**
把 Edge 和 Node.js 安装到默认路径（`C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe`、`C:\Program Files\nodejs\node.exe`），并确保 `node` 在 PATH 中。

**Q：能不能突破会员限制/提高官方限速？**
不能保证。加速令牌的作用是让下载请求被分到更快的节点；实际速度仍受账号、网络和夸克策略限制。

## ⚠️ 已知限制

- 仅支持 Windows（依赖 Edge、`os.startfile`、`taskkill`、`CREATE_NO_WINDOW` 等 Windows 行为）。
- 不会在后台自动重新登录已过期账号；账号失效时需要重新“添加账号”。
- 下载中途若直链过期，不会自动重新取链；重新点开始会重新解析并生成新直链，已下分片可复用。
- 线路分配是轮询而非按实时速度动态加权；慢线路由测速阶段提前剔除。
- 夸克分享接口、加速令牌接口可能变更，属正常现象。

## 🤝 参与贡献

欢迎 Issue / PR：修复接口变动、动态调度、跨平台支持、更完善的测速与重试策略等。

## 📄 License

[MIT](LICENSE)

---

## English

**zza夸克下载器** (Quark Pool Downloader) is a Windows desktop utility (Tkinter + Python + Node.js + Edge) that pools multiple of your own Quark Cloud Drive accounts. For a Quark share link it resolves one direct download URL per account — including Quark's desktop-client acceleration token — then downloads the file with multi-connection HTTP Range requests, retries, resume, and automatic merging. Cookies are stored locally only. Windows 10/11, Python 3.10+, Node.js 22+, Edge and `curl.exe` are required.

> Unofficial project. Not affiliated with Quark. Use only with accounts and files you are authorized to access. APIs may change without notice.
