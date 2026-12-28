using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;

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

    // 多任务队列状态
    private readonly object _queueLock = new();
    private readonly List<DownloadTaskItem> _queue = [];
    private readonly Dictionary<string, ListViewItem> _queueRowMap = [];
    private readonly SemaphoreSlim _queueSignal = new(0);
    private CancellationTokenSource? _queueCts;
    private bool _queueRunning = false;
    private long _windowBytes = 0;
    private double _globalSpeedBps = 0;
    private readonly System.Windows.Forms.Timer _speedTimer;

    private Process? _loginProc;
    private int? _loginPort;
    private Form? _loginDlg;

    // 顶部徽章
    private Label _badgeAcc = null!;
    private Label _badgeSpeed = null!;
    private Label _badgeQueue = null!;

    // Tab 控件
    private TabControl _tabs = null!;
    private TabPage _tabBrowse = null!;
    private TabPage _tabQueue = null!;

    // Tab 1: 账号池 & 分享浏览
    private ListView _accList = null!;
    private TextBox _urlBox = null!;
    private TextBox _pwdBox = null!;
    private Label _pathLabel = null!;
    private ListView _fileList = null!;
    private TextBox _outBox = null!;
    private Label _selCountLabel = null!;
    private Button _dlSelBtn = null!;
    private Button _dlAllBtn = null!;

    // Tab 2: 多任务队列
    private NumericUpDown _parallelNum = null!;
    private NumericUpDown _connNum = null!;
    private NumericUpDown _chunkNum = null!;
    private Button _startQueueBtn = null!;
    private Button _stopQueueBtn = null!;
    private ListView _queueList = null!;
    private ProgressBar _totalProgress = null!;
    private Label _statusLabel = null!;
    private TextBox _logBox = null!;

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

        Text = "ZZA夸克下载器 · 多任务并行 + 文件夹递归高速下载";
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Size = new Size(1120, 860);
        MinimumSize = new Size(980, 760);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = Color.FromArgb(241, 245, 249);
        ForeColor = Color.FromArgb(15, 23, 42);

        BuildUi();
        RenderAccounts();

        _speedTimer = new System.Windows.Forms.Timer { Interval = 500 };
        _speedTimer.Tick += (_, _) => UpdateGlobalDashboard();
        _speedTimer.Start();

        Log($"数据目录：{_appDir}");
        Log($"默认保存：{_defaultOut}");
        Log("ZZA夸克下载器就绪：支持边下边加新分享链接、多任务多账号并行 + 整文件夹递归下载！");
        if (_edgePath == null)
            Log("提示：未找到 Microsoft Edge，可使用“手动粘贴 Cookie”添加账号");

        FormClosing += OnFormClosing;
    }

    public void SelectQueueTab() => _tabs.SelectedTab = _tabQueue;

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
            try
            {
                var l = new TcpListener(IPAddress.Loopback, port);
                l.Start();
                l.Stop();
                return port;
            }
            catch { }
        }
        throw new Exception("找不到可用端口");
    }

    private List<AccountRecord> LoadAccounts()
    {
        try
        {
            if (!File.Exists(_accountsFile)) return [];
            string json = File.ReadAllText(_accountsFile);
            if (json.TrimStart().StartsWith("{"))
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("accounts", out var arr))
                    return JsonSerializer.Deserialize<List<AccountRecord>>(arr.GetRawText()) ?? [];
            }
            return JsonSerializer.Deserialize<List<AccountRecord>>(json) ?? [];
        }
        catch { return []; }
    }

    private void SaveAccounts()
    {
        List<AccountRecord> snap;
        lock (_accLock) snap = _accounts.ToList();
        string tmp = _accountsFile + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, _accountsFile, true);
    }

    private Button MakeBtn(string text, EventHandler onClick, string style = "default", int minWidth = 0, int height = 32)
    {
        var measured = TextRenderer.MeasureText(text, Font);
        int width = Math.Max(minWidth, measured.Width + 24);
        var b = new Button
        {
            Text = text,
            AutoSize = false,
            Size = new Size(width, height),
            FlatStyle = FlatStyle.Flat,
            Padding = Padding.Empty,
            Margin = new Padding(0, 0, 8, 0),
            TextAlign = ContentAlignment.MiddleCenter,
            UseCompatibleTextRendering = false,
            Cursor = Cursors.Hand
        };
        if (style == "primary")
        {
            b.BackColor = Color.FromArgb(37, 99, 235);
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderColor = Color.FromArgb(29, 78, 216);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 78, 216);
        }
        else if (style == "success")
        {
            b.BackColor = Color.FromArgb(22, 163, 74);
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderColor = Color.FromArgb(21, 128, 61);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(21, 128, 61);
        }
        else if (style == "danger")
        {
            b.BackColor = Color.FromArgb(254, 242, 242);
            b.ForeColor = Color.FromArgb(185, 28, 28);
            b.FlatAppearance.BorderColor = Color.FromArgb(252, 165, 165);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(254, 226, 226);
        }
        else
        {
            b.BackColor = Color.White;
            b.ForeColor = Color.FromArgb(30, 41, 59);
            b.FlatAppearance.BorderColor = Color.FromArgb(203, 213, 225);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(241, 245, 249);
        }
        b.Click += onClick;
        return b;
    }

    private static GroupBox MakeCard(string title) => new()
    {
        Text = title,
        Dock = DockStyle.Fill,
        BackColor = Color.White,
        ForeColor = Color.FromArgb(15, 23, 42),
        Padding = new Padding(12, 8, 12, 10),
        Margin = new Padding(0, 0, 0, 8)
    };

    private static Label MakeBadge(string text, Color bg) => new()
    {
        Text = text,
        Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
        ForeColor = Color.White,
        BackColor = bg,
        AutoSize = true,
        Padding = new Padding(10, 5, 10, 5),
        Margin = new Padding(8, 5, 0, 0)
    };

    private void BuildUi()
    {
        // ==================== 顶部品牌仪表盘 ====================
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 58,
            BackColor = Color.FromArgb(23, 37, 84),
            Padding = new Padding(16, 8, 16, 8),
            ColumnCount = 2,
            RowCount = 1
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var titleStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty
        };
        titleStack.Controls.Add(new Label
        {
            Text = "ZZA夸克下载器",
            Font = new Font("Microsoft YaHei UI", 13.5f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Margin = new Padding(0, 5, 14, 0)
        });
        titleStack.Controls.Add(new Label
        {
            Text = "多任务并行队列 · 多账号多线程分片 · 文件夹递归下载",
            Font = new Font("Microsoft YaHei UI", 9f),
            ForeColor = Color.FromArgb(191, 219, 254),
            AutoSize = true,
            Margin = new Padding(0, 11, 0, 0)
        });
        header.Controls.Add(titleStack, 0, 0);

        var badges = new FlowLayoutPanel
        {
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Anchor = AnchorStyles.Right
        };
        _badgeSpeed = MakeBadge("总速度：0.0 B/s", Color.FromArgb(22, 163, 74));
        _badgeQueue = MakeBadge("队列：0/0", Color.FromArgb(217, 119, 6));
        _badgeAcc = MakeBadge("账号：0/0 可用", Color.FromArgb(37, 99, 235));
        badges.Controls.AddRange([_badgeSpeed, _badgeQueue, _badgeAcc]);
        header.Controls.Add(badges, 1, 0);

        // ==================== 主 TabControl ====================
        _tabs = new TabControl
        {
            Dock = DockStyle.Fill,
            Padding = new Point(14, 6),
            Font = new Font("Microsoft YaHei UI", 9.5f)
        };
        _tabBrowse = new TabPage("📁 账号池 & 分享浏览") { BackColor = Color.FromArgb(241, 245, 249), Padding = new Padding(10) };
        _tabQueue = new TabPage("⚡ 下载任务队列 (0)") { BackColor = Color.FromArgb(241, 245, 249), Padding = new Padding(10) };
        _tabs.TabPages.Add(_tabBrowse);
        _tabs.TabPages.Add(_tabQueue);

        BuildBrowseTab();
        BuildQueueTab();

        Controls.Add(_tabs);
        Controls.Add(header);

        Shown += (_, _) =>
        {
            FitListViewColumns(_accList, [150, 190]);
            FitListViewColumns(_fileList, [130, 100]);
            FitListViewColumns(_queueList, [110, 95, 115, 110]);
        };
    }

    private void BuildBrowseTab()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 200));   // 账号池
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));    // 分享浏览
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 96));    // 底部下载操作栏

        // ① 账号池
        var grpAcc = MakeCard("① 账号池 — 登录多个夸克账号叠加并发（10+ MiB/s）");
        var accLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        accLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        accLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        accLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));

        _accList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 6)
        };
        EnableDoubleBuffer(_accList);
        _accList.Columns.Add("账号昵称", 500);
        _accList.Columns.Add("状态", 150);
        _accList.Columns.Add("更新时间", 190);
        _accList.Resize += (_, _) => FitListViewColumns(_accList, [150, 190]);
        accLayout.Controls.Add(_accList, 0, 0);

        var accBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        accBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        accBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        accBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var leftBtns = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 2, 0, 0) };
        leftBtns.Controls.Add(MakeBtn("添加账号（Edge 登录）", (_, _) => AddLogin(), "primary"));
        leftBtns.Controls.Add(MakeBtn("手动粘贴 Cookie", (_, _) => AddManual()));
        leftBtns.Controls.Add(MakeBtn("刷新状态", async (_, _) => await RefreshAccountsAsync()));
        leftBtns.Controls.Add(MakeBtn("删除所选", (_, _) => DeleteSelected(), "danger"));
        accBar.Controls.Add(leftBtns, 0, 0);

        var openBtn = MakeBtn("打开下载目录", (_, _) => OpenOutDir());
        openBtn.Margin = new Padding(8, 2, 0, 0);
        openBtn.Anchor = AnchorStyles.Right;
        accBar.Controls.Add(openBtn, 1, 0);
        accLayout.Controls.Add(accBar, 0, 1);
        grpAcc.Controls.Add(accLayout);
        root.Controls.Add(grpAcc, 0, 0);

        // ② 分享浏览器（带复选框多选 + 文件夹递归）
        var grpShare = MakeCard("② 分享链接浏览 — 可勾选多个文件或整个文件夹递归下载（双击进入子目录）");
        var shareLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        shareLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shareLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        shareLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        shareLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var urlRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, RowCount = 1, Margin = Padding.Empty };
        urlRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        urlRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        urlRow.Controls.Add(new Label { Text = "分享链接：", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) }, 0, 0);
        _urlBox = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "粘贴 https://pan.quark.cn/s/... 或整段夸克分享口令", Margin = new Padding(0, 0, 10, 0) };
        urlRow.Controls.Add(_urlBox, 1, 0);
        urlRow.Controls.Add(new Label { Text = "提取码：", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) }, 2, 0);
        _pwdBox = new TextBox { Anchor = AnchorStyles.Left | AnchorStyles.Right, PlaceholderText = "可选", Margin = new Padding(0, 0, 10, 0) };
        urlRow.Controls.Add(_pwdBox, 3, 0);
        var parseBtn = MakeBtn("解析分享", async (_, _) => await ParseShareAsync(), "primary", 96);
        parseBtn.Anchor = AnchorStyles.Right;
        parseBtn.Margin = Padding.Empty;
        urlRow.Controls.Add(parseBtn, 4, 0);
        shareLayout.Controls.Add(urlRow, 0, 0);

        var navRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        navRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        navRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        navRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _pathLabel = new Label { Text = "当前路径：根目录", AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = Color.FromArgb(51, 65, 85) };
        navRow.Controls.Add(_pathLabel, 0, 0);

        var navBtns = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        navBtns.Controls.Add(MakeBtn("全选", (_, _) => SetAllChecks(true), height: 28, minWidth: 64));
        navBtns.Controls.Add(MakeBtn("取消全选", (_, _) => SetAllChecks(false), height: 28, minWidth: 84));
        var upBtn = MakeBtn("返回上一级", async (_, _) => await GoUpAsync(), height: 28, minWidth: 96);
        upBtn.Margin = Padding.Empty;
        navBtns.Controls.Add(upBtn);
        navRow.Controls.Add(navBtns, 1, 0);
        shareLayout.Controls.Add(navRow, 0, 1);

        _fileList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            CheckBoxes = true,
            GridLines = true,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 4, 0, 0)
        };
        EnableDoubleBuffer(_fileList);
        _fileList.Columns.Add("文件名（勾选即可批量/整文件夹下载）", 660);
        _fileList.Columns.Add("大小", 130, HorizontalAlignment.Right);
        _fileList.Columns.Add("类型", 100);
        _fileList.Resize += (_, _) => FitListViewColumns(_fileList, [130, 100]);
        _fileList.ItemChecked += (_, _) => UpdateSelectionSummary();
        _fileList.SelectedIndexChanged += (_, _) => UpdateSelectionSummary();
        _fileList.DoubleClick += async (_, _) => await OnFileDoubleClickAsync();
        shareLayout.Controls.Add(_fileList, 0, 2);

        grpShare.Controls.Add(shareLayout);
        root.Controls.Add(grpShare, 0, 1);

        // ③ 底部批量下载操作栏
        var grpAct = MakeCard("③ 添加到多任务下载队列");
        grpAct.Margin = Padding.Empty;
        var actRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 6, RowCount = 1 };
        actRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        actRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        actRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        actRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        actRow.Controls.Add(new Label { Text = "保存到：", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) }, 0, 0);
        _outBox = new TextBox { Text = _defaultOut, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 8, 0) };
        actRow.Controls.Add(_outBox, 1, 0);
        var chooseBtn = MakeBtn("选择目录", (_, _) => ChooseOut(), height: 32);
        chooseBtn.Anchor = AnchorStyles.Left;
        chooseBtn.Margin = new Padding(0, 0, 14, 0);
        actRow.Controls.Add(chooseBtn, 2, 0);

        _selCountLabel = new Label
        {
            Text = "勾选或选中文件/文件夹后点右侧下载",
            AutoSize = true,
            AutoEllipsis = true,
            Anchor = AnchorStyles.Left,
            ForeColor = Color.FromArgb(30, 64, 175)
        };
        actRow.Controls.Add(_selCountLabel, 3, 0);

        _dlSelBtn = MakeBtn("下载所选（含文件夹）", async (_, _) => await EnqueueSelectedAsync(false), "primary", 168, 34);
        _dlSelBtn.Anchor = AnchorStyles.Right;
        _dlSelBtn.Margin = new Padding(8, 0, 8, 0);
        actRow.Controls.Add(_dlSelBtn, 4, 0);

        _dlAllBtn = MakeBtn("下载当前全部", async (_, _) => await EnqueueSelectedAsync(true), "success", 120, 34);
        _dlAllBtn.Anchor = AnchorStyles.Right;
        _dlAllBtn.Margin = Padding.Empty;
        actRow.Controls.Add(_dlAllBtn, 5, 0);

        grpAct.Controls.Add(actRow);
        root.Controls.Add(grpAct, 0, 2);

        _tabBrowse.Controls.Add(root);
    }

    private void BuildQueueTab()
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 118));   // 并发控制与总进度
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 62));     // 任务队列列表
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 38));     // 实时日志

        // 顶部并发控制卡
        var grpCtrl = MakeCard("并发引擎控制 — 多任务并行 × 多账号多线程 Range 分片");
        var ctrlLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        ctrlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ctrlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        ctrlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
        ctrlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var bar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var paramsFlow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0) };
        paramsFlow.Controls.Add(new Label { Text = "同时任务数：", AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
        _parallelNum = new NumericUpDown { Minimum = 1, Maximum = 8, Value = 3, Width = 54, Margin = new Padding(0, 2, 12, 0) };
        paramsFlow.Controls.Add(_parallelNum);
        paramsFlow.Controls.Add(new Label { Text = "每号线程：", AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
        _connNum = new NumericUpDown { Minimum = 1, Maximum = 16, Value = 4, Width = 54, Margin = new Padding(0, 2, 12, 0) };
        paramsFlow.Controls.Add(_connNum);
        paramsFlow.Controls.Add(new Label { Text = "每段 MiB：", AutoSize = true, Margin = new Padding(0, 5, 4, 0) });
        _chunkNum = new NumericUpDown { Minimum = 1, Maximum = 64, Value = 8, Width = 54, Margin = new Padding(0, 2, 10, 0) };
        paramsFlow.Controls.Add(_chunkNum);
        bar.Controls.Add(paramsFlow, 0, 0);

        var btnsFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 2, 0, 0) };
        var btnOpen2 = MakeBtn("打开目录", (_, _) => OpenOutDir(), height: 32);
        btnOpen2.Margin = Padding.Empty;
        var btnClearDone = MakeBtn("清理已完成", (_, _) => ClearQueue(true), height: 32);
        var btnCancelSel = MakeBtn("取消所选", (_, _) => CancelSelectedTasks(), "danger", height: 32);
        var btnRetry = MakeBtn("重试失败", (_, _) => RetryFailed(), height: 32);
        _stopQueueBtn = MakeBtn("暂停全部", (_, _) => StopQueue(), "danger", height: 32);
        _stopQueueBtn.Enabled = false;
        _startQueueBtn = MakeBtn("开始 / 继续队列", (_, _) => StartQueueIfNeeded(), "primary", height: 32);

        btnsFlow.Controls.AddRange([btnOpen2, btnClearDone, btnCancelSel, btnRetry, _stopQueueBtn, _startQueueBtn]);
        bar.Controls.Add(btnsFlow, 1, 0);
        ctrlLayout.Controls.Add(bar, 0, 0);

        _totalProgress = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000, Margin = new Padding(0, 4, 0, 2) };
        ctrlLayout.Controls.Add(_totalProgress, 0, 1);

        _statusLabel = new Label { Text = "队列空闲 — 在“分享浏览”页勾选文件或文件夹即可一键加入并发下载", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(71, 85, 105) };
        ctrlLayout.Controls.Add(_statusLabel, 0, 2);

        grpCtrl.Controls.Add(ctrlLayout);
        root.Controls.Add(grpCtrl, 0, 0);

        // 任务列表
        var grpList = MakeCard("下载任务列表（实时字节级进度与瞬时速度）");
        _queueList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            BorderStyle = BorderStyle.FixedSingle
        };
        EnableDoubleBuffer(_queueList);
        _queueList.Columns.Add("文件 / 目录路径", 560);
        _queueList.Columns.Add("大小", 110, HorizontalAlignment.Right);
        _queueList.Columns.Add("进度", 95, HorizontalAlignment.Right);
        _queueList.Columns.Add("实时速度", 115, HorizontalAlignment.Right);
        _queueList.Columns.Add("状态", 110);
        _queueList.Resize += (_, _) => FitListViewColumns(_queueList, [110, 95, 115, 110]);
        var ctxMenu = new ContextMenuStrip();
        ctxMenu.Items.Add("停止所选任务", null, (_, _) => CancelSelectedTasks());
        ctxMenu.Items.Add("重试所选任务", null, (_, _) => RetrySelectedTasks());
        ctxMenu.Items.Add("打开所在目录", null, (_, _) => OpenSelectedTaskDir());
        ctxMenu.Items.Add(new ToolStripSeparator());
        ctxMenu.Items.Add("清空全部队列", null, (_, _) => ClearQueue(false));
        _queueList.ContextMenuStrip = ctxMenu;
        grpList.Controls.Add(_queueList);
        root.Controls.Add(grpList, 0, 1);

        // 日志
        var grpLog = MakeCard("实时运行日志");
        grpLog.Margin = Padding.Empty;
        _logBox = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9.0f),
            BackColor = Color.FromArgb(15, 23, 42),
            ForeColor = Color.FromArgb(226, 232, 240)
        };
        grpLog.Controls.Add(_logBox);
        root.Controls.Add(grpLog, 0, 2);

        _tabQueue.Controls.Add(root);
    }

    private static void FitListViewColumns(ListView lv, int[] fixedTailWidths)
    {
        if (lv.Columns.Count != fixedTailWidths.Length + 1) return;
        int avail = lv.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 6;
        int fixedSum = fixedTailWidths.Sum();
        lv.Columns[0].Width = Math.Max(220, avail - fixedSum);
        for (int i = 0; i < fixedTailWidths.Length; i++)
            lv.Columns[i + 1].Width = fixedTailWidths[i];
    }

    private void Ui(Action action)
    {
        if (IsDisposed) return;
        if (InvokeRequired) BeginInvoke(action);
        else action();
    }

    private void Log(string msg)
    {
        Ui(() => _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {msg}{Environment.NewLine}"));
    }

    private void SetStatus(string text) => Ui(() => _statusLabel.Text = text);

    private void UpdateGlobalDashboard()
    {
        long delta = Interlocked.Exchange(ref _windowBytes, 0);
        double inst = delta / 0.5;
        _globalSpeedBps = _queueRunning ? (_globalSpeedBps * 0.45 + inst * 0.55) : 0;

        int totalCount, doneCount, runCount;
        long totalBytes = 0, doneBytes = 0;
        lock (_queueLock)
        {
            totalCount = _queue.Count;
            doneCount = _queue.Count(x => x.IsCompleted);
            runCount = _queue.Count(x => x.IsRunning);
            foreach (var t in _queue)
            {
                totalBytes += t.TotalBytes;
                doneBytes += Math.Min(t.TotalBytes, t.DownloadedBytes);
            }
        }

        _badgeSpeed.Text = $"总速度：{DownloadEngine.HumanSize(_globalSpeedBps)}/s";
        _badgeQueue.Text = $"队列：{doneCount}/{totalCount}";
        _tabQueue.Text = $"⚡ 下载任务队列 ({doneCount}/{totalCount})";

        if (totalBytes > 0)
        {
            double pct = Math.Clamp(doneBytes * 100.0 / totalBytes, 0, 100);
            _totalProgress.Value = Math.Clamp((int)(pct * 10), 0, 1000);
            if (_queueRunning)
            {
                _statusLabel.Text = $"总进度 {pct:F1}%  ·  {DownloadEngine.HumanSize(doneBytes)} / {DownloadEngine.HumanSize(totalBytes)}  ·  实时总速度 {DownloadEngine.HumanSize(_globalSpeedBps)}/s  ·  {runCount} 任务并行中";
            }
        }
    }

    private void RenderAccounts()
    {
        Ui(() =>
        {
            _accList.Items.Clear();
            List<AccountRecord> snap;
            lock (_accLock) snap = _accounts.ToList();
            int okCount = 0;
            foreach (var a in snap)
            {
                if (a.status == "ok") okCount++;
                string st = a.status switch { "ok" => "✅ 可用", "expired" => "❌ 已失效", _ => a.status ?? "未检查" };
                long ts = a.last_check > 0 ? a.last_check : a.created;
                string tstr = ts > 0 ? DateTimeOffset.FromUnixTimeSeconds(ts).ToLocalTime().ToString("MM-dd HH:mm") : "";
                var item = new ListViewItem(string.IsNullOrEmpty(a.nickname) ? "-" : a.nickname) { Tag = a.id };
                item.SubItems.Add(st);
                item.SubItems.Add(tstr);
                _accList.Items.Add(item);
            }
            _badgeAcc.Text = $"账号：{okCount}/{snap.Count} 可用";
        });
    }

    private void ChooseOut()
    {
        using var fbd = new FolderBrowserDialog { SelectedPath = _outBox.Text };
        if (fbd.ShowDialog(this) == DialogResult.OK)
            _outBox.Text = fbd.SelectedPath;
    }

    private void OpenOutDir()
    {
        string dir = string.IsNullOrWhiteSpace(_outBox.Text) ? _defaultOut : _outBox.Text.Trim();
        Directory.CreateDirectory(dir);
        Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
    }

    // ==================== 账号池逻辑 ====================
    private void AddLogin()
    {
        if (_edgePath == null) { MessageBox.Show(this, "未找到 Microsoft Edge，请使用“手动粘贴 Cookie”。", "提示"); return; }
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
            Text = "添加夸克账号",
            Size = new Size(520, 230),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            Font = Font,
            BackColor = Color.White,
            Padding = new Padding(16)
        };
        _loginDlg = dlg;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 55));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 45));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

        layout.Controls.Add(new Label
        {
            Text = "1. 在弹出的 Edge 窗口里扫码或手机号登录夸克网盘\r\n2. 进入网盘主页后，点击下方“我已登录，抓取 Cookie”\r\n3. 抓取成功后会自动关闭该专用浏览器窗口",
            Dock = DockStyle.Fill
        }, 0, 0);
        var st = new Label { Text = "等待登录…", ForeColor = Color.FromArgb(37, 99, 235), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
        layout.Controls.Add(st, 0, 1);

        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(0, 4, 0, 0) };
        var btnCancel = MakeBtn("取消", async (_, _) => { await CloseLoginBrowserAsync(); dlg.Close(); }, minWidth: 84);
        btnCancel.Margin = Padding.Empty;

        Button btnCap = null!;
        btnCap = MakeBtn("我已登录，抓取 Cookie", async (_, _) =>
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
            catch (Exception ex)
            {
                st.Text = "抓取失败：" + ex.Message;
                btnCap.Enabled = true;
            }
        }, "primary", 180);
        btnCap.Margin = new Padding(0, 0, 10, 0);

        btnRow.Controls.AddRange([btnCancel, btnCap]);
        layout.Controls.Add(btnRow, 0, 2);
        dlg.FormClosing += async (_, _) => await CloseLoginBrowserAsync();
        dlg.Controls.Add(layout);
        dlg.Show(this);
    }

    private async Task CloseLoginBrowserAsync()
    {
        int? port = _loginPort;
        Process? proc = _loginProc;
        _loginPort = null;
        _loginProc = null;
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
            var existing = !string.IsNullOrEmpty(uid)
                ? _accounts.FirstOrDefault(a => QuarkApi.CookieUid(a.cookie) == uid)
                : null;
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
        SaveAccounts();
        RenderAccounts();
        Log($"账号{action}{tag}：{nick}");
    }

    private void AddManual()
    {
        using var dlg = new Form
        {
            Text = "手动粘贴 Cookie", Size = new Size(640, 280), StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, Font = Font, BackColor = Color.White, Padding = new Padding(14)
        };
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.Controls.Add(new Label { Text = "粘贴完整 Cookie（必须包含 __pus、__puus）：", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, 0);
        var txt = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 8) };
        layout.Controls.Add(txt, 0, 1);

        var btnRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        var cancel = MakeBtn("取消", (_, _) => dlg.Close(), minWidth: 84);
        cancel.Margin = Padding.Empty;
        Button ok = null!;
        ok = MakeBtn("验证并添加", async (_, _) =>
        {
            string val = txt.Text.Trim();
            if (string.IsNullOrEmpty(val)) return;
            ok.Enabled = false;
            try
            {
                var (nick, ck2) = await QuarkApi.AccountInfoAsync(val);
                UpsertAccount(nick, ck2, "（手动）");
                dlg.DialogResult = DialogResult.OK;
                dlg.Close();
            }
            catch (Exception ex) { MessageBox.Show(dlg, ex.Message, "Cookie 无效"); ok.Enabled = true; }
        }, "primary", 110);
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
        SaveAccounts();
        RenderAccounts();
    }

    private void DeleteSelected()
    {
        if (_accList.SelectedItems.Count == 0) return;
        var ids = _accList.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag?.ToString() ?? "").ToHashSet();
        if (MessageBox.Show(this, $"从账号池移除选中的 {ids.Count} 个账号？", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes) return;
        lock (_accLock) _accounts.RemoveAll(a => ids.Contains(a.id));
        SaveAccounts();
        RenderAccounts();
        Log("已移除选中账号");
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
        if (acc == null) { MessageBox.Show(this, "请先在账号池里添加一个账号"); return; }
        string pwdId, passcode;
        try { (pwdId, passcode) = QuarkApi.ParseShareUrl(url, _pwdBox.Text); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "链接无效"); return; }

        _selCountLabel.Text = "正在解析分享…";
        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (stoken, ck2) = await QuarkApi.ShareTokenAsync(ck, pwdId, passcode);
            var (files, ck3) = await QuarkApi.ShareDetailAsync(ck2, pwdId, stoken, "0");
            lock (_accLock) { acc.cookie = ck3; acc.status = "ok"; }
            SaveAccounts();
            _sharePwdId = pwdId; _sharePasscode = passcode; _shareStoken = stoken; _sharePdirFid = "0";
            _dirStack.Clear();
            _dirStack.Add(("0", "根目录"));
            ShowFiles(files, "根目录");
            Log($"分享解析成功，根目录共 {files.Count} 项（含 {files.Count(x => x.IsDir)} 个文件夹）");
        }
        catch (Exception ex)
        {
            Log($"分享解析失败：{ex.Message}");
            MessageBox.Show(this, ex.Message, "解析失败");
            _selCountLabel.Text = "解析失败";
        }
    }

    private void ShowFiles(List<ShareFileItem> files, string label)
    {
        Ui(() =>
        {
            _currentFiles = files;
            _fileList.BeginUpdate();
            _fileList.Items.Clear();
            foreach (var f in files)
            {
                var item = new ListViewItem((f.IsDir ? "📁 " : "📄 ") + f.FileName) { Tag = f };
                item.SubItems.Add(f.IsDir ? "文件夹" : DownloadEngine.HumanSize(f.Size));
                item.SubItems.Add(f.IsDir ? "目录(可递归)" : "文件");
                _fileList.Items.Add(item);
            }
            _fileList.EndUpdate();
            _pathLabel.Text = $"当前路径：{label}（共 {files.Count} 项）";
            UpdateSelectionSummary();
        });
    }

    private void SetAllChecks(bool check)
    {
        _fileList.BeginUpdate();
        foreach (ListViewItem it in _fileList.Items) it.Checked = check;
        _fileList.EndUpdate();
        UpdateSelectionSummary();
    }

    private List<ShareFileItem> GetTargetItems(bool allInDir)
    {
        if (allInDir) return _currentFiles.ToList();
        var checkedItems = _fileList.CheckedItems.Cast<ListViewItem>()
            .Select(i => i.Tag as ShareFileItem).Where(x => x != null).Cast<ShareFileItem>().ToList();
        if (checkedItems.Count > 0) return checkedItems;
        return _fileList.SelectedItems.Cast<ListViewItem>()
            .Select(i => i.Tag as ShareFileItem).Where(x => x != null).Cast<ShareFileItem>().ToList();
    }

    private void UpdateSelectionSummary()
    {
        var list = GetTargetItems(false);
        if (list.Count == 0)
        {
            _selCountLabel.Text = "勾选或选中文件/文件夹后点右侧下载";
            return;
        }
        int dirs = list.Count(x => x.IsDir);
        int files = list.Count - dirs;
        long bytes = list.Where(x => !x.IsDir).Sum(x => x.Size);
        _selCountLabel.Text = dirs > 0
            ? $"已选 {dirs} 个文件夹 + {files} 个文件（将自动递归展开子目录）"
            : $"已选 {files} 个文件，共 {DownloadEngine.HumanSize(bytes)}";
    }

    private async Task OnFileDoubleClickAsync()
    {
        if (_fileList.SelectedItems.Count == 0) return;
        if (_fileList.SelectedItems[0].Tag is not ShareFileItem f || !f.IsDir) return;
        if (_sharePwdId == null || _shareStoken == null) return;
        var acc = PickAccount();
        if (acc == null) return;
        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (files, ck2) = await QuarkApi.ShareDetailAsync(ck, _sharePwdId, _shareStoken, f.Fid);
            lock (_accLock) acc.cookie = ck2;
            SaveAccounts();
            _dirStack.Add((f.Fid, f.FileName));
            _sharePdirFid = f.Fid;
            ShowFiles(files, string.Join("/", _dirStack.Select(x => x.name)));
        }
        catch (Exception ex) { Log($"进入目录失败：{ex.Message}"); }
    }

    private async Task GoUpAsync()
    {
        if (_dirStack.Count <= 1 || _sharePwdId == null || _shareStoken == null) return;
        var acc = PickAccount();
        if (acc == null) return;
        _dirStack.RemoveAt(_dirStack.Count - 1);
        string fid = _dirStack[^1].fid;
        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (files, ck2) = await QuarkApi.ShareDetailAsync(ck, _sharePwdId, _shareStoken, fid);
            lock (_accLock) acc.cookie = ck2;
            SaveAccounts();
            _sharePdirFid = fid;
            ShowFiles(files, string.Join("/", _dirStack.Select(x => x.name)));
        }
        catch (Exception ex) { Log($"返回上级失败：{ex.Message}"); }
    }

    // ==================== 文件夹递归入队 & 多任务多线程调度 ====================
    private async Task EnqueueSelectedAsync(bool allInDir)
    {
        if (_sharePwdId == null || _shareStoken == null) { MessageBox.Show(this, "请先解析分享链接"); return; }
        var targets = GetTargetItems(allInDir);
        if (targets.Count == 0) { MessageBox.Show(this, "请先勾选或选中至少一个文件/文件夹"); return; }
        var acc = PickAccount();
        if (acc == null) { MessageBox.Show(this, "请先在账号池里添加一个账号"); return; }

        string outDir = string.IsNullOrWhiteSpace(_outBox.Text) ? _defaultOut : _outBox.Text.Trim();
        Directory.CreateDirectory(outDir);

        _dlSelBtn.Enabled = false;
        _dlAllBtn.Enabled = false;
        _selCountLabel.Text = "正在递归扫描文件夹结构…";

        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (items, ck2) = await DownloadEngine.ExpandSelectionAsync(
                ck, _sharePwdId, _sharePasscode, _shareStoken, _sharePdirFid, targets, outDir, Log, CancellationToken.None);
            lock (_accLock) acc.cookie = ck2;
            SaveAccounts();

            if (items.Count == 0)
            {
                MessageBox.Show(this, "所选文件夹下没有可下载的文件");
                return;
            }

            int added = 0;
            lock (_queueLock)
            {
                foreach (var item in items)
                {
                    if (_queue.Any(q => q.Fid == item.Fid && q.OutPath == item.OutPath && !q.IsCompleted))
                        continue;
                    _queue.Add(item);
                    AddQueueRowUi(item);
                    added++;
                }
            }
            Log($"已加入下载队列：{added} 个文件（共 {DownloadEngine.HumanSize(items.Sum(x => x.TotalBytes))}）");
            if (added > 0)
            {
                for (int i = 0; i < added; i++) _queueSignal.Release();
            }
            _tabs.SelectedTab = _tabQueue;
            StartQueueIfNeeded();
        }
        catch (Exception ex)
        {
            Log($"扫描入队失败：{ex.Message}");
            MessageBox.Show(this, ex.Message, "扫描失败");
        }
        finally
        {
            _dlSelBtn.Enabled = true;
            _dlAllBtn.Enabled = true;
            UpdateSelectionSummary();
        }
    }

    private void AddQueueRowUi(DownloadTaskItem task)
    {
        Ui(() =>
        {
            var row = new ListViewItem(task.RelativePath) { Tag = task.Id };
            row.SubItems.Add(DownloadEngine.HumanSize(task.TotalBytes));
            row.SubItems.Add("0.0%");
            row.SubItems.Add("-");
            row.SubItems.Add(task.Status);
            _queueList.Items.Add(row);
            _queueRowMap[task.Id] = row;
        });
    }

    private void UpdateQueueRowUi(DownloadTaskItem task)
    {
        Ui(() =>
        {
            if (!_queueRowMap.TryGetValue(task.Id, out var row)) return;
            double pct = task.TotalBytes > 0 ? Math.Clamp(task.DownloadedBytes * 100.0 / task.TotalBytes, 0, 100) : (task.IsCompleted ? 100 : 0);
            row.SubItems[1].Text = DownloadEngine.HumanSize(task.TotalBytes);
            row.SubItems[2].Text = $"{pct:F1}%";
            row.SubItems[3].Text = task.SpeedBps > 100 ? $"{DownloadEngine.HumanSize(task.SpeedBps)}/s" : "-";
            row.SubItems[4].Text = task.Status;
            row.ForeColor = task.Status switch
            {
                "✅ 完成" => Color.FromArgb(22, 163, 74),
                "❌ 失败" => Color.FromArgb(220, 38, 38),
                "下载中" => Color.FromArgb(37, 99, 235),
                _ => Color.FromArgb(51, 65, 85)
            };
        });
    }

    private void StartQueueIfNeeded()
    {
        if (_queueRunning) return;
        List<AccountRecord> accounts;
        lock (_accLock) accounts = _accounts.Where(a => !string.IsNullOrEmpty(a.cookie)).ToList();
        if (accounts.Count == 0) { MessageBox.Show(this, "请先添加至少一个夸克账号"); return; }

        bool hasPending;
        lock (_queueLock)
            hasPending = _queue.Any(t => !t.IsCompleted);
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
                // 1. 账号按 __uid 去重
                var uniq = new Dictionary<string, AccountRecord>();
                foreach (var a in accounts)
                {
                    string key = QuarkApi.CookieUid(a.cookie);
                    if (string.IsNullOrEmpty(key)) key = a.cookie;
                    if (!uniq.TryGetValue(key, out var prev) || a.cookie.Length > prev.cookie.Length)
                        uniq[key] = a;
                }
                var uniqueAccs = uniq.Values.ToList();
                Log($"启动多任务并发引擎：{uniqueAccs.Count} 个独立账号，同时下载 {maxParallel} 个文件，每号 {perAccConn} 线程");

                // 2. 为每个账号缓存 (pwdId -> stoken) 与 (pwdId:pdirFid -> fid->shareFidToken) 避免批量文件重复刷列表！
                var stokenCache = new ConcurrentDictionary<string, string>(); // accId:pwdId -> stoken
                var dirCache = new ConcurrentDictionary<string, Dictionary<string, string>>(); // accId:pwdId:pdirFid -> (fid -> token)
                var accCookieMap = new ConcurrentDictionary<string, string>();
                var accLocks = new ConcurrentDictionary<string, SemaphoreSlim>();
                foreach (var a in uniqueAccs)
                {
                    accCookieMap[a.id] = a.cookie;
                    accLocks[a.id] = new SemaphoreSlim(1, 1);
                }

                // 慢线路黑名单（批次内首次测速自动剔除）
                var badAccountIds = new ConcurrentDictionary<string, bool>();
                bool speedTested = false;
                var testLock = new SemaphoreSlim(1, 1);

                async Task<List<DownloadLane>> BuildLanesForTaskAsync(DownloadTaskItem task)
                {
                    var lanes = new ConcurrentBag<DownloadLane>();
                    var activeAccs = uniqueAccs.Where(a => !badAccountIds.ContainsKey(a.id)).ToList();
                    if (activeAccs.Count == 0) activeAccs = uniqueAccs;

                    await Task.WhenAll(activeAccs.Select(async acc =>
                    {
                        var lck = accLocks[acc.id];
                        await lck.WaitAsync(ct);
                        try
                        {
                            string ck = accCookieMap[acc.id];
                            string stKey = $"{acc.id}:{task.PwdId}";
                            if (!stokenCache.TryGetValue(stKey, out var stoken))
                            {
                                ck = await QuarkApi.RefreshSessionAsync(ck, ct);
                                (stoken, ck) = await QuarkApi.ShareTokenAsync(ck, task.PwdId, task.Passcode, ct);
                                stokenCache[stKey] = stoken;
                            }

                            string dirKey = $"{acc.id}:{task.PwdId}:{task.PdirFid}";
                            if (!dirCache.TryGetValue(dirKey, out var fidMap))
                            {
                                var (files, ck2) = await QuarkApi.ShareDetailAsync(ck, task.PwdId, stoken, task.PdirFid, ct);
                                ck = ck2;
                                fidMap = files.ToDictionary(x => x.Fid, x => x.ShareFidToken);
                                dirCache[dirKey] = fidMap;
                            }

                            if (!fidMap.TryGetValue(task.Fid, out var fidToken))
                                throw new Exception("目录中未找到文件");

                            var (link, ck3) = await QuarkApi.ShareDownloadLinkAsync(ck, task.PwdId, stoken, task.Fid, fidToken, ct);
                            accCookieMap[acc.id] = ck3;
                            lock (_accLock) { acc.cookie = ck3; acc.status = "ok"; acc.last_check = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }
                            lanes.Add(new DownloadLane
                            {
                                Name = string.IsNullOrEmpty(acc.nickname) ? acc.id : acc.nickname,
                                Url = link.Url,
                                Cookie = ck3,
                                Ua = QuarkApi.ClientUa,
                                Referer = "https://pan.quark.cn/"
                            });
                        }
                        catch (OperationCanceledException) { }
                        catch (Exception ex)
                        {
                            Log($"[取链失败] {task.FileName} / {acc.nickname}: {ex.Message}");
                        }
                        finally { lck.Release(); }
                    }));

                    var list = lanes.ToList();
                    // 仅对本批次首个 >= 2 MiB 的文件执行一次 1 MiB 线路测速，剔除被限速的慢号
                    if (!speedTested && list.Count > 1 && task.TotalBytes >= 2 * 1024 * 1024)
                    {
                        await testLock.WaitAsync(ct);
                        try
                        {
                            if (!speedTested)
                            {
                                speedTested = true;
                                Log("对多账号线路执行 1 MiB 测速优选…");
                                var scored = await Task.WhenAll(list.Select(async l =>
                                {
                                    var (code, sz, spd) = await DownloadEngine.MeasureLaneAsync(l, ct);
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

                // 3. 动态多任务并行消费者池：支持边下载边追加新分享链接任务，空闲 Worker 立刻抢单并行开跑！
                int activeWorkers = 0;
                var workers = Enumerable.Range(0, Math.Max(1, maxParallel)).Select(workerId => Task.Run(async () =>
                {
                    while (!ct.IsCancellationRequested)
                    {
                        DownloadTaskItem? taskItem = null;
                        bool allIdleAndEmpty = false;
                        lock (_queueLock)
                        {
                            taskItem = _queue.FirstOrDefault(t => t.Status is "排队中" or "⏸ 已停止");
                            if (taskItem != null)
                            {
                                taskItem.Status = "取直链";
                                activeWorkers++;
                            }
                            else if (activeWorkers == 0)
                            {
                                allIdleAndEmpty = true;
                            }
                        }

                        if (allIdleAndEmpty)
                        {
                            _queueSignal.Release(); // 唤醒其他可能在等待的 worker 一并优雅结束
                            break;
                        }

                        if (taskItem == null)
                        {
                            // 其他 worker 正在下载中，等待有新任务追加或任务结束
                            try { await _queueSignal.WaitAsync(TimeSpan.FromMilliseconds(400), ct); }
                            catch (OperationCanceledException) { break; }
                            continue;
                        }

                        UpdateQueueRowUi(taskItem);
                        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        taskItem.TaskCts = linkedCts;
                        try
                        {
                            var lanes = await BuildLanesForTaskAsync(taskItem);
                            if (lanes.Count == 0) throw new Exception("没有可用账号直链");
                            int totalBudget = Math.Max(1, perAccConn * lanes.Count);
                            int perFileConn = Math.Max(2, totalBudget / Math.Min(maxParallel, 2));
                            await DownloadEngine.DownloadFileAsync(
                                taskItem, lanes, perFileConn, chunkMb,
                                Log,
                                UpdateQueueRowUi,
                                delta => Interlocked.Add(ref _windowBytes, delta),
                                linkedCts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            taskItem.Status = "⏸ 已停止";
                            taskItem.SpeedBps = 0;
                            UpdateQueueRowUi(taskItem);
                        }
                        catch (Exception ex)
                        {
                            taskItem.Status = "❌ 失败";
                            taskItem.ErrorMsg = ex.Message;
                            taskItem.SpeedBps = 0;
                            UpdateQueueRowUi(taskItem);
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
                SaveAccounts();
                RenderAccounts();
                Log("当前队列所有任务已处理完毕！");
            }
            catch (OperationCanceledException)
            {
                Log("已暂停全部任务（所有已完成分片已保留，随时可点“开始 / 继续队列”续传）");
            }
            catch (Exception ex)
            {
                Log($"队列异常：{ex.Message}");
            }
            finally
            {
                Ui(() =>
                {
                    _queueRunning = false;
                    _queueCts?.Dispose();
                    _queueCts = null;
                    _startQueueBtn.Enabled = true;
                    _stopQueueBtn.Enabled = false;
                    int done, fail, total;
                    lock (_queueLock)
                    {
                        total = _queue.Count;
                        done = _queue.Count(x => x.IsCompleted);
                        fail = _queue.Count(x => x.Status == "❌ 失败");
                    }
                    SetStatus(fail > 0
                        ? $"队列结束：完成 {done}/{total}，失败 {fail} 项（可点“重试失败项”）"
                        : $"全部完成：{done}/{total} 个文件已保存到 {_outBox.Text}");
                });
            }
        });
    }

    private void StopQueue()
    {
        if (!_queueRunning || _queueCts == null) return;
        Log("正在暂停全部下载任务…");
        _queueCts.Cancel();
    }

    private void RetryFailed()
    {
        int count = 0;
        lock (_queueLock)
        {
            foreach (var t in _queue.Where(x => x.Status is "❌ 失败" or "⏸ 已停止"))
            {
                t.Status = "排队中";
                t.ErrorMsg = "";
                UpdateQueueRowUi(t);
                count++;
            }
        }
        if (count > 0)
        {
            for (int i = 0; i < count; i++) _queueSignal.Release();
            Log($"已重置 {count} 个失败/暂停任务，重新加入并行下载");
            StartQueueIfNeeded();
        }
    }

    private void CancelSelectedTasks()
    {
        if (_queueList.SelectedItems.Count == 0) return;
        var ids = _queueList.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag?.ToString() ?? "").ToHashSet();
        int cnt = 0;
        lock (_queueLock)
        {
            foreach (var t in _queue.Where(x => ids.Contains(x.Id)))
            {
                if (t.IsRunning && t.TaskCts != null)
                {
                    try { t.TaskCts.Cancel(); } catch { }
                    cnt++;
                }
                else if (t.Status == "排队中")
                {
                    t.Status = "⏸ 已停止";
                    UpdateQueueRowUi(t);
                    cnt++;
                }
            }
        }
        if (cnt > 0) Log($"已停止所选的 {cnt} 个任务（已完成分片保留可续传）");
    }

    private void RetrySelectedTasks()
    {
        if (_queueList.SelectedItems.Count == 0) return;
        var ids = _queueList.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag?.ToString() ?? "").ToHashSet();
        int cnt = 0;
        lock (_queueLock)
        {
            foreach (var t in _queue.Where(x => ids.Contains(x.Id) && !x.IsRunning && !x.IsCompleted))
            {
                t.Status = "排队中";
                t.ErrorMsg = "";
                UpdateQueueRowUi(t);
                cnt++;
            }
        }
        if (cnt > 0)
        {
            for (int i = 0; i < cnt; i++) _queueSignal.Release();
            StartQueueIfNeeded();
        }
    }

    private void OpenSelectedTaskDir()
    {
        if (_queueList.SelectedItems.Count == 0) { OpenOutDir(); return; }
        string id = _queueList.SelectedItems[0].Tag?.ToString() ?? "";
        string? path = null;
        lock (_queueLock) path = _queue.FirstOrDefault(x => x.Id == id)?.OutPath;
        string? dir = !string.IsNullOrEmpty(path) ? Path.GetDirectoryName(path) : null;
        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        else
            OpenOutDir();
    }

    private void ClearQueue(bool onlyCompleted)
    {
        if (!onlyCompleted && _queueRunning)
        {
            MessageBox.Show(this, "请先点“暂停全部”再清空整个队列");
            return;
        }
        lock (_queueLock)
        {
            var toRemove = onlyCompleted
                ? _queue.Where(x => x.IsCompleted).ToList()
                : _queue.ToList();
            foreach (var item in toRemove)
            {
                _queue.Remove(item);
                if (_queueRowMap.Remove(item.Id, out var row))
                    _queueList.Items.Remove(row);
            }
        }
        UpdateGlobalDashboard();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_queueRunning)
        {
            if (MessageBox.Show(this, "队列还有正在下载的任务，确定退出？", "提示", MessageBoxButtons.YesNo) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _queueCts?.Cancel();
        }
        _ = CloseLoginBrowserAsync();
    }
}
