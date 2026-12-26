using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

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

    private CancellationTokenSource? _dlCts;
    private Process? _loginProc;
    private int? _loginPort;
    private Form? _loginDlg;

    // UI Controls
    private Label _badgeLabel = null!;
    private ListView _accList = null!;
    private TextBox _urlBox = null!;
    private TextBox _pwdBox = null!;
    private Label _pathLabel = null!;
    private ListView _fileList = null!;
    private TextBox _outBox = null!;
    private NumericUpDown _connNum = null!;
    private NumericUpDown _chunkNum = null!;
    private Label _selLabel = null!;
    private Button _startBtn = null!;
    private Button _stopBtn = null!;
    private ProgressBar _progress = null!;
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

        Text = "zza夸克下载器 · 夸克多账号高速下载器";
        Size = new Size(1060, 840);
        MinimumSize = new Size(940, 740);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Microsoft YaHei UI", 9.5f);
        BackColor = Color.FromArgb(241, 245, 249);
        ForeColor = Color.FromArgb(15, 23, 42);

        BuildUi();
        RenderAccounts();

        Log($"数据目录：{_appDir}");
        Log($"默认输出：{_defaultOut}");
        if (_edgePath == null)
            Log("提示：未找到 Microsoft Edge，可使用“手动粘贴 Cookie”添加账号");

        FormClosing += OnFormClosing;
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

    private static string SanitizeName(string name)
    {
        name = (name ?? "").Replace('\\', '/').Split('/').Last();
        name = Regex.Replace(name, @"[<>:""/\\|?*\x00-\x1f]", "_").Trim(' ', '.');
        return string.IsNullOrEmpty(name) ? "quark_download.bin" : name;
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

    private Button MakeBtn(string text, EventHandler onClick, bool primary = false, bool danger = false, int minWidth = 0, int height = 32)
    {
        var measured = TextRenderer.MeasureText(text, Font);
        int width = Math.Max(minWidth, measured.Width + 26);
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
        if (primary)
        {
            b.BackColor = Color.FromArgb(37, 99, 235);
            b.ForeColor = Color.White;
            b.FlatAppearance.BorderColor = Color.FromArgb(29, 78, 216);
            b.FlatAppearance.MouseOverBackColor = Color.FromArgb(29, 78, 216);
        }
        else if (danger)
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

    private static GroupBox MakeCard(string title)
    {
        return new GroupBox
        {
            Text = title,
            Dock = DockStyle.Fill,
            BackColor = Color.White,
            ForeColor = Color.FromArgb(15, 23, 42),
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0, 0, 0, 8)
        };
    }

    private void BuildUi()
    {
        // 顶部蓝色标题栏
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 56,
            BackColor = Color.FromArgb(30, 64, 175),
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
            Padding = Padding.Empty,
            Margin = Padding.Empty
        };
        var titleLbl = new Label
        {
            Text = "zza夸克下载器",
            Font = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold),
            ForeColor = Color.White,
            AutoSize = true,
            Margin = new Padding(0, 4, 14, 0)
        };
        var subLbl = new Label
        {
            Text = "多账号加速令牌 · 1 MiB 线路测速 · 分片并发续传",
            Font = new Font("Microsoft YaHei UI", 9f),
            ForeColor = Color.FromArgb(219, 234, 254),
            AutoSize = true,
            Margin = new Padding(0, 10, 0, 0)
        };
        titleStack.Controls.Add(titleLbl);
        titleStack.Controls.Add(subLbl);
        header.Controls.Add(titleStack, 0, 0);

        _badgeLabel = new Label
        {
            Text = "账号池：0 可用",
            Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold),
            ForeColor = Color.White,
            BackColor = Color.FromArgb(29, 78, 216),
            AutoSize = true,
            Padding = new Padding(10, 5, 10, 5),
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 4, 0, 0)
        };
        header.Controls.Add(_badgeLabel, 1, 0);

        // 主内容区
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            Padding = new Padding(12, 10, 12, 10),
            BackColor = Color.FromArgb(241, 245, 249)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 200));   // ① 账号池
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 56));     // ② 分享链接
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 168));   // ③ 下载控制
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 44));     // ④ 运行日志

        Controls.Add(root);
        Controls.Add(header);

        // ==================== ① 账号池 ====================
        var grpAcc = MakeCard("① 账号池 — 登录多个夸克账号叠加并发");
        var accLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        accLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        accLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        accLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

        _accList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            GridLines = true,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, 8)
        };
        _accList.Columns.Add("账号昵称", 460);
        _accList.Columns.Add("状态", 160);
        _accList.Columns.Add("更新时间", 200);
        _accList.Resize += (_, _) => FitListViewColumns(_accList, [160, 200]);
        accLayout.Controls.Add(_accList, 0, 0);

        var accBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        accBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        accBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        accBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var accLeftBtns = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = new Padding(0, 2, 0, 0)
        };
        accLeftBtns.Controls.Add(MakeBtn("添加账号（Edge 登录）", (_, _) => AddLogin(), primary: true));
        accLeftBtns.Controls.Add(MakeBtn("手动粘贴 Cookie", (_, _) => AddManual()));
        accLeftBtns.Controls.Add(MakeBtn("刷新状态", async (_, _) => await RefreshAccountsAsync()));
        accLeftBtns.Controls.Add(MakeBtn("删除所选", (_, _) => DeleteSelected(), danger: true));
        accBar.Controls.Add(accLeftBtns, 0, 0);

        var btnOpenOut = MakeBtn("打开下载目录", (_, _) => OpenOutDir());
        btnOpenOut.Margin = new Padding(8, 2, 0, 0);
        btnOpenOut.Anchor = AnchorStyles.Right;
        accBar.Controls.Add(btnOpenOut, 1, 0);

        accLayout.Controls.Add(accBar, 0, 1);
        grpAcc.Controls.Add(accLayout);
        root.Controls.Add(grpAcc, 0, 0);

        // ==================== ② 分享链接 ====================
        var grpShare = MakeCard("② 分享链接 — 支持直接粘贴整段夸克分享口令");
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

        var lblUrl = new Label
        {
            Text = "分享链接：",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 6, 0)
        };
        _urlBox = new TextBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            PlaceholderText = "粘贴 https://pan.quark.cn/s/... 或整段夸克分享文案",
            Margin = new Padding(0, 0, 12, 0)
        };
        var lblPwd = new Label
        {
            Text = "提取码：",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 6, 0)
        };
        _pwdBox = new TextBox
        {
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            PlaceholderText = "可选",
            Margin = new Padding(0, 0, 10, 0)
        };
        var parseBtn = MakeBtn("解析分享", async (_, _) => await ParseShareAsync(), primary: true, minWidth: 96);
        parseBtn.Anchor = AnchorStyles.Right;
        parseBtn.Margin = Padding.Empty;

        urlRow.Controls.Add(lblUrl, 0, 0);
        urlRow.Controls.Add(_urlBox, 1, 0);
        urlRow.Controls.Add(lblPwd, 2, 0);
        urlRow.Controls.Add(_pwdBox, 3, 0);
        urlRow.Controls.Add(parseBtn, 4, 0);
        shareLayout.Controls.Add(urlRow, 0, 0);

        var navRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        navRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        navRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        navRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _pathLabel = new Label
        {
            Text = "当前路径：根目录",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = Color.FromArgb(51, 65, 85)
        };
        var upBtn = MakeBtn("返回上一级", async (_, _) => await GoUpAsync(), minWidth: 96, height: 30);
        upBtn.Anchor = AnchorStyles.Right;
        upBtn.Margin = Padding.Empty;
        navRow.Controls.Add(_pathLabel, 0, 0);
        navRow.Controls.Add(upBtn, 1, 0);
        shareLayout.Controls.Add(navRow, 0, 1);

        _fileList = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            MultiSelect = false,
            GridLines = true,
            BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 4, 0, 0)
        };
        _fileList.Columns.Add("文件名", 620);
        _fileList.Columns.Add("大小", 130, HorizontalAlignment.Right);
        _fileList.Columns.Add("类型", 100);
        _fileList.Resize += (_, _) => FitListViewColumns(_fileList, [130, 100]);
        _fileList.SelectedIndexChanged += (_, _) => OnFileSelect();
        _fileList.DoubleClick += async (_, _) => await OnFileDoubleClickAsync();
        shareLayout.Controls.Add(_fileList, 0, 2);

        grpShare.Controls.Add(shareLayout);
        root.Controls.Add(grpShare, 0, 1);

        // ==================== ③ 下载控制 ====================
        var grpDl = MakeCard("③ 多账号并发下载 — 自动申请加速令牌 + 1 MiB 线路测速 + 断点续传");
        var dlLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        dlLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        dlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        dlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        dlLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
        dlLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 第一行：保存目录 + 参数
        var r1 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 7, RowCount = 1, Margin = Padding.Empty };
        r1.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        r1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        r1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        r1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        r1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        r1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));
        r1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        r1.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));

        r1.Controls.Add(new Label { Text = "保存到：", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) }, 0, 0);
        _outBox = new TextBox { Text = _defaultOut, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 8, 0) };
        r1.Controls.Add(_outBox, 1, 0);
        var chooseBtn = MakeBtn("选择目录", (_, _) => ChooseOut(), height: 30);
        chooseBtn.Anchor = AnchorStyles.Left;
        chooseBtn.Margin = new Padding(0, 0, 16, 0);
        r1.Controls.Add(chooseBtn, 2, 0);
        r1.Controls.Add(new Label { Text = "每账号连接：", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) }, 3, 0);
        _connNum = new NumericUpDown { Minimum = 1, Maximum = 16, Value = 4, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 0, 14, 0) };
        r1.Controls.Add(_connNum, 4, 0);
        r1.Controls.Add(new Label { Text = "每段 MiB：", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 6, 0) }, 5, 0);
        _chunkNum = new NumericUpDown { Minimum = 1, Maximum = 64, Value = 8, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
        r1.Controls.Add(_chunkNum, 6, 0);
        dlLayout.Controls.Add(r1, 0, 0);

        // 第二行：已选文件 + 开始/停止按钮
        var r2 = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        r2.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        r2.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        r2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        r2.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _selLabel = new Label
        {
            Text = "未选择文件（请先解析分享并在列表中单击一个文件）",
            AutoSize = true,
            AutoEllipsis = true,
            Anchor = AnchorStyles.Left,
            ForeColor = Color.FromArgb(30, 64, 175)
        };
        _startBtn = MakeBtn("开始高速下载", (_, _) => StartDownload(), primary: true, minWidth: 118, height: 32);
        _startBtn.Anchor = AnchorStyles.Right;
        _startBtn.Margin = new Padding(8, 0, 8, 0);

        _stopBtn = MakeBtn("停止", (_, _) => StopDownload(), danger: true, minWidth: 80, height: 32);
        _stopBtn.Enabled = false;
        _stopBtn.Anchor = AnchorStyles.Right;
        _stopBtn.Margin = Padding.Empty;

        r2.Controls.Add(_selLabel, 0, 0);
        r2.Controls.Add(_startBtn, 1, 0);
        r2.Controls.Add(_stopBtn, 2, 0);
        dlLayout.Controls.Add(r2, 0, 1);

        // 第三行：进度条
        _progress = new ProgressBar
        {
            Dock = DockStyle.Fill,
            Maximum = 1000,
            Margin = new Padding(0, 4, 0, 2)
        };
        dlLayout.Controls.Add(_progress, 0, 2);

        // 第四行：状态文字
        _statusLabel = new Label
        {
            Text = "状态：就绪",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = Color.FromArgb(71, 85, 105)
        };
        dlLayout.Controls.Add(_statusLabel, 0, 3);

        grpDl.Controls.Add(dlLayout);
        root.Controls.Add(grpDl, 0, 2);

        // ==================== ④ 运行日志 ====================
        var grpLog = MakeCard("④ 运行日志");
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
        root.Controls.Add(grpLog, 0, 3);

        Shown += (_, _) =>
        {
            FitListViewColumns(_accList, [160, 200]);
            FitListViewColumns(_fileList, [130, 100]);
        };
    }

    private static void FitListViewColumns(ListView lv, int[] fixedTailWidths)
    {
        if (lv.Columns.Count != fixedTailWidths.Length + 1) return;
        int avail = lv.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 6;
        int fixedSum = fixedTailWidths.Sum();
        int first = Math.Max(220, avail - fixedSum);
        lv.Columns[0].Width = first;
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

    private void SetStatus(string text) => Ui(() => _statusLabel.Text = $"状态：{text}");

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
            _badgeLabel.Text = $"账号池：{okCount}/{snap.Count} 可用";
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

    private void AddLogin()
    {
        if (_edgePath == null)
        {
            MessageBox.Show(this, "未找到 Microsoft Edge，请使用“手动粘贴 Cookie”。", "提示");
            return;
        }
        if (_loginDlg != null && !_loginDlg.IsDisposed)
        {
            _loginDlg.Activate();
            return;
        }

        int port = FreePort();
        string prof = Path.Combine(_profilesDir, Guid.NewGuid().ToString("N")[..10]);
        var psi = new ProcessStartInfo
        {
            FileName = _edgePath,
            UseShellExecute = false
        };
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

        var tip = new Label
        {
            Text = "1. 在弹出的 Edge 窗口里扫码或手机号登录夸克网盘\r\n2. 进入网盘主页后，点击下方“我已登录，抓取 Cookie”\r\n3. 抓取成功后会自动关闭该专用浏览器窗口",
            Dock = DockStyle.Fill
        };
        var st = new Label
        {
            Text = "等待登录…",
            ForeColor = Color.FromArgb(37, 99, 235),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft
        };

        var btnRow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Padding = new Padding(0, 4, 0, 0)
        };
        var btnCancel = MakeBtn("取消", async (_, _) =>
        {
            await CloseLoginBrowserAsync();
            dlg.Close();
        }, minWidth: 84);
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
        }, primary: true, minWidth: 180);
        btnCap.Margin = new Padding(0, 0, 10, 0);

        btnRow.Controls.Add(btnCancel);
        btnRow.Controls.Add(btnCap);
        layout.Controls.Add(tip, 0, 0);
        layout.Controls.Add(st, 0, 1);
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
        if (proc != null)
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
        }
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
                existing.nickname = nick;
                existing.cookie = cookie;
                existing.status = "ok";
                existing.last_check = now;
                action = "已更新（同一账号自动去重）";
            }
            else
            {
                _accounts.Add(new AccountRecord
                {
                    id = Guid.NewGuid().ToString("N")[..12],
                    nickname = nick,
                    cookie = cookie,
                    status = "ok",
                    created = now,
                    last_check = now
                });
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
            Text = "手动粘贴 Cookie",
            Size = new Size(640, 280),
            StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            Font = Font,
            BackColor = Color.White,
            Padding = new Padding(14)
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
            catch (Exception ex)
            {
                MessageBox.Show(dlg, ex.Message, "Cookie 无效");
                ok.Enabled = true;
            }
        }, primary: true, minWidth: 110);
        ok.Margin = new Padding(0, 0, 10, 0);
        btnRow.Controls.Add(cancel);
        btnRow.Controls.Add(ok);
        layout.Controls.Add(btnRow, 0, 2);

        dlg.Controls.Add(layout);
        dlg.ShowDialog(this);
    }

    private async Task RefreshAccountsAsync()
    {
        List<AccountRecord> snap;
        lock (_accLock) snap = _accounts.ToList();
        if (snap.Count == 0) return;
        SetStatus("正在检查所有账号登录状态…");
        await Task.WhenAll(snap.Select(async a =>
        {
            try
            {
                string ck = await QuarkApi.RefreshSessionAsync(a.cookie);
                var (nick, ck2) = await QuarkApi.AccountInfoAsync(ck);
                lock (_accLock)
                {
                    a.cookie = ck2;
                    a.nickname = string.IsNullOrEmpty(nick) ? a.nickname : nick;
                    a.status = "ok";
                    a.last_check = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                }
                Log($"账号可用：{a.nickname}");
            }
            catch (Exception ex)
            {
                lock (_accLock)
                {
                    a.status = "expired";
                    a.last_check = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                }
                Log($"账号失效：{a.nickname} — {ex.Message}");
            }
        }));
        SaveAccounts();
        RenderAccounts();
        SetStatus("账号检查完成");
    }

    private void DeleteSelected()
    {
        if (_accList.SelectedItems.Count == 0) return;
        var ids = _accList.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag?.ToString() ?? "").ToHashSet();
        if (MessageBox.Show(this, $"从账号池移除选中的 {ids.Count} 个账号？", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes)
            return;
        lock (_accLock) _accounts.RemoveAll(a => ids.Contains(a.id));
        SaveAccounts();
        RenderAccounts();
        Log("已移除选中账号");
    }

    private AccountRecord? PickAccount()
    {
        lock (_accLock)
            return _accounts.FirstOrDefault(a => a.status == "ok") ?? _accounts.FirstOrDefault();
    }

    private async Task ParseShareAsync()
    {
        string url = _urlBox.Text.Trim();
        if (string.IsNullOrEmpty(url)) { MessageBox.Show(this, "请先粘贴夸克分享链接"); return; }
        var acc = PickAccount();
        if (acc == null) { MessageBox.Show(this, "请先在账号池里添加一个账号"); return; }
        string pwdId, passcode;
        try { (pwdId, passcode) = QuarkApi.ParseShareUrl(url, _pwdBox.Text); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "链接无效"); return; }

        SetStatus("正在解析分享…");
        try
        {
            string ck = await QuarkApi.RefreshSessionAsync(acc.cookie);
            var (stoken, ck2) = await QuarkApi.ShareTokenAsync(ck, pwdId, passcode);
            var (files, ck3) = await QuarkApi.ShareDetailAsync(ck2, pwdId, stoken, "0");
            lock (_accLock) { acc.cookie = ck3; acc.status = "ok"; }
            SaveAccounts();
            _sharePwdId = pwdId;
            _sharePasscode = passcode;
            _shareStoken = stoken;
            _sharePdirFid = "0";
            _dirStack.Clear();
            _dirStack.Add(("0", "根目录"));
            ShowFiles(files, "根目录");
            Log($"分享解析成功，根目录 {files.Count} 项");
        }
        catch (Exception ex)
        {
            Log($"分享解析失败：{ex.Message}");
            MessageBox.Show(this, ex.Message, "解析失败");
        }
        finally { SetStatus("就绪"); }
    }

    private void ShowFiles(List<ShareFileItem> files, string label)
    {
        Ui(() =>
        {
            _currentFiles = files;
            _fileList.Items.Clear();
            _selLabel.Text = "未选择文件（单击选中文件，双击进入文件夹）";
            foreach (var f in files)
            {
                var item = new ListViewItem((f.IsDir ? "📁 " : "📄 ") + f.FileName) { Tag = f };
                item.SubItems.Add(f.IsDir ? "-" : DownloadEngine.HumanSize(f.Size));
                item.SubItems.Add(f.IsDir ? "文件夹" : "文件");
                _fileList.Items.Add(item);
            }
            _pathLabel.Text = $"当前路径：{label}";
        });
    }

    private void OnFileSelect()
    {
        if (_fileList.SelectedItems.Count == 0) return;
        if (_fileList.SelectedItems[0].Tag is not ShareFileItem f) return;
        _selLabel.Text = f.IsDir
            ? $"已选文件夹：📁 {f.FileName}（双击进入）"
            : $"已选文件：📄 {f.FileName}  ({DownloadEngine.HumanSize(f.Size)})";
    }

    private async Task OnFileDoubleClickAsync()
    {
        if (_fileList.SelectedItems.Count == 0) return;
        if (_fileList.SelectedItems[0].Tag is not ShareFileItem f || !f.IsDir) return;
        if (_sharePwdId == null || _shareStoken == null) return;
        var acc = PickAccount();
        if (acc == null) return;
        SetStatus("读取文件夹…");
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
        finally { SetStatus("就绪"); }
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

    private void StartDownload()
    {
        if (_dlCts != null) { MessageBox.Show(this, "已有下载任务正在运行"); return; }
        if (_sharePwdId == null) { MessageBox.Show(this, "请先解析分享链接"); return; }
        if (_fileList.SelectedItems.Count == 0 || _fileList.SelectedItems[0].Tag is not ShareFileItem f || f.IsDir)
        {
            MessageBox.Show(this, "请选择一个具体文件");
            return;
        }
        List<AccountRecord> accounts;
        lock (_accLock) accounts = _accounts.Where(a => !string.IsNullOrEmpty(a.cookie)).ToList();
        if (accounts.Count == 0) { MessageBox.Show(this, "请先添加账号"); return; }

        string outDir = string.IsNullOrWhiteSpace(_outBox.Text) ? _defaultOut : _outBox.Text.Trim();
        Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, SanitizeName(f.FileName));
        if (File.Exists(outPath))
        {
            if (MessageBox.Show(this, $"{outPath}\n已存在，继续会续传/覆盖，是否继续？", "确认", MessageBoxButtons.YesNo) != DialogResult.Yes)
                return;
        }

        int per = (int)_connNum.Value;
        double chunkMb = (double)_chunkNum.Value;
        string pwdId = _sharePwdId, passcode = _sharePasscode, pdirFid = _sharePdirFid;
        string fid = f.Fid;
        long fileSize = f.Size;

        _dlCts = new CancellationTokenSource();
        var ct = _dlCts.Token;
        _startBtn.Enabled = false;
        _stopBtn.Enabled = true;
        _progress.Value = 0;
        SetStatus("正在为各账号申请加速令牌并取直链…");

        _ = Task.Run(async () =>
        {
            try
            {
                var uniq = new Dictionary<string, AccountRecord>();
                foreach (var a in accounts)
                {
                    string key = QuarkApi.CookieUid(a.cookie);
                    if (string.IsNullOrEmpty(key)) key = a.cookie;
                    if (!uniq.TryGetValue(key, out var prev) || a.cookie.Length > prev.cookie.Length)
                        uniq[key] = a;
                }
                var uniqueAccs = uniq.Values.ToList();
                Log($"参与下载的独立账号：{uniqueAccs.Count} 个");

                var lanes = new List<DownloadLane>();
                var laneLock = new object();
                await Task.WhenAll(uniqueAccs.Select(async acc =>
                {
                    try
                    {
                        string ck = await QuarkApi.RefreshSessionAsync(acc.cookie, ct);
                        var (stoken, ck2) = await QuarkApi.ShareTokenAsync(ck, pwdId, passcode, ct);
                        var (files, ck3) = await QuarkApi.ShareDetailAsync(ck2, pwdId, stoken, pdirFid, ct);
                        var target = files.FirstOrDefault(x => x.Fid == fid)
                                     ?? throw new Exception("分享列表里找不到该文件");
                        var (link, ck4) = await QuarkApi.ShareDownloadLinkAsync(ck3, pwdId, stoken, fid, target.ShareFidToken, ct);
                        if (fileSize > 0 && link.Size > 0 && link.Size != fileSize)
                            throw new Exception($"直链大小不一致：{link.Size} != {fileSize}");
                        var lane = new DownloadLane
                        {
                            Name = string.IsNullOrEmpty(acc.nickname) ? acc.id : acc.nickname,
                            Url = link.Url,
                            Cookie = ck4,
                            Ua = QuarkApi.ClientUa,
                            Referer = "https://pan.quark.cn/"
                        };
                        lock (laneLock) lanes.Add(lane);
                        lock (_accLock)
                        {
                            acc.cookie = ck4;
                            acc.status = "ok";
                            acc.last_check = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        }
                        Log($"直链 OK：{lane.Name}");
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        Log($"直链失败：{acc.nickname} — {ex.Message}");
                    }
                }));
                SaveAccounts();
                RenderAccounts();

                if (lanes.Count == 0)
                {
                    Log("没有可用线路，下载未启动");
                    FinishDownload(false);
                    return;
                }

                if (lanes.Count > 1)
                {
                    Log("对各线路做 1 MiB 测速…");
                    var scored = await Task.WhenAll(lanes.Select(async l =>
                    {
                        var (code, sz, spd) = await DownloadEngine.MeasureLaneAsync(l, ct);
                        Log($"线路测速：{l.Name}  {spd / 1024:F0} KiB/s  (HTTP {code})");
                        return (lane: l, code, sz, spd);
                    }));
                    var good = scored.Where(x => x.code == "206" && x.sz > 0).ToList();
                    if (good.Count > 0)
                    {
                        double top = good.Max(x => x.spd);
                        var kept = good.Where(x => x.spd >= 50 * 1024).Select(x => x.lane).ToList();
                        if (kept.Count == 0) kept = good.Where(x => x.spd >= top * 0.5).Select(x => x.lane).ToList();
                        if (kept.Count == 0) kept = [good.OrderByDescending(x => x.spd).First().lane];
                        int dropped = lanes.Count - kept.Count;
                        if (dropped > 0)
                            Log($"跳过 {dropped} 条慢线路（阈值 50 KiB/s，最快 {top / 1024:F0} KiB/s）");
                        lanes = kept;
                    }
                }

                int totalConn = Math.Max(1, per * lanes.Count);
                SetStatus($"下载中（{lanes.Count} 个账号，{totalConn} 并发）");
                await DownloadEngine.RunAsync(
                    lanes, outPath, totalConn, chunkMb,
                    Log,
                    (pct, spd) => Ui(() =>
                    {
                        _progress.Value = Math.Clamp((int)(pct * 10), 0, 1000);
                        _statusLabel.Text = $"状态：下载中  {pct:F1}%  {spd}";
                    }),
                    ct);

                FinishDownload(true);
            }
            catch (OperationCanceledException)
            {
                Log("下载已停止（已完成分片已保留，下次开始自动续传）");
                FinishDownload(false);
            }
            catch (Exception ex)
            {
                Log($"下载失败：{ex.Message}");
                FinishDownload(false);
            }
        });
    }

    private void FinishDownload(bool ok)
    {
        Ui(() =>
        {
            _dlCts?.Dispose();
            _dlCts = null;
            _startBtn.Enabled = true;
            _stopBtn.Enabled = false;
            if (ok) _progress.Value = 1000;
            _statusLabel.Text = ok ? "状态：下载完成" : "状态：已停止/失败";
        });
    }

    private void StopDownload()
    {
        if (_dlCts == null) return;
        Log("正在停止下载（立即终止所有 curl 子进程）…");
        _dlCts.Cancel();
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_dlCts != null)
        {
            if (MessageBox.Show(this, "下载还没完成，确定退出？", "提示", MessageBoxButtons.YesNo) != DialogResult.Yes)
            {
                e.Cancel = true;
                return;
            }
            _dlCts.Cancel();
        }
        _ = CloseLoginBrowserAsync();
    }
}
