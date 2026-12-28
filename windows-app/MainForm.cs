using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QuarkPoolDownloader;

public class MainForm : Form
{
    private readonly string _appDir;
    private readonly string _accountsFile;
    private readonly string _profilesDir;
    private readonly string _defaultOut;
    private readonly string? _edgePath;

    private readonly object _accLock = new();
    private List<AccountRecord> _accounts = [];

    private string? _sharePwdId;
    private string _sharePasscode = "";
    private string? _shareStoken;
    private string _sharePdirFid = "0";
    private readonly List<(string fid, string name)> _dirStack = [];
    private List<ShareFileItem> _currentFiles = [];
    private readonly HashSet<string> _checkedFids = [];

    // 动态多任务并行队列
    private readonly object _queueLock = new();
    private readonly List<DownloadTaskItem> _queue = [];
    private readonly Dictionary<string, MaterialRowCard> _queueCardMap = [];
    private readonly SemaphoreSlim _queueSignal = new(0);
    private CancellationTokenSource? _queueCts;
    private bool _queueRunning = false;
    private long _windowBytes = 0;
    private double _globalSpeedBps = 0;
    private readonly System.Windows.Forms.Timer _speedTimer;

    private Process? _loginProc;
    private int? _loginPort;
    private Form? _loginDlg;

    // 左侧导航栏 + 4 页面
    private NavRailItem[] _navItems = [];
    private Panel[] _pages = [];
    private int _currentPage = 0;
    private PillButton _topSpeedPill = null!;

    // Page 0: 解析与文件浏览
    private TextBox _urlBox = null!;
    private TextBox _pwdBox = null!;
    private Label _dirTitleLabel = null!;
    private Label _dirCountLabel = null!;
    private Label _breadcrumbLabel = null!;
    private FlowLayoutPanel _fileCardsHost = null!;
    private Label _selSummaryLabel = null!;
    private PillButton _dlSelBtn = null!;
    private PillButton _dlAllBtn = null!;
    private PillButton _backDirBtn = null!;
    private bool _allCheckedToggle = false;

    // Page 1: 账号池
    private Label _accCountLabel = null!;
    private FlowLayoutPanel _accCardsHost = null!;

    // Page 2: 下载队列
    private Label _queueSubLabel = null!;
    private SoftProgressBar _totalProgress = null!;
    private Label _statusLabel = null!;
    private PillButton _startQueueBtn = null!;
    private PillButton _stopQueueBtn = null!;
    private FlowLayoutPanel _queueCardsHost = null!;

    // Page 3: 本地文件管理系统
    private string _localDir = "";
    private string _localCategory = "all"; // all / video / image / archive / doc
    private int _localSortMode = 0; // 0=时间↓ 1=大小↓ 2=名称↑
    private readonly HashSet<string> _localCheckedPaths = new(StringComparer.OrdinalIgnoreCase);
    private TextBox _localSearchBox = null!;
    private Label _localDirTitle = null!;
    private Label _localDirStats = null!;
    private Label _localBreadcrumb = null!;
    private FlowLayoutPanel _localCardsHost = null!;
    private Label _localSelSummary = null!;
    private PillButton _localSortBtn = null!;
    private readonly Dictionary<string, PillButton> _localFilterBtns = [];
    private bool _localAllChecked = false;

    // Page 4: 设置与日志
    private TextBox _outBox = null!;
    private NumericUpDown _parallelNum = null!;
    private NumericUpDown _connNum = null!;
    private NumericUpDown _chunkNum = null!;
    private TextBox _logBox = null!;

    // 浅色云母 / Material You 色板（与参考风格一致）
    private static readonly Color BgCanvas = Color.FromArgb(250, 251, 254);
    private static readonly Color BgRail = Color.FromArgb(248, 250, 253);
    private static readonly Color SurfaceSoft = Color.FromArgb(243, 245, 249);
    private static readonly Color TextPrimary = Color.FromArgb(17, 24, 39);
    private static readonly Color TextMuted = Color.FromArgb(100, 116, 139);
    private static readonly Color AccentBlue = Color.FromArgb(46, 90, 172);

    public MainForm()
    {
        _appDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "QuarkPoolDownloader");
        _accountsFile = Path.Combine(_appDir, "accounts.json");
        _profilesDir = Path.Combine(_appDir, "profiles");
        _defaultOut = Environment.GetEnvironmentVariable("QUARK_OUT_DIR")
                      ?? (Directory.Exists(@"D:\")
                          ? @"D:\夸克"
                          : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "夸克"));
        Directory.CreateDirectory(_appDir);
        Directory.CreateDirectory(_profilesDir);
        Directory.CreateDirectory(_defaultOut);

        _edgePath = FindEdge();
        _accounts = LoadAccounts();

        Text = "ZZA夸克下载器";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Size = new Size(1060, 740);
        MinimumSize = new Size(920, 640);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = BgCanvas;
        ForeColor = TextPrimary;
        DoubleBuffered = true;

        _localDir = _defaultOut;

        BuildUi();
        RenderAccounts();
        RenderFileCards();
        RenderQueueCards();
        RenderLocalFiles();
        SelectPage(0);

        HandleCreated += (_, _) => Win11Mica.ApplyLightMica(this);
        Shown += (_, _) =>
        {
            ResizeHostCards(_fileCardsHost);
            ResizeHostCards(_accCardsHost);
            ResizeHostCards(_queueCardsHost);
            ResizeHostCards(_localCardsHost);
        };

        _speedTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _speedTimer.Tick += (_, _) => UpdateGlobalDashboard();
        _speedTimer.Start();

        Log($"数据目录：{_appDir}");
        Log($"默认保存：{_defaultOut}");
        Log("ZZA夸克下载器就绪：支持多账号叠加 + 多任务并行 + 整文件夹递归下载");
        if (_edgePath == null)
            Log("提示：未找到 Microsoft Edge，可使用“粘贴 Cookie”添加账号");

        FormClosing += OnFormClosing;
    }

    private static void EnableDoubleBuffer(Control c)
    {
        try
        {
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic)
                ?.SetValue(c, true, null);
        }
        catch { }
    }

    private static string? FindEdge()
    {
        string[] paths =
        [
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
        ];
        return paths.FirstOrDefault(File.Exists);
    }

    private static int FreePort()
    {
        for (int i = 0; i < 60; i++)
        {
            int port = Random.Shared.Next(9410, 9550);
            try { var l = new TcpListener(IPAddress.Loopback, port); l.Start(); l.Stop(); return port; }
            catch { }
        }
        throw new Exception("找不到可用端口");
    }

    private List<AccountRecord> LoadAccounts()
    {
        try
        {
            if (!File.Exists(_accountsFile)) return [];
            var root = JsonNode.Parse(File.ReadAllText(_accountsFile));
            JsonArray? arr = root is JsonObject obj ? obj["accounts"]?.AsArray() : root?.AsArray();
            if (arr == null) return [];
            var list = new List<AccountRecord>();
            foreach (var item in arr)
            {
                if (item is not JsonObject o) continue;
                list.Add(new AccountRecord
                {
                    id = o["id"]?.ToString() ?? Guid.NewGuid().ToString("N")[..12],
                    nickname = o["nickname"]?.ToString() ?? "",
                    cookie = o["cookie"]?.ToString() ?? "",
                    status = o["status"]?.ToString() ?? "unknown",
                    created = long.TryParse(o["created"]?.ToString(), out var c) ? c : 0,
                    last_check = long.TryParse(o["last_check"]?.ToString(), out var lc) ? lc : 0
                });
            }
            return list;
        }
        catch { return []; }
    }

    private void SaveAccounts()
    {
        List<AccountRecord> snap;
        lock (_accLock) snap = _accounts.ToList();
        var arr = new JsonArray();
        foreach (var a in snap)
        {
            arr.Add(new JsonObject
            {
                ["id"] = a.id,
                ["nickname"] = a.nickname,
                ["cookie"] = a.cookie,
                ["status"] = a.status,
                ["created"] = a.created,
                ["last_check"] = a.last_check
            });
        }
        string tmp = _accountsFile + ".tmp";
        File.WriteAllText(tmp, arr.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _accountsFile, true);
    }

    private PillButton MakePill(string text, EventHandler onClick, string style = "tonal", int minWidth = 0, int height = 34)
    {
        var f = new Font("Microsoft YaHei UI", 9.0f, style is "primary" or "success" ? FontStyle.Bold : FontStyle.Regular);
        var measured = TextRenderer.MeasureText(text, f);
        var b = new PillButton(text, style)
        {
            Size = new Size(Math.Max(minWidth, measured.Width + 28), height),
            Margin = new Padding(0, 0, 8, 0)
        };
        b.Click += onClick;
        return b;
    }

    private PillButton MakeIconBtn(string iconName, EventHandler onClick, string tooltip = "")
    {
        var b = new PillButton("", "icon", iconName)
        {
            Size = new Size(36, 36),
            Margin = new Padding(4, 0, 0, 0)
        };
        b.Click += onClick;
        if (!string.IsNullOrEmpty(tooltip))
        {
            var tt = new ToolTip();
            tt.SetToolTip(b, tooltip);
        }
        return b;
    }

    private static FlowLayoutPanel MakeCardListHost()
    {
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = BgCanvas,
            Padding = new Padding(0, 4, 0, 12),
            Margin = Padding.Empty
        };
        EnableDoubleBuffer(flow);
        flow.SizeChanged += (_, _) => ResizeHostCards(flow);
        return flow;
    }

    private static void ResizeHostCards(FlowLayoutPanel host)
    {
        int w = Math.Max(260, host.ClientSize.Width - 2);
        host.SuspendLayout();
        foreach (Control c in host.Controls)
        {
            if (c.Width != w) c.Width = w;
        }
        host.ResumeLayout(true);
    }

    public void SelectPage(int index)
    {
        if (index < 0 || index >= _pages.Length) return;
        _currentPage = index;
        for (int i = 0; i < _pages.Length; i++)
        {
            _pages[i].Visible = i == index;
            _navItems[i].IsActive = i == index;
        }
        if (index == 0) ResizeHostCards(_fileCardsHost);
        else if (index == 1) ResizeHostCards(_accCardsHost);
        else if (index == 2) ResizeHostCards(_queueCardsHost);
        else if (index == 3) { RenderLocalFiles(); ResizeHostCards(_localCardsHost); }
    }

    private void BuildUi()
    {
        var shell = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = BgCanvas,
            Margin = Padding.Empty,
            Padding = Padding.Empty
        };
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
        shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // ==================== 左侧 Material You 极简导航栏 ====================
        var rail = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = BgRail,
            Padding = new Padding(6, 18, 6, 12),
            Margin = Padding.Empty
        };

        var navParse = new NavRailItem("link", "解析");
        var navAcc = new NavRailItem("cloud", "账号");
        var navQueue = new NavRailItem("download", "下载");
        var navFiles = new NavRailItem("folder", "文件");
        var navSet = new NavRailItem("settings", "设置");
        _navItems = [navParse, navAcc, navQueue, navFiles, navSet];
        for (int i = 0; i < _navItems.Length; i++)
        {
            int idx = i;
            _navItems[i].Margin = new Padding(0, 0, 0, 12);
            _navItems[i].Click += (_, _) => SelectPage(idx);
            rail.Controls.Add(_navItems[i]);
        }
        shell.Controls.Add(rail, 0, 0);

        // ==================== 右侧主内容区（顶部极简工具条 + 页面容器） ====================
        var mainCol = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = BgCanvas,
            Padding = new Padding(22, 10, 26, 16)
        };
        mainCol.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        mainCol.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        mainCol.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 右上角极简动作栏（仿截图右上角小图标）
        var topTools = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            BackColor = BgCanvas,
            Margin = Padding.Empty
        };
        topTools.Controls.Add(MakeIconBtn("refresh", async (_, _) =>
        {
            if (_currentPage == 1) await RefreshAccountsAsync();
            else if (_currentPage == 0 && _sharePwdId != null) await ParseShareAsync();
            else if (_currentPage == 3) RenderLocalFiles();
            else UpdateGlobalDashboard();
        }, "刷新"));
        topTools.Controls.Add(MakeIconBtn("folderOpen", (_, _) => OpenOutDir(), "打开下载目录"));

        _topSpeedPill = new PillButton("0 B/s", "tonal")
        {
            Size = new Size(88, 28),
            CornerRadius = 14,
            Margin = new Padding(0, 4, 8, 0)
        };
        _topSpeedPill.Click += (_, _) => SelectPage(2);
        topTools.Controls.Add(_topSpeedPill);
        mainCol.Controls.Add(topTools, 0, 0);

        var pageHost = new Panel { Dock = DockStyle.Fill, BackColor = BgCanvas };
        var pParse = BuildParsePage();
        var pAcc = BuildAccountsPage();
        var pQueue = BuildQueuePage();
        var pFiles = BuildFilesPage();
        var pSet = BuildSettingsPage();
        _pages = [pParse, pAcc, pQueue, pFiles, pSet];
        foreach (var p in _pages) { p.Dock = DockStyle.Fill; pageHost.Controls.Add(p); }
        mainCol.Controls.Add(pageHost, 0, 1);

        shell.Controls.Add(mainCol, 1, 0);
        Controls.Add(shell);
    }

    // ==================== Page 0: 解析 & 网盘浏览（最核心视图，复刻 YunX 风格） ====================
    private Panel BuildParsePage()
    {
        var page = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 6,
            BackColor = BgCanvas,
            Margin = Padding.Empty
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));  // 大标题
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 54));  // 链接输入条
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));  // ← 夸克网盘 / 共 N 项 + 按钮
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));  // 蓝色面包屑
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // 圆角文件卡片列表
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));  // 底部选中操作条

        var title = new Label
        {
            Text = "网盘解析",
            Font = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Margin = new Padding(0, 0, 0, 4)
        };
        page.Controls.Add(title, 0, 0);

        // 圆角柔和搜索/分享链接栏
        var searchCard = new SoftCard { Dock = DockStyle.Fill, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(14, 7, 10, 7), Margin = new Padding(0, 4, 0, 4) };
        var searchRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Color.Transparent };
        searchRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 12));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
        searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _urlBox = new TextBox
        {
            PlaceholderText = "粘贴夸克分享链接 https://pan.quark.cn/s/... 或整段分享口令",
            BorderStyle = BorderStyle.None,
            BackColor = SurfaceSoft,
            ForeColor = TextPrimary,
            Font = new Font("Microsoft YaHei UI", 10f),
            Anchor = AnchorStyles.Left | AnchorStyles.Right
        };
        _urlBox.KeyDown += async (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; await ParseShareAsync(); } };
        searchRow.Controls.Add(_urlBox, 0, 0);

        var sep = new Panel { Width = 1, Height = 20, BackColor = Color.FromArgb(215, 222, 234), Anchor = AnchorStyles.None };
        searchRow.Controls.Add(sep, 1, 0);

        _pwdBox = new TextBox
        {
            PlaceholderText = "提取码(可选)",
            BorderStyle = BorderStyle.None,
            BackColor = SurfaceSoft,
            ForeColor = TextPrimary,
            Font = new Font("Microsoft YaHei UI", 9.5f),
            Anchor = AnchorStyles.Left | AnchorStyles.Right
        };
        searchRow.Controls.Add(_pwdBox, 2, 0);

        var parseBtn = MakePill("解析分享", async (_, _) => await ParseShareAsync(), "primary", 92, 32);
        parseBtn.Anchor = AnchorStyles.Right;
        parseBtn.Margin = new Padding(8, 0, 0, 0);
        searchRow.Controls.Add(parseBtn, 3, 0);
        searchCard.Controls.Add(searchRow);
        page.Controls.Add(searchCard, 0, 1);

        // 目录标题条（复刻截图：← 夸克网盘 / 共 N 项 + 右侧图标）
        var dirHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = BgCanvas, Margin = new Padding(0, 4, 0, 0) };
        dirHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        dirHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
        dirHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dirHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _backDirBtn = MakeIconBtn("back", async (_, _) => await GoUpAsync(), "返回上一级");
        _backDirBtn.Margin = Padding.Empty;
        _backDirBtn.Anchor = AnchorStyles.Left;
        dirHeader.Controls.Add(_backDirBtn, 0, 0);

        var dirInfo = new Panel { Dock = DockStyle.Fill, BackColor = BgCanvas };
        _dirTitleLabel = new Label
        {
            Text = "夸克网盘",
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular),
            ForeColor = TextPrimary,
            Location = new Point(2, 2),
            AutoSize = true
        };
        _dirCountLabel = new Label
        {
            Text = "等待解析分享链接",
            Font = new Font("Microsoft YaHei UI", 8.5f),
            ForeColor = TextMuted,
            Location = new Point(2, 23),
            AutoSize = true
        };
        dirInfo.Controls.AddRange([_dirTitleLabel, _dirCountLabel]);
        dirHeader.Controls.Add(dirInfo, 1, 0);

        var dirRight = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = BgCanvas, Margin = Padding.Empty };
        var btnToggleAll = MakePill("全选", (_, _) =>
        {
            _allCheckedToggle = !_allCheckedToggle;
            SetAllChecks(_allCheckedToggle);
        }, "ghost", 64, 30);
        btnToggleAll.Margin = new Padding(0, 4, 6, 0);
        dirRight.Controls.Add(btnToggleAll);
        dirHeader.Controls.Add(dirRight, 2, 0);
        page.Controls.Add(dirHeader, 0, 2);

        // 蓝色路径面包屑（仿截图 🗀 夸克网盘）
        _breadcrumbLabel = new Label
        {
            Text = "📁 夸克网盘",
            Font = new Font("Microsoft YaHei UI", 9.0f),
            ForeColor = AccentBlue,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0),
            UseMnemonic = false
        };
        page.Controls.Add(_breadcrumbLabel, 0, 3);

        // 圆角文件行卡片列表
        _fileCardsHost = MakeCardListHost();
        page.Controls.Add(_fileCardsHost, 0, 4);

        // 底部轻盈操作栏
        var bottomBar = new SoftCard { Dock = DockStyle.Fill, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(14, 8, 12, 8), Margin = new Padding(0, 4, 0, 0) };
        var botRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.Transparent };
        botRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        botRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        botRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        botRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _selSummaryLabel = new Label
        {
            Text = "勾选文件或文件夹后即可多任务并行下载（点文件夹行可进入查看）",
            ForeColor = TextMuted,
            Font = new Font("Microsoft YaHei UI", 9.0f),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            UseMnemonic = false
        };
        botRow.Controls.Add(_selSummaryLabel, 0, 0);

        _dlSelBtn = MakePill("下载所选（含文件夹）", async (_, _) => await EnqueueSelectedAsync(false), "primary", 160, 34);
        _dlSelBtn.Margin = new Padding(8, 0, 8, 0);
        _dlSelBtn.Anchor = AnchorStyles.Right;
        botRow.Controls.Add(_dlSelBtn, 1, 0);

        _dlAllBtn = MakePill("下载全部", async (_, _) => await EnqueueSelectedAsync(true), "tonal", 92, 34);
        _dlAllBtn.Margin = Padding.Empty;
        _dlAllBtn.Anchor = AnchorStyles.Right;
        botRow.Controls.Add(_dlAllBtn, 2, 0);

        bottomBar.Controls.Add(botRow);
        page.Controls.Add(bottomBar, 0, 5);
        return page;
    }

    // ==================== Page 1: 账号池 ====================
    private Panel BuildAccountsPage()
    {
        var page = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, BackColor = BgCanvas };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        page.Controls.Add(new Label
        {
            Text = "账号池",
            Font = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft
        }, 0, 0);

        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = BgCanvas, Margin = new Padding(0, 6, 0, 6) };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _accCountLabel = new Label
        {
            Text = "多账号并发叠加，单文件实测 10+ MiB/s",
            ForeColor = TextMuted,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        bar.Controls.Add(_accCountLabel, 0, 0);

        var btns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = BgCanvas, Margin = Padding.Empty };
        btns.Controls.Add(MakePill("＋ 添加账号（Edge 登录）", (_, _) => AddLogin(), "primary", 174, 34));
        btns.Controls.Add(MakePill("粘贴 Cookie", (_, _) => AddManual(), "tonal", 104, 34));
        var btnRef = MakePill("刷新状态", async (_, _) => await RefreshAccountsAsync(), "ghost", 88, 34);
        btnRef.Margin = Padding.Empty;
        btns.Controls.Add(btnRef);
        bar.Controls.Add(btns, 1, 0);
        page.Controls.Add(bar, 0, 1);

        _accCardsHost = MakeCardListHost();
        page.Controls.Add(_accCardsHost, 0, 2);
        return page;
    }

    // ==================== Page 2: 多任务并行下载队列 ====================
    private Panel BuildQueuePage()
    {
        var page = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, BackColor = BgCanvas };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 114));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        page.Controls.Add(new Label
        {
            Text = "下载任务",
            Font = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft
        }, 0, 0);

        var summaryCard = new SoftCard { Dock = DockStyle.Fill, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(16, 12, 16, 12), Margin = new Padding(0, 6, 0, 10) };
        var sumLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Color.Transparent };
        sumLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sumLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        sumLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 14));
        sumLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var topRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent, Margin = Padding.Empty };
        topRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _queueSubLabel = new Label
        {
            Text = "实时总速度 0 B/s  ·  0 / 0 任务",
            Font = new Font("Microsoft YaHei UI", 10.2f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };
        topRow.Controls.Add(_queueSubLabel, 0, 0);

        var qBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = Color.Transparent, Margin = Padding.Empty };
        _startQueueBtn = MakePill("开始 / 继续", (_, _) => StartQueueIfNeeded(), "primary", 98, 32);
        _stopQueueBtn = MakePill("暂停全部", (_, _) => StopQueue(), "danger", 86, 32);
        _stopQueueBtn.Enabled = false;
        var btnRetry = MakePill("重试失败", (_, _) => RetryFailed(), "tonal", 84, 32);
        var btnClear = MakePill("清已完成", (_, _) => ClearQueue(true), "ghost", 84, 32);
        btnClear.Margin = Padding.Empty;
        qBtns.Controls.AddRange([_startQueueBtn, _stopQueueBtn, btnRetry, btnClear]);
        topRow.Controls.Add(qBtns, 1, 0);
        sumLayout.Controls.Add(topRow, 0, 0);

        _totalProgress = new SoftProgressBar { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 3) };
        sumLayout.Controls.Add(_totalProgress, 0, 1);

        _statusLabel = new Label
        {
            Text = "队列空闲 — 在“解析”页勾选文件或文件夹后即可一键加入并行队列（支持边下边加新链接）",
            ForeColor = TextMuted,
            Font = new Font("Microsoft YaHei UI", 8.8f),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false
        };
        sumLayout.Controls.Add(_statusLabel, 0, 2);

        summaryCard.Controls.Add(sumLayout);
        page.Controls.Add(summaryCard, 0, 1);

        _queueCardsHost = MakeCardListHost();
        page.Controls.Add(_queueCardsHost, 0, 2);
        return page;
    }

    // ==================== Page 3: 本地文件管理系统 ====================
    private Panel BuildFilesPage()
    {
        var page = new TableLayoutPanel
        {
            ColumnCount = 1,
            RowCount = 6,
            BackColor = BgCanvas,
            Margin = Padding.Empty
        };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));  // 大标题
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));  // 搜索 + 分类筛选 + 排序
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));  // ← 当前目录 / 共 N 项 + 按钮
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));  // 蓝色路径面包屑
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));  // 圆角文件卡片列表
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));  // 底部批量管理操作栏

        page.Controls.Add(new Label
        {
            Text = "本地文件",
            Font = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft,
            Margin = new Padding(0, 0, 0, 4)
        }, 0, 0);

        // 搜索 & 分类筛选 & 排序栏
        var filterCard = new SoftCard { Dock = DockStyle.Fill, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(14, 7, 10, 7), Margin = new Padding(0, 4, 0, 4) };
        var filterRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.Transparent };
        filterRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _localSearchBox = new TextBox
        {
            PlaceholderText = "搜索当前目录的已下载文件或文件夹…",
            BorderStyle = BorderStyle.None,
            BackColor = SurfaceSoft,
            ForeColor = TextPrimary,
            Font = new Font("Microsoft YaHei UI", 9.8f),
            Anchor = AnchorStyles.Left | AnchorStyles.Right
        };
        _localSearchBox.TextChanged += (_, _) => RenderLocalFiles();
        filterRow.Controls.Add(_localSearchBox, 0, 0);

        var catFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = Color.Transparent, Margin = new Padding(6, 1, 6, 0) };
        (string key, string label)[] cats = [("all", "全部"), ("video", "视频"), ("image", "图片"), ("archive", "压缩包"), ("doc", "文档")];
        foreach (var (key, label) in cats)
        {
            string k = key;
            var btn = MakePill(label, (_, _) => SetLocalCategory(k), k == "all" ? "primary" : "ghost", 54, 28);
            btn.Margin = new Padding(0, 0, 5, 0);
            _localFilterBtns[k] = btn;
            catFlow.Controls.Add(btn);
        }
        filterRow.Controls.Add(catFlow, 1, 0);

        _localSortBtn = MakePill("时间↓", (_, _) =>
        {
            _localSortMode = (_localSortMode + 1) % 3;
            _localSortBtn.Text = _localSortMode switch { 0 => "时间↓", 1 => "大小↓", _ => "名称↑" };
            _localSortBtn.Invalidate();
            RenderLocalFiles();
        }, "tonal", 66, 28);
        _localSortBtn.Margin = new Padding(0, 1, 0, 0);
        _localSortBtn.Anchor = AnchorStyles.Right;
        filterRow.Controls.Add(_localSortBtn, 2, 0);

        filterCard.Controls.Add(filterRow);
        page.Controls.Add(filterCard, 0, 1);

        // 目录标题条（← 目录名 / 共 N 项 · 大小 + 按钮）
        var dirHeader = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = BgCanvas, Margin = new Padding(0, 4, 0, 0) };
        dirHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        dirHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 40));
        dirHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dirHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var backBtn = MakeIconBtn("back", (_, _) => LocalGoUp(), "返回上一级目录");
        backBtn.Margin = Padding.Empty;
        backBtn.Anchor = AnchorStyles.Left;
        dirHeader.Controls.Add(backBtn, 0, 0);

        var dirInfo = new Panel { Dock = DockStyle.Fill, BackColor = BgCanvas };
        _localDirTitle = new Label
        {
            Text = "夸克下载目录",
            Font = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Regular),
            ForeColor = TextPrimary,
            Location = new Point(2, 2),
            AutoSize = true
        };
        _localDirStats = new Label
        {
            Text = "共 0 项",
            Font = new Font("Microsoft YaHei UI", 8.5f),
            ForeColor = TextMuted,
            Location = new Point(2, 23),
            AutoSize = true
        };
        dirInfo.Controls.AddRange([_localDirTitle, _localDirStats]);
        dirHeader.Controls.Add(dirInfo, 1, 0);

        var dirBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = BgCanvas, Margin = Padding.Empty };
        var bNewDir = MakePill("＋ 新建文件夹", (_, _) => CreateLocalFolder(), "tonal", 108, 30);
        bNewDir.Margin = new Padding(0, 4, 6, 0);
        var bAll = MakePill("全选", (_, _) =>
        {
            _localAllChecked = !_localAllChecked;
            SetLocalAllChecks(_localAllChecked);
        }, "ghost", 60, 30);
        bAll.Margin = new Padding(0, 4, 6, 0);
        var bOpenSys = MakePill("资源管理器", (_, _) => OpenLocalCurrentDir(), "ghost", 94, 30);
        bOpenSys.Margin = new Padding(0, 4, 0, 0);
        dirBtns.Controls.AddRange([bNewDir, bAll, bOpenSys]);
        dirHeader.Controls.Add(dirBtns, 2, 0);
        page.Controls.Add(dirHeader, 0, 2);

        _localBreadcrumb = new Label
        {
            Text = "📁 " + _defaultOut,
            Font = new Font("Microsoft YaHei UI", 9.0f),
            ForeColor = AccentBlue,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 0, 0, 0),
            UseMnemonic = false
        };
        page.Controls.Add(_localBreadcrumb, 0, 3);

        _localCardsHost = MakeCardListHost();
        page.Controls.Add(_localCardsHost, 0, 4);

        // 底部批量管理操作条
        var bottomBar = new SoftCard { Dock = DockStyle.Fill, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(14, 8, 12, 8), Margin = new Padding(0, 4, 0, 0) };
        var botRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Color.Transparent };
        botRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        botRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        botRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        botRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        botRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _localSelSummary = new Label
        {
            Text = "点击文件直接打开，点击文件夹进入，右键或勾选可重命名 / 移至回收站",
            ForeColor = TextMuted,
            Font = new Font("Microsoft YaHei UI", 8.8f),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            UseMnemonic = false
        };
        botRow.Controls.Add(_localSelSummary, 0, 0);

        var bRename = MakePill("重命名", (_, _) => RenameSelectedLocal(), "ghost", 76, 32);
        bRename.Margin = new Padding(6, 0, 6, 0);
        bRename.Anchor = AnchorStyles.Right;
        botRow.Controls.Add(bRename, 1, 0);

        var bReveal = MakePill("定位文件", (_, _) => RevealSelectedLocal(), "tonal", 86, 32);
        bReveal.Margin = new Padding(0, 0, 6, 0);
        bReveal.Anchor = AnchorStyles.Right;
        botRow.Controls.Add(bReveal, 2, 0);

        var bDel = MakePill("移至回收站", (_, _) => DeleteSelectedLocal(), "danger", 96, 32);
        bDel.Margin = Padding.Empty;
        bDel.Anchor = AnchorStyles.Right;
        botRow.Controls.Add(bDel, 3, 0);

        bottomBar.Controls.Add(botRow);
        page.Controls.Add(bottomBar, 0, 5);
        return page;
    }

    // ==================== Page 4: 设置 & 实时日志 ====================
    private Panel BuildSettingsPage()
    {
        var page = new TableLayoutPanel { ColumnCount = 1, RowCount = 4, BackColor = BgCanvas };
        page.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        page.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
        page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        page.Controls.Add(new Label
        {
            Text = "设置",
            Font = new Font("Microsoft YaHei UI", 20f, FontStyle.Bold),
            ForeColor = TextPrimary,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.BottomLeft
        }, 0, 0);

        // 下载目录卡片
        var dirCard = new SoftCard { Dock = DockStyle.Fill, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(16, 10, 14, 10), Margin = new Padding(0, 6, 0, 8) };
        var dirRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, BackColor = Color.Transparent };
        dirRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        dirRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        dirRow.Controls.Add(new Label { Text = "默认保存目录", Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold), ForeColor = TextPrimary, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        _outBox = new TextBox { Text = _defaultOut, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White, ForeColor = TextPrimary, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(6, 0, 10, 0) };
        dirRow.Controls.Add(_outBox, 1, 0);
        var bChoose = MakePill("选择目录", (_, _) => ChooseOut(), "tonal", 86, 32);
        bChoose.Anchor = AnchorStyles.Right;
        dirRow.Controls.Add(bChoose, 2, 0);
        var bOpen = MakePill("打开目录", (_, _) => OpenOutDir(), "ghost", 86, 32);
        bOpen.Anchor = AnchorStyles.Right;
        bOpen.Margin = Padding.Empty;
        dirRow.Controls.Add(bOpen, 3, 0);
        dirCard.Controls.Add(dirRow);
        page.Controls.Add(dirCard, 0, 1);

        // 并发参数卡片
        var engCard = new SoftCard { Dock = DockStyle.Fill, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(16, 10, 14, 10), Margin = new Padding(0, 0, 0, 10) };
        var engFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent, Padding = new Padding(0, 8, 0, 0) };
        engFlow.Controls.Add(new Label { Text = "多任务并发参数：", Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold), ForeColor = TextPrimary, AutoSize = true, Margin = new Padding(0, 4, 16, 0) });
        engFlow.Controls.Add(new Label { Text = "同时下载任务数", ForeColor = TextMuted, AutoSize = true, Margin = new Padding(0, 4, 6, 0) });
        _parallelNum = new NumericUpDown { Minimum = 1, Maximum = 8, Value = 3, Width = 58, BackColor = Color.White, Margin = new Padding(0, 1, 18, 0) };
        engFlow.Controls.Add(_parallelNum);
        engFlow.Controls.Add(new Label { Text = "每账号线程数", ForeColor = TextMuted, AutoSize = true, Margin = new Padding(0, 4, 6, 0) });
        _connNum = new NumericUpDown { Minimum = 1, Maximum = 16, Value = 4, Width = 58, BackColor = Color.White, Margin = new Padding(0, 1, 18, 0) };
        engFlow.Controls.Add(_connNum);
        engFlow.Controls.Add(new Label { Text = "每分片大小 (MiB)", ForeColor = TextMuted, AutoSize = true, Margin = new Padding(0, 4, 6, 0) });
        _chunkNum = new NumericUpDown { Minimum = 1, Maximum = 64, Value = 8, Width = 58, BackColor = Color.White, Margin = new Padding(0, 1, 0, 0) };
        engFlow.Controls.Add(_chunkNum);
        engCard.Controls.Add(engFlow);
        page.Controls.Add(engCard, 0, 2);

        // 实时运行日志卡片
        var logCard = new SoftCard { Dock = DockStyle.Fill, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(16, 12, 16, 14), Margin = Padding.Empty };
        var logLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Color.Transparent };
        logLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        logLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        logLayout.Controls.Add(new Label { Text = "实时运行日志", Font = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold), ForeColor = TextPrimary, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.None,
            Font = new Font("Consolas", 9.0f),
            BackColor = Color.White,
            ForeColor = Color.FromArgb(51, 65, 85),
            Margin = new Padding(0, 6, 0, 0)
        };
        logLayout.Controls.Add(_logBox, 0, 1);
        logCard.Controls.Add(logLayout);
        page.Controls.Add(logCard, 0, 3);
        return page;
    }

    private void Ui(Action action)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }

    private void Log(string msg) => Ui(() => _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}"));
    private void SetStatus(string text) => Ui(() => _statusLabel.Text = text);

    private void UpdateGlobalDashboard()
    {
        long delta = Interlocked.Exchange(ref _windowBytes, 0);
        double inst = delta / 0.5;
        _globalSpeedBps = _queueRunning ? (_globalSpeedBps * 0.45 + inst * 0.55) : 0;

        int totalCount, doneCount, runCount, pendingCount;
        long totalBytes = 0, doneBytes = 0;
        lock (_queueLock)
        {
            totalCount = _queue.Count;
            doneCount = _queue.Count(x => x.IsCompleted);
            runCount = _queue.Count(x => x.IsRunning);
            pendingCount = _queue.Count(x => !x.IsCompleted);
            foreach (var t in _queue)
            {
                totalBytes += t.TotalBytes;
                doneBytes += Math.Min(t.TotalBytes, t.DownloadedBytes);
            }
        }

        string spd = $"{DownloadEngine.HumanSize(_globalSpeedBps)}/s";
        if (_topSpeedPill.Text != spd)
        {
            _topSpeedPill.Text = spd;
            var ssz = TextRenderer.MeasureText(spd, _topSpeedPill.Font);
            _topSpeedPill.Width = Math.Max(78, ssz.Width + 24);
            _topSpeedPill.Invalidate();
        }
        _navItems[2].BadgeCount = pendingCount;
        _queueSubLabel.Text = $"实时总速度 {spd}  ·  已完成 {doneCount}/{totalCount}" + (runCount > 0 ? $"  ·  {runCount} 任务并行中" : "");

        if (totalBytes > 0)
        {
            double pct = Math.Clamp(doneBytes * 100.0 / totalBytes, 0, 100);
            _totalProgress.Progress = pct;
            if (_queueRunning)
                _statusLabel.Text = $"总进度 {pct:F1}%  ·  {DownloadEngine.HumanSize(doneBytes)} / {DownloadEngine.HumanSize(totalBytes)}  ·  {spd}";
        }
    }

    // ==================== 渲染账号卡片列表 ====================
    private void RenderAccounts()
    {
        Ui(() =>
        {
            List<AccountRecord> snap;
            lock (_accLock) snap = _accounts.ToList();
            int okCount = snap.Count(a => a.status == "ok");
            _navItems[1].BadgeCount = okCount;
            _accCountLabel.Text = $"共 {snap.Count} 个账号（{okCount} 个可用）· 多账号叠加 10+ MiB/s";

            _accCardsHost.SuspendLayout();
            _accCardsHost.Controls.Clear();
            if (snap.Count == 0)
            {
                var empty = new MaterialRowCard
                {
                    TitleText = "还没有添加夸克账号",
                    SubText = "点击上方“＋ 添加账号（Edge 登录）”或“粘贴 Cookie”添加账号（建议添加 2-3 个普通号）",
                    IconName = "user",
                    IconCircleBg = Color.FromArgb(220, 230, 250),
                    IconColor = AccentBlue,
                    ActionButtonText = "去登录"
                };
                empty.ActionClick += (_, _) => AddLogin();
                _accCardsHost.Controls.Add(empty);
            }
            else
            {
                foreach (var a in snap)
                {
                    var acc = a;
                    bool ok = acc.status == "ok";
                    long ts = acc.last_check > 0 ? acc.last_check : acc.created;
                    string tstr = ts > 0 ? DateTimeOffset.FromUnixTimeSeconds(ts).ToLocalTime().ToString("MM-dd HH:mm") : "刚刚";
                    var card = new MaterialRowCard
                    {
                        TitleText = string.IsNullOrEmpty(acc.nickname) ? "夸克账号" : acc.nickname,
                        SubText = $"更新于 {tstr}",
                        RightBadgeText = ok ? "● 可用" : "● 已失效",
                        RightBadgeColor = ok ? Color.FromArgb(22, 163, 74) : Color.FromArgb(220, 38, 38),
                        IconName = "user",
                        IconCircleBg = ok ? Color.FromArgb(220, 230, 250) : Color.FromArgb(254, 226, 226),
                        IconColor = ok ? AccentBlue : Color.FromArgb(185, 28, 28),
                        ActionButtonText = "移除"
                    };
                    card.ActionClick += (_, _) => DeleteAccount(acc);
                    _accCardsHost.Controls.Add(card);
                }
            }
            _accCardsHost.ResumeLayout(true);
            ResizeHostCards(_accCardsHost);
        });
    }

    // ==================== 渲染文件/文件夹卡片列表 ====================
    private void RenderFileCards()
    {
        Ui(() =>
        {
            _fileCardsHost.SuspendLayout();
            _fileCardsHost.Controls.Clear();

            if (_sharePwdId == null)
            {
                var welcome = new SoftCard { Height = 128, FillColor = SurfaceSoft, CornerRadius = 14, Padding = new Padding(20, 18, 20, 18), Margin = new Padding(0, 4, 0, 8) };
                var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.Transparent };
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 84));
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

                var pic = new PictureBox { Size = new Size(68, 68), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.Transparent, Anchor = AnchorStyles.Left };
                try { pic.Image = Icon?.ToBitmap(); } catch { }
                row.Controls.Add(pic, 0, 0);

                var info = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
                info.Controls.Add(new Label
                {
                    Text = "粘贴夸克分享链接，极速多任务并行下载",
                    Font = new Font("Microsoft YaHei UI", 12f, FontStyle.Bold),
                    ForeColor = TextPrimary,
                    Location = new Point(0, 10),
                    AutoSize = true
                });
                info.Controls.Add(new Label
                {
                    Text = "1. 先在左侧「账号」页添加 1~3 个夸克账号   2. 在上方粘贴分享链接点「解析分享」   3. 勾选文件或整个文件夹一键满速下载",
                    Font = new Font("Microsoft YaHei UI", 9.0f),
                    ForeColor = TextMuted,
                    Location = new Point(0, 42),
                    AutoSize = true
                });
                row.Controls.Add(info, 1, 0);
                welcome.Controls.Add(row);
                _fileCardsHost.Controls.Add(welcome);
            }
            else if (_currentFiles.Count == 0)
            {
                _fileCardsHost.Controls.Add(new MaterialRowCard
                {
                    TitleText = "当前目录为空",
                    SubText = "点击左上角返回箭头回到上一级目录",
                    IconName = "folder",
                    IconCircleBg = Color.FromArgb(220, 230, 250),
                    IconColor = AccentBlue
                });
            }
            else
            {
                foreach (var f in _currentFiles)
                {
                    var item = f;
                    var card = new MaterialRowCard
                    {
                        TitleText = item.FileName,
                        SubText = item.IsDir ? "文件夹" : DownloadEngine.HumanSize(item.Size),
                        IconName = item.IsDir ? "folder" : "file",
                        IconCircleBg = item.IsDir ? Color.FromArgb(220, 230, 250) : Color.FromArgb(230, 233, 240),
                        IconColor = item.IsDir ? Color.FromArgb(30, 41, 59) : Color.FromArgb(71, 85, 105),
                        ShowCheckBox = true,
                        IsChecked = _checkedFids.Contains(item.Fid),
                        ShowChevron = item.IsDir,
                        ActionButtonText = "下载",
                        Tag = item
                    };
                    card.CheckedChanged += (_, _) =>
                    {
                        if (card.IsChecked) _checkedFids.Add(item.Fid);
                        else _checkedFids.Remove(item.Fid);
                        UpdateSelectionSummary();
                    };
                    card.RowPrimaryClick += async (_, _) =>
                    {
                        if (item.IsDir) await EnterDirAsync(item);
                        else card.IsChecked = !card.IsChecked;
                    };
                    card.ActionClick += async (_, _) => await EnqueueItemsAsync([item]);
                    _fileCardsHost.Controls.Add(card);
                }
            }
            _fileCardsHost.ResumeLayout(true);
            ResizeHostCards(_fileCardsHost);
        });
    }

    // ==================== 渲染下载队列卡片列表 ====================
    private void RenderQueueCards()
    {
        Ui(() =>
        {
            List<DownloadTaskItem> snap;
            lock (_queueLock) snap = _queue.ToList();

            _queueCardsHost.SuspendLayout();
            _queueCardsHost.Controls.Clear();
            _queueCardMap.Clear();

            if (snap.Count == 0)
            {
                _queueCardsHost.Controls.Add(new MaterialRowCard
                {
                    TitleText = "暂无下载任务",
                    SubText = "前往左侧「解析」页粘贴夸克分享链接，勾选文件或文件夹即可一键并行下载",
                    IconName = "download",
                    IconCircleBg = Color.FromArgb(220, 230, 250),
                    IconColor = AccentBlue,
                    ActionButtonText = "去解析"
                });
                if (_queueCardsHost.Controls[0] is MaterialRowCard emptyCard)
                    emptyCard.ActionClick += (_, _) => SelectPage(0);
            }
            else
            {
                foreach (var t in snap)
                {
                    var card = BuildTaskCard(t);
                    _queueCardMap[t.Id] = card;
                    _queueCardsHost.Controls.Add(card);
                }
            }
            _queueCardsHost.ResumeLayout(true);
            ResizeHostCards(_queueCardsHost);
        });
    }

    private MaterialRowCard BuildTaskCard(DownloadTaskItem task)
    {
        var card = new MaterialRowCard
        {
            Height = 72,
            ShowProgress = true,
            IconName = "file",
            Tag = task.Id
        };
        ApplyTaskToCard(card, task);
        card.ActionClick += (_, _) =>
        {
            if (task.IsRunning)
            {
                try { task.TaskCts?.Cancel(); } catch { }
                Log($"[单任务停止] {task.RelativePath}");
            }
            else if (task.IsCompleted)
            {
                OpenTaskDir(task);
            }
            else
            {
                task.Status = "排队中";
                task.ErrorMsg = "";
                UpdateQueueRowUi(task);
                _queueSignal.Release();
                StartQueueIfNeeded();
            }
        };
        card.RowPrimaryClick += (_, _) => { if (task.IsCompleted) OpenTaskDir(task); };
        return card;
    }

    private static void ApplyTaskToCard(MaterialRowCard card, DownloadTaskItem task)
    {
        double pct = task.TotalBytes > 0 ? Math.Clamp(task.DownloadedBytes * 100.0 / task.TotalBytes, 0, 100) : (task.IsCompleted ? 100 : 0);
        string spd = task.SpeedBps > 100 ? $" · {DownloadEngine.HumanSize(task.SpeedBps)}/s" : "";
        card.TitleText = task.RelativePath;
        card.SubText = $"{DownloadEngine.HumanSize(task.TotalBytes)} · {pct:F1}%{spd}" + (string.IsNullOrEmpty(task.ErrorMsg) ? "" : $" · {task.ErrorMsg}");
        card.ProgressValue = pct;
        card.RightBadgeText = task.Status;

        if (task.IsCompleted)
        {
            card.IconCircleBg = Color.FromArgb(220, 252, 231);
            card.IconColor = Color.FromArgb(22, 163, 74);
            card.RightBadgeColor = Color.FromArgb(22, 163, 74);
            card.ActionButtonText = "打开目录";
        }
        else if (task.Status == "❌ 失败")
        {
            card.IconCircleBg = Color.FromArgb(254, 226, 226);
            card.IconColor = Color.FromArgb(220, 38, 38);
            card.RightBadgeColor = Color.FromArgb(220, 38, 38);
            card.ActionButtonText = "重试";
        }
        else if (task.IsRunning)
        {
            card.IconCircleBg = Color.FromArgb(220, 230, 250);
            card.IconColor = AccentBlue;
            card.RightBadgeColor = AccentBlue;
            card.ActionButtonText = "停止";
        }
        else
        {
            card.IconCircleBg = Color.FromArgb(230, 233, 240);
            card.IconColor = TextMuted;
            card.RightBadgeColor = TextMuted;
            card.ActionButtonText = task.Status == "⏸ 已停止" ? "继续" : "停止";
        }
        card.Invalidate();
    }

    private void UpdateQueueRowUi(DownloadTaskItem task)
    {
        Ui(() =>
        {
            if (_queueCardMap.TryGetValue(task.Id, out var card))
                ApplyTaskToCard(card, task);
        });
    }

    // ==================== 本地文件管理系统逻辑 ====================
    private static string SanitizeLocalName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name.Trim().TrimEnd('.');
    }

    private string GetDownloadRoot()
    {
        string r = string.IsNullOrWhiteSpace(_outBox?.Text) ? _defaultOut : _outBox.Text.Trim();
        try { Directory.CreateDirectory(r); } catch { }
        return r;
    }

    private static (string icon, Color circleBg, Color iconColor, string category) ClassifyLocalFile(string path, bool isDir)
    {
        if (isDir) return ("folder", Color.FromArgb(220, 230, 250), Color.FromArgb(30, 41, 59), "dir");
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".mp4" or ".mkv" or ".avi" or ".mov" or ".flv" or ".wmv" or ".webm" or ".m4v" or ".ts")
            return ("video", Color.FromArgb(252, 231, 243), Color.FromArgb(190, 24, 93), "video");
        if (ext is ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" or ".svg" or ".heic")
            return ("image", Color.FromArgb(220, 252, 231), Color.FromArgb(21, 128, 61), "image");
        if (ext is ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".bz2" or ".xz" or ".iso")
            return ("archive", Color.FromArgb(254, 243, 199), Color.FromArgb(180, 83, 9), "archive");
        if (ext is ".mp3" or ".flac" or ".wav" or ".m4a" or ".aac" or ".ogg" or ".opus")
            return ("audio", Color.FromArgb(237, 233, 254), Color.FromArgb(109, 40, 217), "audio");
        if (ext is ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" or ".md" or ".csv" or ".epub")
            return ("file", Color.FromArgb(224, 242, 254), Color.FromArgb(3, 105, 161), "doc");
        return ("file", Color.FromArgb(230, 233, 240), Color.FromArgb(71, 85, 105), "other");
    }

    private void SetLocalCategory(string cat)
    {
        _localCategory = cat;
        foreach (var kv in _localFilterBtns)
        {
            kv.Value.ButtonStyle = kv.Key == cat ? "primary" : "ghost";
            kv.Value.Invalidate();
        }
        RenderLocalFiles();
    }

    private void RenderLocalFiles()
    {
        Ui(() =>
        {
            string root = GetDownloadRoot();
            if (string.IsNullOrWhiteSpace(_localDir) || !Directory.Exists(_localDir))
                _localDir = root;

            _localCheckedPaths.Clear();
            _localAllChecked = false;

            string kw = (_localSearchBox?.Text ?? "").Trim();
            var di = new DirectoryInfo(_localDir);

            List<DirectoryInfo> dirs = [];
            List<FileInfo> files = [];
            try
            {
                foreach (var d in di.GetDirectories())
                {
                    if (d.Name.StartsWith(".")) continue;
                    if (!string.IsNullOrEmpty(kw) && !d.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;
                    if (_localCategory != "all") continue;
                    dirs.Add(d);
                }
                foreach (var f in di.GetFiles())
                {
                    if (f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || f.Name.Contains(".part", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrEmpty(kw) && !f.Name.Contains(kw, StringComparison.OrdinalIgnoreCase)) continue;
                    var (_, _, _, cat) = ClassifyLocalFile(f.FullName, false);
                    if (_localCategory != "all" && cat != _localCategory) continue;
                    files.Add(f);
                }
            }
            catch (Exception ex)
            {
                Log($"读取本地目录失败：{ex.Message}");
            }

            dirs = _localSortMode switch
            {
                0 => dirs.OrderByDescending(x => x.LastWriteTime).ToList(),
                _ => dirs.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList()
            };
            files = _localSortMode switch
            {
                0 => files.OrderByDescending(x => x.LastWriteTime).ToList(),
                1 => files.OrderByDescending(x => x.Length).ToList(),
                _ => files.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList()
            };

            long totalBytes = files.Sum(x => x.Length);
            int totalCount = dirs.Count + files.Count;
            _localDirTitle.Text = string.Equals(_localDir.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                ? "已下载文件"
                : di.Name;
            _localDirStats.Text = $"共 {totalCount} 项（{dirs.Count} 文件夹 · {files.Count} 文件 · 占用 {DownloadEngine.HumanSize(totalBytes)}）";
            _localBreadcrumb.Text = "📁 " + _localDir.Replace("\\", " / ");

            _localCardsHost.SuspendLayout();
            _localCardsHost.Controls.Clear();

            if (totalCount == 0)
            {
                var empty = new MaterialRowCard
                {
                    TitleText = string.IsNullOrEmpty(kw) && _localCategory == "all" ? "当前目录暂无已下载文件" : "没有找到匹配的文件",
                    SubText = string.IsNullOrEmpty(kw) && _localCategory == "all"
                        ? $"下载完成的文件会自动保存到 {_localDir}，并显示在这里方便打开、重命名和管理"
                        : "试试清空搜索关键词或切换左侧“全部”分类",
                    IconName = "folder",
                    IconCircleBg = Color.FromArgb(220, 230, 250),
                    IconColor = AccentBlue,
                    ActionButtonText = string.IsNullOrEmpty(kw) && _localCategory == "all" ? "去解析下载" : "重置筛选"
                };
                empty.ActionClick += (_, _) =>
                {
                    if (string.IsNullOrEmpty(kw) && _localCategory == "all") SelectPage(0);
                    else { if (_localSearchBox != null) _localSearchBox.Text = ""; SetLocalCategory("all"); }
                };
                _localCardsHost.Controls.Add(empty);
            }
            else
            {
                foreach (var d in dirs)
                {
                    var dirInfo = d;
                    int subCount = 0;
                    try { subCount = dirInfo.GetFileSystemInfos().Length; } catch { }
                    var card = new MaterialRowCard
                    {
                        TitleText = dirInfo.Name,
                        SubText = $"文件夹 · {subCount} 项 · {dirInfo.LastWriteTime:yyyy-MM-dd HH:mm}",
                        IconName = "folder",
                        IconCircleBg = Color.FromArgb(220, 230, 250),
                        IconColor = Color.FromArgb(30, 41, 59),
                        ShowCheckBox = true,
                        ShowChevron = true,
                        ActionButtonText = "打开",
                        Tag = dirInfo.FullName
                    };
                    AttachLocalCardEvents(card, dirInfo.FullName, true);
                    _localCardsHost.Controls.Add(card);
                }

                foreach (var f in files)
                {
                    var fi = f;
                    var (icon, cbg, ic, _) = ClassifyLocalFile(fi.FullName, false);
                    var card = new MaterialRowCard
                    {
                        TitleText = fi.Name,
                        SubText = $"{DownloadEngine.HumanSize(fi.Length)} · {fi.LastWriteTime:yyyy-MM-dd HH:mm}",
                        IconName = icon,
                        IconCircleBg = cbg,
                        IconColor = ic,
                        ShowCheckBox = true,
                        ShowChevron = false,
                        ActionButtonText = "打开",
                        Tag = fi.FullName
                    };
                    AttachLocalCardEvents(card, fi.FullName, false);
                    _localCardsHost.Controls.Add(card);
                }
            }

            _localCardsHost.ResumeLayout(true);
            ResizeHostCards(_localCardsHost);
            UpdateLocalSelSummary();
        });
    }

    private void AttachLocalCardEvents(MaterialRowCard card, string fullPath, bool isDir)
    {
        card.CheckedChanged += (_, _) =>
        {
            if (card.IsChecked) _localCheckedPaths.Add(fullPath);
            else _localCheckedPaths.Remove(fullPath);
            UpdateLocalSelSummary();
        };
        card.RowPrimaryClick += (_, _) =>
        {
            if (isDir) { _localDir = fullPath; RenderLocalFiles(); }
            else OpenLocalItem(fullPath);
        };
        card.ActionClick += (_, _) =>
        {
            if (isDir) { _localDir = fullPath; RenderLocalFiles(); }
            else OpenLocalItem(fullPath);
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add(isDir ? "进入文件夹" : "用默认程序打开", null, (_, _) =>
        {
            if (isDir) { _localDir = fullPath; RenderLocalFiles(); }
            else OpenLocalItem(fullPath);
        });
        menu.Items.Add("在资源管理器中定位", null, (_, _) => RevealInExplorer(fullPath));
        menu.Items.Add("重命名", null, (_, _) => RenameLocalItem(fullPath));
        menu.Items.Add("复制完整路径", null, (_, _) => { try { Clipboard.SetText(fullPath); Log($"已复制路径：{fullPath}"); } catch { } });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("移至回收站", null, (_, _) => DeleteLocalItems([fullPath]));
        card.ContextMenuStrip = menu;
    }

    private void OpenLocalItem(string fullPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"无法打开该文件：{ex.Message}", "打开失败");
        }
    }

    private static void RevealInExplorer(string fullPath)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
        }
        catch { }
    }

    private void LocalGoUp()
    {
        string root = GetDownloadRoot().TrimEnd('\\');
        string cur = _localDir.TrimEnd('\\');
        if (string.Equals(cur, root, StringComparison.OrdinalIgnoreCase)) return;
        var parent = Directory.GetParent(cur);
        if (parent != null && parent.Exists)
        {
            _localDir = parent.FullName;
            RenderLocalFiles();
        }
    }

    private void OpenLocalCurrentDir()
    {
        string dir = Directory.Exists(_localDir) ? _localDir : GetDownloadRoot();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private void SetLocalAllChecks(bool check)
    {
        _localCheckedPaths.Clear();
        foreach (Control c in _localCardsHost.Controls)
        {
            if (c is MaterialRowCard card && card.Tag is string path)
            {
                card.IsChecked = check;
                if (check) _localCheckedPaths.Add(path);
            }
        }
        UpdateLocalSelSummary();
    }

    private void UpdateLocalSelSummary()
    {
        if (_localCheckedPaths.Count == 0)
        {
            _localSelSummary.Text = "点击文件直接打开，点击文件夹进入，右键或勾选可重命名 / 移至回收站";
            return;
        }
        long bytes = 0;
        int dirs = 0, files = 0;
        foreach (var p in _localCheckedPaths)
        {
            if (Directory.Exists(p)) dirs++;
            else if (File.Exists(p)) { files++; try { bytes += new FileInfo(p).Length; } catch { } }
        }
        _localSelSummary.Text = dirs > 0
            ? $"已选 {dirs} 个文件夹 + {files} 个文件（共 {DownloadEngine.HumanSize(bytes)}）"
            : $"已选 {files} 个文件 · 共 {DownloadEngine.HumanSize(bytes)}";
    }

    private string? PromptTextDialog(string title, string label, string initialValue)
    {
        using var dlg = new Form
        {
            Text = title, Size = new Size(460, 175), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            Font = Font, BackColor = BgCanvas, ForeColor = TextPrimary, Padding = new Padding(16)
        };
        dlg.HandleCreated += (_, _) => Win11Mica.ApplyLightMica(dlg);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = BgCanvas };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        layout.Controls.Add(new Label { Text = label, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        var txt = new TextBox { Text = initialValue, Dock = DockStyle.Fill, BackColor = Color.White, Margin = new Padding(0, 4, 0, 4) };
        layout.Controls.Add(txt, 0, 1);

        string? result = null;
        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        var cancel = MakePill("取消", (_, _) => dlg.Close(), "ghost", 76, 32);
        cancel.Margin = Padding.Empty;
        var ok = MakePill("确定", (_, _) => { result = txt.Text.Trim(); dlg.DialogResult = DialogResult.OK; dlg.Close(); }, "primary", 76, 32);
        ok.Margin = new Padding(0, 0, 8, 0);
        btnRow.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(btnRow, 0, 2);

        dlg.Controls.Add(layout);
        txt.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { result = txt.Text.Trim(); dlg.DialogResult = DialogResult.OK; dlg.Close(); } };
        return dlg.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(result) ? result : null;
    }

    private void CreateLocalFolder()
    {
        string? name = PromptTextDialog("新建文件夹", "请输入新文件夹名称：", "新建文件夹");
        if (string.IsNullOrWhiteSpace(name)) return;
        string safe = SanitizeLocalName(name);
        if (string.IsNullOrWhiteSpace(safe)) return;
        string target = Path.Combine(_localDir, safe);
        try
        {
            Directory.CreateDirectory(target);
            Log($"已新建文件夹：{target}");
            RenderLocalFiles();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "新建失败"); }
    }

    private void RenameSelectedLocal()
    {
        if (_localCheckedPaths.Count != 1)
        {
            MessageBox.Show(this, "请勾选 1 个文件或文件夹后再点重命名（也可以直接右键单个项目重命名）", "提示");
            return;
        }
        RenameLocalItem(_localCheckedPaths.First());
    }

    private void RenameLocalItem(string fullPath)
    {
        bool isDir = Directory.Exists(fullPath);
        string oldName = Path.GetFileName(fullPath);
        string? newName = PromptTextDialog("重命名", $"输入新的{(isDir ? "文件夹" : "文件")}名称：", oldName);
        if (string.IsNullOrWhiteSpace(newName) || newName == oldName) return;
        string safe = SanitizeLocalName(newName);
        if (string.IsNullOrWhiteSpace(safe)) return;
        string parent = Path.GetDirectoryName(fullPath) ?? _localDir;
        string dst = Path.Combine(parent, safe);
        if (File.Exists(dst) || Directory.Exists(dst))
        {
            MessageBox.Show(this, "目标名称已存在，请换一个名字", "重命名失败");
            return;
        }
        try
        {
            if (isDir) Directory.Move(fullPath, dst);
            else File.Move(fullPath, dst);
            Log($"已重命名：{oldName} -> {safe}");
            RenderLocalFiles();
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "重命名失败"); }
    }

    private void RevealSelectedLocal()
    {
        if (_localCheckedPaths.Count == 0) { OpenLocalCurrentDir(); return; }
        RevealInExplorer(_localCheckedPaths.First());
    }

    private void DeleteSelectedLocal()
    {
        if (_localCheckedPaths.Count == 0)
        {
            MessageBox.Show(this, "请先勾选要删除的文件或文件夹", "提示");
            return;
        }
        DeleteLocalItems(_localCheckedPaths.ToList());
    }

    private void DeleteLocalItems(List<string> paths)
    {
        string msg = paths.Count == 1
            ? $"确定将“{Path.GetFileName(paths[0])}”移至系统回收站？（可在回收站恢复）"
            : $"确定将选中的 {paths.Count} 个项目移至系统回收站？（可在回收站恢复）";
        if (MessageBox.Show(this, msg, "确认删除", MessageBoxButtons.YesNo) != DialogResult.Yes) return;

        int ok = 0;
        foreach (var p in paths)
        {
            if (Win11Mica.MoveToRecycleBin(p)) ok++;
        }
        Log($"已将 {ok}/{paths.Count} 个项目移至回收站");
        RenderLocalFiles();
    }

    private void ChooseOut()
    {
        using var fbd = new FolderBrowserDialog { SelectedPath = _outBox.Text };
        if (fbd.ShowDialog(this) == DialogResult.OK)
        {
            _outBox.Text = fbd.SelectedPath;
            _localDir = fbd.SelectedPath;
            RenderLocalFiles();
        }
    }

    private void OpenOutDir()
    {
        string dir = string.IsNullOrWhiteSpace(_outBox.Text) ? _defaultOut : _outBox.Text.Trim();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    private void OpenTaskDir(DownloadTaskItem task)
    {
        string? dir = !string.IsNullOrEmpty(task.OutPath) ? Path.GetDirectoryName(task.OutPath) : null;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        else OpenOutDir();
    }

    // ==================== 账号池逻辑 ====================
    private void AddLogin()
    {
        if (_edgePath == null) { MessageBox.Show(this, "未找到 Microsoft Edge，请使用“粘贴 Cookie”。", "提示"); return; }
        if (_loginDlg != null && !_loginDlg.IsDisposed) { _loginDlg.Activate(); return; }

        int port = FreePort();
        string prof = Path.Combine(_profilesDir, Guid.NewGuid().ToString("N")[..10]);
        var psi = new ProcessStartInfo { FileName = _edgePath, UseShellExecute = false };
        psi.ArgumentList.Add($"--remote-debugging-port={port}");
        psi.ArgumentList.Add($"--user-data-dir={prof}");
        psi.ArgumentList.Add("--no-first-run");
        psi.ArgumentList.Add("--no-default-browser-check");
        psi.ArgumentList.Add("--new-window");
        psi.ArgumentList.Add("https://pan.quark.cn/?fr=pc&platform=pc");

        _loginProc = Process.Start(psi);
        _loginPort = port;

        var dlg = new Form
        {
            Text = "添加夸克账号", Size = new Size(520, 230), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            Font = Font, BackColor = BgCanvas, ForeColor = TextPrimary, Padding = new Padding(18)
        };
        dlg.HandleCreated += (_, _) => Win11Mica.ApplyLightMica(dlg);
        _loginDlg = dlg;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = BgCanvas };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

        layout.Controls.Add(new Label
        {
            Text = "1. 在弹出的 Edge 窗口里扫码或手机号登录夸克网盘\r\n2. 进入网盘主页后，点击下方“我已登录，抓取 Cookie”\r\n3. 抓取成功后会自动关闭该专用浏览器窗口",
            Dock = DockStyle.Fill, ForeColor = TextPrimary
        }, 0, 0);
        var st = new Label { Text = "等待登录…", ForeColor = AccentBlue, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        layout.Controls.Add(st, 0, 1);

        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
        var btnCancel = MakePill("取消", async (_, _) => { await CloseLoginBrowserAsync(); dlg.Close(); }, "ghost", 80, 34);
        btnCancel.Margin = Padding.Empty;

        PillButton btnCap = null!;
        btnCap = MakePill("我已登录，抓取 Cookie", async (_, _) =>
        {
            btnCap.Enabled = false;
            st.Text = "正在通过 CDP 抓取完整 Cookie…";
            try
            {
                string header = await CdpClient.GetQuarkCookieHeaderAsync(port);
                if (!header.Contains("__pus=") || !header.Contains("__puus="))
                {
                    st.Text = "还没检测到完整登录（缺 __pus/__puus），登录后再点一次";
                    btnCap.Enabled = true;
                    return;
                }
                var (nick, ck2) = await QuarkApi.AccountInfoAsync(header);
                UpsertAccount(nick, ck2);
                await CloseLoginBrowserAsync();
                dlg.Close();
            }
            catch (Exception ex) { st.Text = "抓取失败：" + ex.Message; btnCap.Enabled = true; }
        }, "primary", 180, 34);
        btnCap.Margin = new Padding(0, 0, 10, 0);

        btnRow.Controls.AddRange([btnCancel, btnCap]);
        layout.Controls.Add(btnRow, 0, 2);
        dlg.FormClosing += async (_, _) => await CloseLoginBrowserAsync();
        dlg.Controls.Add(layout);
        dlg.Show(this);
    }

    private async Task CloseLoginBrowserAsync()
    {
        int? port = _loginPort; Process? proc = _loginProc;
        _loginPort = null; _loginProc = null;
        if (port.HasValue) await CdpClient.CloseBrowserAsync(port.Value);
        if (proc != null) { try { if (!proc.HasExited) proc.Kill(true); } catch { } }
    }

    private void UpsertAccount(string nickname, string cookie, string tag = "")
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string uid = QuarkApi.CookieUid(cookie);
        string nick = string.IsNullOrEmpty(nickname) ? "未知账号" : nickname;
        string action;
        lock (_accLock)
        {
            var existing = !string.IsNullOrEmpty(uid) ? _accounts.FirstOrDefault(a => QuarkApi.CookieUid(a.cookie) == uid) : null;
            if (existing != null)
            {
                existing.nickname = nick; existing.cookie = cookie; existing.status = "ok"; existing.last_check = now;
                action = "已更新（自动去重）";
            }
            else
            {
                _accounts.Add(new AccountRecord { id = Guid.NewGuid().ToString("N")[..12], nickname = nick, cookie = cookie, status = "ok", created = now, last_check = now });
                action = "已添加";
            }
        }
        SaveAccounts(); RenderAccounts();
        Log($"账号{action}{tag}：{nick}");
    }

    private void AddManual()
    {
        using var dlg = new Form
        {
            Text = "粘贴 Cookie", Size = new Size(620, 280), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            Font = Font, BackColor = BgCanvas, ForeColor = TextPrimary, Padding = new Padding(16)
        };
        dlg.HandleCreated += (_, _) => Win11Mica.ApplyLightMica(dlg);
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = BgCanvas };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(new Label { Text = "粘贴完整 Cookie（必须包含 __pus、__puus）：", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        var txt = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 8), BackColor = Color.White };
        layout.Controls.Add(txt, 0, 1);

        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var cancel = MakePill("取消", (_, _) => dlg.Close(), "ghost", 80, 34);
        cancel.Margin = Padding.Empty;
        PillButton ok = null!;
        ok = MakePill("验证并添加", async (_, _) =>
        {
            string val = txt.Text.Trim();
            if (string.IsNullOrEmpty(val)) return;
            ok.Enabled = false;
            try { var (nick, ck2) = await QuarkApi.AccountInfoAsync(val); UpsertAccount(nick, ck2, "（手动）"); dlg.DialogResult = DialogResult.OK; dlg.Close(); }
            catch (Exception ex) { MessageBox.Show(dlg, ex.Message, "Cookie 无效"); ok.Enabled = true; }
        }, "primary", 112, 34);
        ok.Margin = new Padding(0, 0, 10, 0);
        btnRow.Controls.AddRange([cancel, ok]);
        layout.Controls.Add(btnRow, 0, 2);
        dlg.Controls.Add(layout);
        dlg.ShowDialog(this);
    }

    private async Task RefreshAccountsAsync()
    {
        List<AccountRecord> snap;
        lock (_accLock) snap = _accounts.ToList();
        if (snap.Count == 0) return;
        Log("正在检查所有账号登录状态…");
        await Task.WhenAll(snap.Select(async a =>
        {
            try
            {
                string ck = await QuarkApi.RefreshSessionAsync(a.cookie);
                var (nick, ck2) = await QuarkApi.AccountInfoAsync(ck);
                lock (_accLock) { a.cookie = ck2; a.nickname = string.IsNullOrEmpty(nick) ? a.nickname : nick; a.status = "ok"; a.last_check = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }
                Log($"账号可用：{a.nickname}");
            }
            catch (Exception ex)
            {
                lock (_accLock) { a.status = "expired"; a.last_check = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }
                Log($"账号失效：{a.nickname} — {ex.Message}");
            }
        }));
        SaveAccounts(); RenderAccounts();
    }

    private void DeleteAccount(AccountRecord acc)
    {
        if (MessageBox.Show(this, $"从账号池移除“{acc.nickname}”？", "确认移除", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        lock (_accLock) _accounts.RemoveAll(a => a.id == acc.id);
        SaveAccounts(); RenderAccounts();
        Log($"已移除账号：{acc.nickname}");
    }

    private AccountRecord? PickAccount()
    {
        lock (_accLock) return _accounts.FirstOrDefault(a => a.status == "ok") ?? _accounts.FirstOrDefault();
    }

    // ==================== 分享浏览逻辑 ====================
    private async Task ParseShareAsync()
    {
        string url = _urlBox.Text.Trim();
        if (string.IsNullOrEmpty(url)) { MessageBox.Show(this, "请先粘贴夸克分享链接"); return; }
        var acc = PickAccount();
        if (acc == null)
        {
            MessageBox.Show(this, "请先在左侧「账号」页添加一个夸克账号");
            SelectPage(1);
            return;
        }
        string pwdId, passcode;
        try { (pwdId, passcode) = QuarkApi.ParseShareUrl(url, _pwdBox.Text); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "链接无效"); return; }

        _dirCountLabel.Text = "正在解析分享…";
        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (stoken, ck2) = await QuarkApi.ShareTokenAsync(ck, pwdId, passcode);
            var (files, ck3) = await QuarkApi.ShareDetailAsync(ck2, pwdId, stoken, "0");
            lock (_accLock) { acc.cookie = ck3; acc.status = "ok"; }
            SaveAccounts();
            _sharePwdId = pwdId; _sharePasscode = passcode; _shareStoken = stoken; _sharePdirFid = "0";
            _dirStack.Clear(); _dirStack.Add(("0", "夸克网盘"));
            ShowFiles(files, "夸克网盘", "夸克网盘");
            Log($"分享解析成功，根目录共 {files.Count} 项（含 {files.Count(x => x.IsDir)} 个文件夹）");
        }
        catch (Exception ex) { Log($"分享解析失败：{ex.Message}"); MessageBox.Show(this, ex.Message, "解析失败"); _dirCountLabel.Text = "解析失败"; }
    }

    private void ShowFiles(List<ShareFileItem> files, string title, string breadcrumb)
    {
        Ui(() =>
        {
            _currentFiles = files;
            _checkedFids.Clear();
            _allCheckedToggle = false;
            _dirTitleLabel.Text = title;
            _dirCountLabel.Text = $"共 {files.Count} 项";
            _breadcrumbLabel.Text = "📁 " + breadcrumb;
            RenderFileCards();
            UpdateSelectionSummary();
        });
    }

    private void SetAllChecks(bool check)
    {
        _checkedFids.Clear();
        if (check) foreach (var f in _currentFiles) _checkedFids.Add(f.Fid);
        foreach (Control c in _fileCardsHost.Controls)
        {
            if (c is MaterialRowCard card && card.Tag is ShareFileItem)
                card.IsChecked = check;
        }
        UpdateSelectionSummary();
    }

    private void UpdateSelectionSummary()
    {
        var list = _currentFiles.Where(f => _checkedFids.Contains(f.Fid)).ToList();
        if (list.Count == 0)
        {
            _selSummaryLabel.Text = "勾选文件或文件夹后即可多任务并行下载（点文件夹行可进入查看）";
            return;
        }
        int dirs = list.Count(x => x.IsDir), files = list.Count - dirs;
        long bytes = list.Where(x => !x.IsDir).Sum(x => x.Size);
        _selSummaryLabel.Text = dirs > 0
            ? $"已选 {dirs} 个文件夹 + {files} 个文件（将自动递归展开所有子目录）"
            : $"已选 {files} 个文件 · 共 {DownloadEngine.HumanSize(bytes)}";
    }

    private async Task EnterDirAsync(ShareFileItem dir)
    {
        if (_sharePwdId == null || _shareStoken == null) return;
        var acc = PickAccount();
        if (acc == null) return;
        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (files, ck2) = await QuarkApi.ShareDetailAsync(ck, _sharePwdId, _shareStoken, dir.Fid);
            lock (_accLock) acc.cookie = ck2;
            SaveAccounts();
            _dirStack.Add((dir.Fid, dir.FileName));
            _sharePdirFid = dir.Fid;
            ShowFiles(files, dir.FileName, string.Join(" / ", _dirStack.Select(x => x.name)));
        }
        catch (Exception ex) { Log($"进入目录失败：{ex.Message}"); }
    }

    private async Task GoUpAsync()
    {
        if (_dirStack.Count <= 1 || _sharePwdId == null || _shareStoken == null) return;
        var acc = PickAccount();
        if (acc == null) return;
        _dirStack.RemoveAt(_dirStack.Count - 1);
        var top = _dirStack[^1];
        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (files, ck2) = await QuarkApi.ShareDetailAsync(ck, _sharePwdId, _shareStoken, top.fid);
            lock (_accLock) acc.cookie = ck2;
            SaveAccounts();
            _sharePdirFid = top.fid;
            ShowFiles(files, top.name, string.Join(" / ", _dirStack.Select(x => x.name)));
        }
        catch (Exception ex) { Log($"返回上级失败：{ex.Message}"); }
    }

    // ==================== 文件夹递归入队 & 动态多任务并行池 ====================
    private Task EnqueueSelectedAsync(bool allInDir)
    {
        var targets = allInDir ? _currentFiles.ToList() : _currentFiles.Where(f => _checkedFids.Contains(f.Fid)).ToList();
        return EnqueueItemsAsync(targets);
    }

    private async Task EnqueueItemsAsync(List<ShareFileItem> targets)
    {
        if (_sharePwdId == null || _shareStoken == null) { MessageBox.Show(this, "请先解析分享链接"); return; }
        if (targets.Count == 0) { MessageBox.Show(this, "请先勾选至少一个文件或文件夹"); return; }
        var acc = PickAccount();
        if (acc == null) { MessageBox.Show(this, "请先添加至少一个夸克账号"); SelectPage(1); return; }

        string outDir = string.IsNullOrWhiteSpace(_outBox.Text) ? _defaultOut : _outBox.Text.Trim();
        Directory.CreateDirectory(outDir);

        _dlSelBtn.Enabled = false; _dlAllBtn.Enabled = false;
        _selSummaryLabel.Text = "正在递归扫描文件夹结构…";

        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (items, ck2) = await DownloadEngine.ExpandSelectionAsync(
                ck, _sharePwdId, _sharePasscode, _shareStoken, _sharePdirFid, targets, outDir, Log, CancellationToken.None);
            lock (_accLock) acc.cookie = ck2;
            SaveAccounts();

            if (items.Count == 0) { MessageBox.Show(this, "所选文件夹下没有可下载的文件"); return; }

            int added = 0;
            lock (_queueLock)
            {
                foreach (var item in items)
                {
                    if (_queue.Any(q => q.Fid == item.Fid && q.OutPath == item.OutPath && !q.IsCompleted)) continue;
                    _queue.Add(item);
                    added++;
                }
            }
            Log($"已加入下载队列：{added} 个文件（共 {DownloadEngine.HumanSize(items.Sum(x => x.TotalBytes))}）");
            RenderQueueCards();
            if (added > 0) for (int i = 0; i < added; i++) _queueSignal.Release();
            SelectPage(2);
            StartQueueIfNeeded();
        }
        catch (Exception ex) { Log($"扫描入队失败：{ex.Message}"); MessageBox.Show(this, ex.Message, "扫描失败"); }
        finally { _dlSelBtn.Enabled = true; _dlAllBtn.Enabled = true; UpdateSelectionSummary(); }
    }

    private void StartQueueIfNeeded()
    {
        if (_queueRunning) return;
        List<AccountRecord> accounts;
        lock (_accLock) accounts = _accounts.Where(a => !string.IsNullOrEmpty(a.cookie)).ToList();
        if (accounts.Count == 0) { MessageBox.Show(this, "请先在「账号」页添加至少一个夸克账号"); SelectPage(1); return; }

        bool hasPending;
        lock (_queueLock) hasPending = _queue.Any(t => !t.IsCompleted);
        if (!hasPending) { SetStatus("队列中没有待下载的任务"); return; }

        _queueRunning = true;
        _queueCts = new CancellationTokenSource();
        var ct = _queueCts.Token;
        _startQueueBtn.Enabled = false;
        _stopQueueBtn.Enabled = true;

        int maxParallel = (int)_parallelNum.Value;
        int perAccConn = (int)_connNum.Value;
        double chunkMb = (double)_chunkNum.Value;

        _ = Task.Run(async () =>
        {
            try
            {
                var uniq = new Dictionary<string, AccountRecord>();
                foreach (var a in accounts)
                {
                    string key = QuarkApi.CookieUid(a.cookie);
                    if (string.IsNullOrEmpty(key)) key = a.cookie;
                    if (!uniq.TryGetValue(key, out var prev) || a.cookie.Length > prev.cookie.Length) uniq[key] = a;
                }
                var uniqueAccs = uniq.Values.ToList();
                Log($"启动动态多任务并发池：{uniqueAccs.Count} 个独立账号 · {maxParallel} 任务并行 · 每号 {perAccConn} 线程");

                var stokenCache = new ConcurrentDictionary<string, string>();
                var dirCache = new ConcurrentDictionary<string, Dictionary<string, string>>();
                var accCookieMap = new ConcurrentDictionary<string, string>();
                var accLocks = new ConcurrentDictionary<string, SemaphoreSlim>();
                foreach (var a in uniqueAccs) { accCookieMap[a.id] = a.cookie; accLocks[a.id] = new SemaphoreSlim(1, 1); }

                var badAccountIds = new ConcurrentDictionary<string, bool>();
                bool speedTested = false;
                var testLock = new SemaphoreSlim(1, 1);

                async Task<List<DownloadLane>> BuildLanesForTaskAsync(DownloadTaskItem task, CancellationToken tct)
                {
                    var lanes = new ConcurrentBag<DownloadLane>();
                    var activeAccs = uniqueAccs.Where(a => !badAccountIds.ContainsKey(a.id)).ToList();
                    if (activeAccs.Count == 0) activeAccs = uniqueAccs;

                    await Task.WhenAll(activeAccs.Select(async acc =>
                    {
                        var lck = accLocks[acc.id];
                        await lck.WaitAsync(tct);
                        try
                        {
                            string ck = accCookieMap[acc.id];
                            string stKey = $"{acc.id}:{task.PwdId}";
                            if (!stokenCache.TryGetValue(stKey, out var stoken))
                            {
                                ck = await QuarkApi.RefreshSessionAsync(ck, tct);
                                (stoken, ck) = await QuarkApi.ShareTokenAsync(ck, task.PwdId, task.Passcode, tct);
                                stokenCache[stKey] = stoken;
                            }
                            string dirKey = $"{acc.id}:{task.PwdId}:{task.PdirFid}";
                            if (!dirCache.TryGetValue(dirKey, out var fidMap))
                            {
                                var (files, ck2) = await QuarkApi.ShareDetailAsync(ck, task.PwdId, stoken, task.PdirFid, tct);
                                ck = ck2;
                                fidMap = files.ToDictionary(x => x.Fid, x => x.ShareFidToken);
                                dirCache[dirKey] = fidMap;
                            }
                            if (!fidMap.TryGetValue(task.Fid, out var fidToken)) throw new Exception("目录中未找到文件");
                            var (link, ck3) = await QuarkApi.ShareDownloadLinkAsync(ck, task.PwdId, stoken, task.Fid, fidToken, tct);
                            accCookieMap[acc.id] = ck3;
                            lock (_accLock) { acc.cookie = ck3; acc.status = "ok"; acc.last_check = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }
                            lanes.Add(new DownloadLane
                            {
                                Name = string.IsNullOrEmpty(acc.nickname) ? acc.id : acc.nickname,
                                Url = link.Url, Cookie = ck3, Ua = QuarkApi.ClientUa, Referer = "https://pan.quark.cn/"
                            });
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex) { Log($"[取链失败] {task.FileName} / {acc.nickname}: {ex.Message}"); }
                        finally { lck.Release(); }
                    }));

                    var list = lanes.ToList();
                    if (!speedTested && list.Count > 1 && task.TotalBytes >= 2 * 1024 * 1024)
                    {
                        await testLock.WaitAsync(tct);
                        try
                        {
                            if (!speedTested)
                            {
                                speedTested = true;
                                Log("对多账号线路执行 1 MiB 测速优选…");
                                var scored = await Task.WhenAll(list.Select(async l =>
                                {
                                    var (code, sz, spd) = await DownloadEngine.MeasureLaneAsync(l, tct);
                                    Log($"[测速] {l.Name}  {spd / 1024:F0} KiB/s (HTTP {code})");
                                    return (lane: l, code, sz, spd);
                                }));
                                var good = scored.Where(x => x.code == "206" && x.sz > 0).ToList();
                                if (good.Count > 0)
                                {
                                    var kept = good.Where(x => x.spd >= 50 * 1024).Select(x => x.lane).ToList();
                                    if (kept.Count > 0 && kept.Count < list.Count)
                                    {
                                        var keptNames = kept.Select(k => k.Name).ToHashSet();
                                        foreach (var a in uniqueAccs)
                                            if (!keptNames.Contains(a.nickname)) badAccountIds[a.id] = true;
                                        Log($"已自动剔除 {list.Count - kept.Count} 条慢线路，保留 {kept.Count} 条高速线路！");
                                        list = kept;
                                    }
                                }
                            }
                        }
                        finally { testLock.Release(); }
                    }
                    return list;
                }

                int activeWorkers = 0;
                var workers = Enumerable.Range(0, Math.Max(1, maxParallel)).Select(_ => Task.Run(async () =>
                {
                    while (!ct.IsCancellationRequested)
                    {
                        DownloadTaskItem? taskItem = null;
                        bool allIdleAndEmpty = false;
                        lock (_queueLock)
                        {
                            taskItem = _queue.FirstOrDefault(t => t.Status is "排队中" or "⏸ 已停止");
                            if (taskItem != null) { taskItem.Status = "取直链"; activeWorkers++; }
                            else if (activeWorkers == 0) allIdleAndEmpty = true;
                        }
                        if (allIdleAndEmpty) { _queueSignal.Release(); break; }
                        if (taskItem == null)
                        {
                            try { await _queueSignal.WaitAsync(TimeSpan.FromMilliseconds(400), ct); }
                            catch (OperationCanceledException) { break; }
                            continue;
                        }

                        UpdateQueueRowUi(taskItem);
                        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        taskItem.TaskCts = linkedCts;
                        try
                        {
                            var lanes = await BuildLanesForTaskAsync(taskItem, linkedCts.Token);
                            if (lanes.Count == 0) throw new Exception("没有可用账号直链");
                            int totalBudget = Math.Max(1, perAccConn * lanes.Count);
                            int perFileConn = Math.Max(2, totalBudget / Math.Min(maxParallel, 2));
                            await DownloadEngine.DownloadFileAsync(
                                taskItem, lanes, perFileConn, chunkMb, Log, UpdateQueueRowUi,
                                delta => Interlocked.Add(ref _windowBytes, delta), linkedCts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            taskItem.Status = "⏸ 已停止"; taskItem.SpeedBps = 0; UpdateQueueRowUi(taskItem);
                        }
                        catch (Exception ex)
                        {
                            taskItem.Status = "❌ 失败"; taskItem.ErrorMsg = ex.Message; taskItem.SpeedBps = 0; UpdateQueueRowUi(taskItem);
                            Log($"[失败] {taskItem.RelativePath} — {ex.Message}");
                        }
                        finally
                        {
                            taskItem.TaskCts = null;
                            lock (_queueLock) activeWorkers--;
                            _queueSignal.Release();
                        }
                    }
                }, ct)).ToList();

                await Task.WhenAll(workers);
                SaveAccounts(); RenderAccounts();
                Log("当前队列所有任务已处理完毕！");
            }
            catch (OperationCanceledException) { Log("已暂停全部任务（所有已完成分片已保留，可随时续传）"); }
            catch (Exception ex) { Log($"队列异常：{ex.Message}"); }
            finally
            {
                Ui(() =>
                {
                    _queueRunning = false; _queueCts?.Dispose(); _queueCts = null;
                    _startQueueBtn.Enabled = true; _stopQueueBtn.Enabled = false;
                    int done, fail, total;
                    lock (_queueLock) { total = _queue.Count; done = _queue.Count(x => x.IsCompleted); fail = _queue.Count(x => x.Status == "❌ 失败"); }
                    SetStatus(fail > 0 ? $"队列结束：完成 {done}/{total}，失败 {fail} 项（可点“重试失败”）" : $"全部完成：{done}/{total} 个文件已保存到 {_outBox.Text}");
                });
            }
        });
    }

    private void StopQueue() { if (!_queueRunning || _queueCts == null) return; Log("正在暂停全部下载任务…"); _queueCts.Cancel(); }

    private void RetryFailed()
    {
        int count = 0;
        lock (_queueLock)
        {
            foreach (var t in _queue.Where(x => x.Status is "❌ 失败" or "⏸ 已停止"))
            {
                t.Status = "排队中"; t.ErrorMsg = ""; UpdateQueueRowUi(t); count++;
            }
        }
        if (count > 0) { for (int i = 0; i < count; i++) _queueSignal.Release(); StartQueueIfNeeded(); }
    }

    private void ClearQueue(bool onlyCompleted)
    {
        if (!onlyCompleted && _queueRunning) { MessageBox.Show(this, "请先点“暂停全部”再清空整个队列"); return; }
        lock (_queueLock)
        {
            if (onlyCompleted) _queue.RemoveAll(x => x.IsCompleted);
            else _queue.Clear();
        }
        RenderQueueCards();
        UpdateGlobalDashboard();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_queueRunning)
        {
            if (MessageBox.Show(this, "队列还有正在下载的任务，确定退出？", "提示", MessageBoxButtons.YesNo) != DialogResult.Yes) { e.Cancel = true; return; }
            _queueCts?.Cancel();
        }
        _ = CloseLoginBrowserAsync();
    }
}
