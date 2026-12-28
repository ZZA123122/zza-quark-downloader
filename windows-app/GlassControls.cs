using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace QuarkPoolDownloader;

/// <summary>
/// Win11 浅色云母/柔和圆角窗口样式辅助（Material You / YunX 极简清爽风）
/// </summary>
public static class Win11Mica
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void ApplyLightMica(Form form)
    {
        try
        {
            IntPtr hwnd = form.Handle;
            int dark = 0; // 浅色标题栏
            DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
            int corner = 2; // DWMWCP_ROUND Win11 原生圆角
            DwmSetWindowAttribute(hwnd, 33, ref corner, sizeof(int));
            int backdrop = 2; // Mica 浅色微磨砂云母
            DwmSetWindowAttribute(hwnd, 38, ref backdrop, sizeof(int));
            int captionColor = 0x00FCFAF8; // #F8FAFC (COLORREF = 0x00BBGGRR)
            DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
        }
        catch { }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT FileOp);

    public static bool MoveToRecycleBin(string path)
    {
        try
        {
            var op = new SHFILEOPSTRUCT
            {
                wFunc = 0x0003, // FO_DELETE
                pFrom = path + "\0\0",
                fFlags = 0x0040 | 0x0010 | 0x0004 // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
            };
            return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
        }
        catch { return false; }
    }

    public static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Max(2f, Math.Min(radius * 2f, Math.Min(r.Width, r.Height)));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void DrawVectorIcon(Graphics g, string icon, RectangleF r, Color color, float stroke = 1.7f)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(color, stroke) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        using var brush = new SolidBrush(color);
        float cx = r.X + r.Width / 2f;
        float cy = r.Y + r.Height / 2f;
        float s = Math.Min(r.Width, r.Height);

        switch (icon)
        {
            case "link":
            {
                float w = s * 0.42f, h = s * 0.30f;
                using var p1 = RoundedRect(new RectangleF(cx - w - s * 0.04f, cy - h / 2f, w, h), h / 2f);
                using var p2 = RoundedRect(new RectangleF(cx + s * 0.04f, cy - h / 2f, w, h), h / 2f);
                g.DrawPath(pen, p1);
                g.DrawPath(pen, p2);
                g.DrawLine(pen, cx - s * 0.16f, cy, cx + s * 0.16f, cy);
                break;
            }
            case "cloud":
            {
                // 柔和云朵填充/描边图标（与截图“网盘”一致）
                using var gp = new GraphicsPath();
                gp.AddArc(cx - s * 0.42f, cy - s * 0.04f, s * 0.36f, s * 0.36f, 90, 180);
                gp.AddArc(cx - s * 0.24f, cy - s * 0.32f, s * 0.48f, s * 0.48f, 185, 170);
                gp.AddArc(cx + s * 0.10f, cy - s * 0.04f, s * 0.32f, s * 0.36f, 270, 180);
                gp.CloseFigure();
                g.FillPath(brush, gp);
                break;
            }
            case "download":
            {
                g.DrawLine(pen, cx, cy - s * 0.34f, cx, cy + s * 0.14f);
                g.DrawLine(pen, cx - s * 0.20f, cy - s * 0.04f, cx, cy + s * 0.16f);
                g.DrawLine(pen, cx + s * 0.20f, cy - s * 0.04f, cx, cy + s * 0.16f);
                g.DrawLine(pen, cx - s * 0.28f, cy + s * 0.32f, cx + s * 0.28f, cy + s * 0.32f);
                break;
            }
            case "settings":
            {
                float rOut = s * 0.32f, rIn = s * 0.15f;
                g.DrawEllipse(pen, cx - rIn, cy - rIn, rIn * 2, rIn * 2);
                g.DrawEllipse(pen, cx - rOut * 0.86f, cy - rOut * 0.86f, rOut * 1.72f, rOut * 1.72f);
                for (int i = 0; i < 6; i++)
                {
                    double a = i * Math.PI / 3.0;
                    float x1 = cx + (float)(Math.Cos(a) * rOut * 0.84f);
                    float y1 = cy + (float)(Math.Sin(a) * rOut * 0.84f);
                    float x2 = cx + (float)(Math.Cos(a) * (rOut + s * 0.10f));
                    float y2 = cy + (float)(Math.Sin(a) * (rOut + s * 0.10f));
                    g.DrawLine(pen, x1, y1, x2, y2);
                }
                break;
            }
            case "folder":
            {
                float x = cx - s * 0.38f, y = cy - s * 0.28f, w = s * 0.76f, h = s * 0.58f;
                using var gp = new GraphicsPath();
                gp.AddLine(x, y + h, x, y);
                gp.AddLine(x, y, x + w * 0.38f, y);
                gp.AddLine(x + w * 0.38f, y, x + w * 0.48f, y + h * 0.20f);
                gp.AddLine(x + w * 0.48f, y + h * 0.20f, x + w, y + h * 0.20f);
                gp.AddLine(x + w, y + h * 0.20f, x + w, y + h);
                gp.CloseFigure();
                g.DrawPath(pen, gp);
                break;
            }
            case "file":
            {
                float x = cx - s * 0.30f, y = cy - s * 0.36f, w = s * 0.60f, h = s * 0.72f;
                float fold = s * 0.20f;
                using var gp = new GraphicsPath();
                gp.AddLine(x, y + h, x, y);
                gp.AddLine(x, y, x + w - fold, y);
                gp.AddLine(x + w - fold, y, x + w, y + fold);
                gp.AddLine(x + w, y + fold, x + w, y + h);
                gp.CloseFigure();
                g.DrawPath(pen, gp);
                g.DrawLine(pen, x + w - fold, y, x + w - fold, y + fold);
                g.DrawLine(pen, x + w - fold, y + fold, x + w, y + fold);
                break;
            }
            case "back":
            {
                g.DrawLine(pen, cx + s * 0.32f, cy, cx - s * 0.30f, cy);
                g.DrawLine(pen, cx - s * 0.04f, cy - s * 0.26f, cx - s * 0.32f, cy);
                g.DrawLine(pen, cx - s * 0.04f, cy + s * 0.26f, cx - s * 0.32f, cy);
                break;
            }
            case "refresh":
            {
                var arcR = new RectangleF(cx - s * 0.32f, cy - s * 0.32f, s * 0.64f, s * 0.64f);
                g.DrawArc(pen, arcR, -55, 295);
                g.DrawLine(pen, cx + s * 0.22f, cy - s * 0.34f, cx + s * 0.34f, cy - s * 0.14f);
                g.DrawLine(pen, cx + s * 0.10f, cy - s * 0.16f, cx + s * 0.34f, cy - s * 0.14f);
                break;
            }
            case "user":
            {
                float hr = s * 0.19f;
                g.DrawEllipse(pen, cx - hr, cy - s * 0.32f, hr * 2, hr * 2);
                g.DrawArc(pen, cx - s * 0.34f, cy + s * 0.04f, s * 0.68f, s * 0.46f, 195, 150);
                break;
            }
            case "chevron":
            {
                g.DrawLine(pen, cx - s * 0.14f, cy - s * 0.26f, cx + s * 0.16f, cy);
                g.DrawLine(pen, cx + s * 0.16f, cy, cx - s * 0.14f, cy + s * 0.26f);
                break;
            }
            case "dots":
            {
                float dr = 2.6f;
                g.FillEllipse(brush, cx - dr / 2f, cy - s * 0.28f, dr, dr);
                g.FillEllipse(brush, cx - dr / 2f, cy - dr / 2f, dr, dr);
                g.FillEllipse(brush, cx - dr / 2f, cy + s * 0.22f, dr, dr);
                break;
            }
            case "check":
            {
                g.DrawLine(pen, cx - s * 0.28f, cy + s * 0.02f, cx - s * 0.06f, cy + s * 0.24f);
                g.DrawLine(pen, cx - s * 0.06f, cy + s * 0.24f, cx + s * 0.30f, cy - s * 0.22f);
                break;
            }
            case "folderOpen":
            {
                DrawVectorIcon(g, "folder", r, color, stroke);
                g.DrawLine(pen, cx, cy - s * 0.02f, cx, cy + s * 0.18f);
                g.DrawLine(pen, cx - s * 0.10f, cy + s * 0.08f, cx + s * 0.10f, cy + s * 0.08f);
                break;
            }
            case "video":
            {
                var vr = new RectangleF(cx - s * 0.36f, cy - s * 0.28f, s * 0.72f, s * 0.56f);
                using var vp = RoundedRect(vr, s * 0.12f);
                g.DrawPath(pen, vp);
                PointF[] tri =
                [
                    new(cx - s * 0.10f, cy - s * 0.14f),
                    new(cx - s * 0.10f, cy + s * 0.14f),
                    new(cx + s * 0.16f, cy)
                ];
                g.FillPolygon(brush, tri);
                break;
            }
            case "image":
            {
                var ir = new RectangleF(cx - s * 0.34f, cy - s * 0.28f, s * 0.68f, s * 0.56f);
                using var ip = RoundedRect(ir, s * 0.10f);
                g.DrawPath(pen, ip);
                g.FillEllipse(brush, cx - s * 0.18f, cy - s * 0.16f, s * 0.12f, s * 0.12f);
                g.DrawLine(pen, cx - s * 0.24f, cy + s * 0.20f, cx - s * 0.04f, cy + s * 0.02f);
                g.DrawLine(pen, cx - s * 0.04f, cy + s * 0.02f, cx + s * 0.10f, cy + s * 0.12f);
                g.DrawLine(pen, cx + s * 0.10f, cy + s * 0.12f, cx + s * 0.24f, cy - s * 0.04f);
                break;
            }
            case "audio":
            {
                g.DrawLine(pen, cx - s * 0.10f, cy + s * 0.18f, cx - s * 0.10f, cy - s * 0.24f);
                g.DrawLine(pen, cx - s * 0.10f, cy - s * 0.24f, cx + s * 0.24f, cy - s * 0.32f);
                g.DrawLine(pen, cx + s * 0.24f, cy - s * 0.32f, cx + s * 0.24f, cy + s * 0.10f);
                g.FillEllipse(brush, cx - s * 0.28f, cy + s * 0.10f, s * 0.20f, s * 0.16f);
                g.FillEllipse(brush, cx + s * 0.06f, cy + s * 0.02f, s * 0.20f, s * 0.16f);
                break;
            }
            case "archive":
            {
                var ar = new RectangleF(cx - s * 0.32f, cy - s * 0.32f, s * 0.64f, s * 0.64f);
                using var ap = RoundedRect(ar, s * 0.10f);
                g.DrawPath(pen, ap);
                g.DrawLine(pen, cx, cy - s * 0.30f, cx, cy + s * 0.30f);
                g.DrawLine(pen, cx - s * 0.12f, cy - s * 0.12f, cx + s * 0.12f, cy - s * 0.12f);
                g.DrawLine(pen, cx - s * 0.12f, cy + s * 0.06f, cx + s * 0.12f, cy + s * 0.06f);
                break;
            }
        }
    }
}

/// <summary>
/// 左侧 Material You 导航栏单项（激活时柔和雾蓝椭圆胶囊 + 下方文字）
/// </summary>
public class NavRailItem : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string IconName { get; set; } = "link";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string LabelText { get; set; } = "";

    private bool _active;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsActive
    {
        get => _active;
        set { _active = value; Invalidate(); }
    }

    private int _badge;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int BadgeCount
    {
        get => _badge;
        set { if (_badge != value) { _badge = value; Invalidate(); } }
    }

    private bool _hover;

    public NavRailItem(string iconName, string label)
    {
        IconName = iconName;
        LabelText = label;
        Size = new Size(72, 60);
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var pillRect = new RectangleF((Width - 52) / 2f, 4, 52, 30);
        if (_active)
        {
            using var path = Win11Mica.RoundedRect(pillRect, 15);
            using var b = new SolidBrush(Color.FromArgb(215, 226, 249)); // #D7E2F9 柔和雾蓝
            g.FillPath(b, path);
        }
        else if (_hover)
        {
            using var path = Win11Mica.RoundedRect(pillRect, 15);
            using var b = new SolidBrush(Color.FromArgb(236, 240, 248));
            g.FillPath(b, path);
        }

        Color iconColor = _active ? Color.FromArgb(30, 41, 59) : Color.FromArgb(71, 85, 105);
        Win11Mica.DrawVectorIcon(g, IconName, new RectangleF((Width - 20) / 2f, 9, 20, 20), iconColor, 1.8f);

        if (_badge > 0)
        {
            string btxt = _badge > 99 ? "99+" : _badge.ToString();
            var br = new RectangleF(pillRect.Right - 14, pillRect.Top - 2, 18, 16);
            using var bp = Win11Mica.RoundedRect(br, 8);
            using var bb = new SolidBrush(Color.FromArgb(220, 38, 38));
            g.FillPath(bb, bp);
            using var bf = new Font("Microsoft YaHei UI", 7.2f, FontStyle.Bold);
            TextRenderer.DrawText(g, btxt, bf, Rectangle.Round(br), Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        var textRect = new Rectangle(0, 36, Width, 20);
        using var lblFont = new Font("Microsoft YaHei UI", 8.5f, _active ? FontStyle.Bold : FontStyle.Regular);
        Color textColor = _active ? Color.FromArgb(15, 23, 42) : Color.FromArgb(100, 116, 139);
        TextRenderer.DrawText(g, LabelText, lblFont, textRect, textColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>
/// 柔和圆角卡片面板（浅色磨砂云白 #F2F4F8）
/// </summary>
public class SoftCard : Panel
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = Color.FromArgb(243, 245, 249);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BorderColor { get; set; } = Color.Transparent;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CornerRadius { get; set; } = 14;

    public SoftCard()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Padding = new Padding(16, 12, 16, 12);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (rect.Width <= 4 || rect.Height <= 4) return;
        using var path = Win11Mica.RoundedRect(rect, CornerRadius);
        using (var b = new SolidBrush(FillColor))
            g.FillPath(b, path);
        if (BorderColor != Color.Transparent && BorderColor.A > 0)
        {
            using var p = new Pen(BorderColor, 1.1f);
            g.DrawPath(p, path);
        }
    }
}

/// <summary>
/// Material You 极简胶囊按钮（primary / tonal / ghost / danger / icon）
/// </summary>
public class PillButton : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ButtonStyle { get; set; } = "tonal";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string IconName { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int CornerRadius { get; set; } = 10;

    private bool _hover;

    public PillButton(string text, string style = "tonal", string iconName = "")
    {
        Text = text;
        ButtonStyle = style;
        IconName = iconName;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Font = new Font("Microsoft YaHei UI", 9.0f, style is "primary" or "success" ? FontStyle.Bold : FontStyle.Regular);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(1, 1, Width - 2.5f, Height - 2.5f);
        if (rect.Width <= 2 || rect.Height <= 2) return;

        Color bg, fg, border = Color.Transparent;
        if (!Enabled)
        {
            bg = Color.FromArgb(238, 241, 246);
            fg = Color.FromArgb(148, 163, 184);
        }
        else if (ButtonStyle == "primary")
        {
            bg = _hover ? Color.FromArgb(46, 91, 214) : Color.FromArgb(59, 103, 232);
            fg = Color.White;
        }
        else if (ButtonStyle == "success")
        {
            bg = _hover ? Color.FromArgb(13, 148, 100) : Color.FromArgb(16, 163, 112);
            fg = Color.White;
        }
        else if (ButtonStyle == "danger")
        {
            bg = _hover ? Color.FromArgb(254, 226, 226) : Color.FromArgb(254, 242, 242);
            fg = Color.FromArgb(185, 28, 28);
            border = Color.FromArgb(252, 165, 165);
        }
        else if (ButtonStyle == "icon")
        {
            bg = _hover ? Color.FromArgb(234, 238, 246) : Color.Transparent;
            fg = Color.FromArgb(30, 41, 59);
        }
        else if (ButtonStyle == "ghost")
        {
            bg = _hover ? Color.FromArgb(234, 238, 246) : Color.FromArgb(245, 247, 251);
            fg = Color.FromArgb(51, 65, 85);
            border = Color.FromArgb(226, 232, 240);
        }
        else // tonal (柔和浅雾蓝)
        {
            bg = _hover ? Color.FromArgb(207, 220, 248) : Color.FromArgb(224, 233, 250);
            fg = Color.FromArgb(30, 58, 138);
        }

        using var path = Win11Mica.RoundedRect(rect, ButtonStyle == "icon" ? rect.Height / 2f : CornerRadius);
        if (bg.A > 0)
        {
            using var b = new SolidBrush(bg);
            g.FillPath(b, path);
        }
        if (border.A > 0)
        {
            using var p = new Pen(border, 1f);
            g.DrawPath(p, path);
        }

        if (!string.IsNullOrEmpty(IconName) && string.IsNullOrEmpty(Text))
        {
            Win11Mica.DrawVectorIcon(g, IconName, new RectangleF((Width - 18) / 2f, (Height - 18) / 2f, 18, 18), fg, 1.75f);
        }
        else
        {
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(rect), fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}

/// <summary>
/// 极简圆角进度条（#DCE6FA 轨道 + #3B67E8 指示条）
/// </summary>
public class SoftProgressBar : Control
{
    private double _progress;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double Progress
    {
        get => _progress;
        set { _progress = Math.Clamp(value, 0, 100); Invalidate(); }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = Color.FromArgb(59, 103, 232);

    public SoftProgressBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Height = 8;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new RectangleF(0, 1, Width - 1, Height - 2);
        if (rect.Width <= 4 || rect.Height <= 2) return;
        float r = rect.Height / 2f;
        using var track = Win11Mica.RoundedRect(rect, r);
        using (var tb = new SolidBrush(Color.FromArgb(222, 230, 245)))
            g.FillPath(tb, track);
        float fw = (float)(rect.Width * (_progress / 100.0));
        if (fw > 2)
        {
            var fr = new RectangleF(rect.X, rect.Y, Math.Max(fw, rect.Height), rect.Height);
            using var fp = Win11Mica.RoundedRect(fr, r);
            using var fb = new SolidBrush(FillColor);
            g.FillPath(fb, fp);
        }
    }
}

/// <summary>
/// Material You 列表项行卡片（复刻截图中的云白圆角大行卡片：左侧圆底图标 + 两行文字 + 右侧操作/箭头）
/// </summary>
public class MaterialRowCard : Control
{
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string TitleText { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SubText { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string RightBadgeText { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color RightBadgeColor { get; set; } = Color.FromArgb(71, 85, 105);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string IconName { get; set; } = "file";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color IconCircleBg { get; set; } = Color.FromArgb(230, 233, 240);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color IconColor { get; set; } = Color.FromArgb(51, 65, 85);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowCheckBox { get; set; } = false;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowChevron { get; set; } = false;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ActionButtonText { get; set; } = "";

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool ShowProgress { get; set; } = false;

    private double _progress;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double ProgressValue
    {
        get => _progress;
        set { _progress = Math.Clamp(value, 0, 100); Invalidate(); }
    }

    private bool _checked;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsChecked
    {
        get => _checked;
        set { if (_checked != value) { _checked = value; Invalidate(); CheckedChanged?.Invoke(this, EventArgs.Empty); } }
    }

    public event EventHandler? CheckedChanged;
    public event EventHandler? RowPrimaryClick;
    public event EventHandler? ActionClick;

    private bool _hover;
    private bool _hoverAction;
    private Rectangle _checkRect;
    private Rectangle _actionRect;

    public MaterialRowCard()
    {
        Height = 64;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Margin = new Padding(0, 0, 0, 8);
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _hoverAction = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        bool ha = !string.IsNullOrEmpty(ActionButtonText) && _actionRect.Contains(e.Location);
        if (ha != _hoverAction) { _hoverAction = ha; Invalidate(); }
        base.OnMouseMove(e);
    }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) { base.OnMouseClick(e); return; }
        if (ShowCheckBox && _checkRect.Contains(e.Location))
        {
            IsChecked = !IsChecked;
            return;
        }
        if (!string.IsNullOrEmpty(ActionButtonText) && _actionRect.Contains(e.Location))
        {
            ActionClick?.Invoke(this, EventArgs.Empty);
            return;
        }
        RowPrimaryClick?.Invoke(this, EventArgs.Empty);
        base.OnMouseClick(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var cardRect = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        Color fill = _checked
            ? Color.FromArgb(228, 237, 253)
            : (_hover ? Color.FromArgb(233, 237, 244) : Color.FromArgb(243, 245, 249));
        Color border = _checked ? Color.FromArgb(147, 180, 248) : Color.Transparent;

        using (var path = Win11Mica.RoundedRect(cardRect, 14))
        {
            using var fb = new SolidBrush(fill);
            g.FillPath(fb, path);
            if (border.A > 0)
            {
                using var bp = new Pen(border, 1.2f);
                g.DrawPath(bp, path);
            }
        }

        int x = 14;
        if (ShowCheckBox)
        {
            int csz = 18;
            int cy = (Height - csz) / 2;
            _checkRect = new Rectangle(x - 6, cy - 8, csz + 12, csz + 16);
            var cbRect = new RectangleF(x, cy, csz, csz);
            using var cp = Win11Mica.RoundedRect(cbRect, 5);
            if (_checked)
            {
                using var cbFill = new SolidBrush(Color.FromArgb(59, 103, 232));
                g.FillPath(cbFill, cp);
                Win11Mica.DrawVectorIcon(g, "check", new RectangleF(x + 2, cy + 2, csz - 4, csz - 4), Color.White, 2.0f);
            }
            else
            {
                using var cbPen = new Pen(Color.FromArgb(148, 163, 184), 1.5f);
                g.DrawPath(cbPen, cp);
            }
            x += csz + 12;
        }

        // 左侧柔和圆形图标底
        int circleSz = 40;
        int circleY = (Height - circleSz) / 2;
        using (var cb = new SolidBrush(IconCircleBg))
            g.FillEllipse(cb, x, circleY, circleSz, circleSz);
        Win11Mica.DrawVectorIcon(g, IconName, new RectangleF(x + 10, circleY + 10, 20, 20), IconColor, 1.7f);
        x += circleSz + 14;

        // 右侧预留宽度
        int rightEdge = Width - 16;
        if (ShowChevron)
        {
            Win11Mica.DrawVectorIcon(g, "chevron", new RectangleF(rightEdge - 18, (Height - 16) / 2f, 16, 16), Color.FromArgb(100, 116, 139), 1.7f);
            rightEdge -= 26;
        }
        if (!string.IsNullOrEmpty(ActionButtonText))
        {
            using var af = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);
            var asz = TextRenderer.MeasureText(ActionButtonText, af);
            int aw = Math.Max(58, asz.Width + 20);
            int ah = 28;
            _actionRect = new Rectangle(rightEdge - aw, (Height - ah) / 2, aw, ah);
            using var ap = Win11Mica.RoundedRect(_actionRect, 9);
            using var ab = new SolidBrush(_hoverAction ? Color.FromArgb(207, 220, 248) : Color.FromArgb(228, 234, 245));
            g.FillPath(ab, ap);
            TextRenderer.DrawText(g, ActionButtonText, af, _actionRect, Color.FromArgb(30, 58, 138),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            rightEdge -= aw + 10;
        }
        else
        {
            _actionRect = Rectangle.Empty;
        }

        if (!string.IsNullOrEmpty(RightBadgeText))
        {
            using var bf = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold);
            var bsz = TextRenderer.MeasureText(RightBadgeText, bf);
            int bw = bsz.Width + 10;
            var br = new Rectangle(rightEdge - bw, (Height - 22) / 2, bw, 22);
            TextRenderer.DrawText(g, RightBadgeText, bf, br, RightBadgeColor,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            rightEdge -= bw + 8;
        }

        int textW = Math.Max(80, rightEdge - x);
        using var fTitle = new Font("Microsoft YaHei UI", 10.0f, FontStyle.Regular);
        using var fSub = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Regular);

        if (ShowProgress)
        {
            TextRenderer.DrawText(g, TitleText, fTitle, new Rectangle(x, 9, textW, 22), Color.FromArgb(15, 23, 42),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, SubText, fSub, new Rectangle(x, 31, textW, 18), Color.FromArgb(100, 116, 139),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            var pr = new RectangleF(x, Height - 13, textW, 5);
            using var track = Win11Mica.RoundedRect(pr, 2.5f);
            using (var tb = new SolidBrush(Color.FromArgb(218, 226, 240)))
                g.FillPath(tb, track);
            float fw = (float)(pr.Width * (_progress / 100.0));
            if (fw > 2)
            {
                var fr = new RectangleF(pr.X, pr.Y, Math.Max(fw, 5), pr.Height);
                using var fp = Win11Mica.RoundedRect(fr, 2.5f);
                using var fb = new SolidBrush(Color.FromArgb(59, 103, 232));
                g.FillPath(fb, fp);
            }
        }
        else
        {
            TextRenderer.DrawText(g, TitleText, fTitle, new Rectangle(x, 11, textW, 22), Color.FromArgb(15, 23, 42),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, SubText, fSub, new Rectangle(x, 34, textW, 19), Color.FromArgb(100, 116, 139),
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
