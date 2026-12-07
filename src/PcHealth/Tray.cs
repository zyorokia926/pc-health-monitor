using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using PcHealth.Core;
using Forms = System.Windows.Forms;

namespace PcHealth;

/// <summary>Notification-area icon: live score in the icon, menu, and alert toasts.</summary>
public sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _widgetItem;
    private IntPtr _lastHicon;
    private int _lastScore = -1;
    private Level _lastLevel;
    private DateTime _lastText;

    public Tray()
    {
        var menu = new Forms.ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false, Font = new Font("Yu Gothic UI", 10f) };
        menu.Items.Add("PC健康モニターを開く", null, (_, _) => App.Current.ShowMain());
        _widgetItem = new Forms.ToolStripMenuItem("デスクトップ ウィジェット", null, (_, _) => App.Current.ShowWidget(!App.Current.WidgetVisible));
        menu.Items.Add(_widgetItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("LAN の機器を今すぐ調べる", null, async (_, _) => await App.Hub.ScanLan());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("終了", null, (_, _) => App.Current.ExitApp());
        menu.Opening += (_, _) => _widgetItem.Checked = App.Current.WidgetVisible;
        foreach (Forms.ToolStripItem i in menu.Items) i.ForeColor = Color.FromArgb(0xE6, 0xED, 0xF3);

        _icon = new Forms.NotifyIcon { Text = "PC健康モニター", ContextMenuStrip = menu, Visible = true };
        SetIcon(100, Level.Ok, true);
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) App.Current.ShowMain(); };
        _icon.BalloonTipClicked += (_, _) => App.Current.ShowMain();
        App.Hub.Tick += OnTick;
    }

    private void OnTick()
    {
        var v = App.Hub.Verdict;
        var s = App.Hub.Last;
        if (v.Score != _lastScore || v.Level != _lastLevel) SetIcon(v.Score, v.Level, false);
        if (s != null && DateTime.Now - _lastText > TimeSpan.FromSeconds(2))
        {
            _lastText = DateTime.Now;
            string text = $"PC健康 {v.Score} {v.Label}\nCPU {s.Cpu:0}%  メモリ {s.MemPercent:0}%\nGPU {s.Gpu?.Util ?? 0:0}%  ↓{Fmt.Rate(s.NetDown)}";
            _icon.Text = text.Length > 127 ? text[..127] : text;
        }
    }

    private void SetIcon(int score, Level level, bool initial)
    {
        _lastScore = score;
        _lastLevel = level;
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            var c = Controls.Ui.LevelColor(level);
            var col = Color.FromArgb(c.R, c.G, c.B);
            using var bg = new LinearGradientBrush(new Rectangle(0, 0, 32, 32), Color.FromArgb(0x1B, 0x1F, 0x3B), Color.FromArgb(0x0A, 0x0E, 0x16), 45f);
            g.FillEllipse(bg, 1, 1, 30, 30);
            using var pen = new Pen(col, 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            using var track = new Pen(Color.FromArgb(0x2A, 0x33, 0x45), 3.2f);
            g.DrawArc(track, 2.5f, 2.5f, 27, 27, 135, 270);
            g.DrawArc(pen, 2.5f, 2.5f, 27, 27, 135, Math.Max(4, 270f * score / 100));
            string t = initial ? "…" : score.ToString();
            using var font = new Font("Segoe UI", t.Length >= 3 ? 9f : 11.5f, FontStyle.Bold, GraphicsUnit.Point);
            var size = g.MeasureString(t, font);
            g.DrawString(t, font, Brushes.White, (32 - size.Width) / 2 + 0.5f, (32 - size.Height) / 2 + 1);
        }
        IntPtr h = bmp.GetHicon();
        var old = _lastHicon;
        _icon.Icon = Icon.FromHandle(h);
        _lastHicon = h;
        if (old != IntPtr.Zero) Native.DestroyIcon(old);
    }

    public void Notify(Alert a)
    {
        var kind = a.Level == Level.Bad ? Forms.ToolTipIcon.Error : a.Level == Level.Warn ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info;
        _icon.ShowBalloonTip(6000, a.Title, string.IsNullOrEmpty(a.Detail) ? "PC健康モニター" : a.Detail, kind);
    }

    public void Dispose()
    {
        App.Hub.Tick -= OnTick;
        _icon.Visible = false;
        _icon.Dispose();
        if (_lastHicon != IntPtr.Zero) Native.DestroyIcon(_lastHicon);
        _lastHicon = IntPtr.Zero;
    }

    private sealed class DarkRenderer : Forms.ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = Color.FromArgb(0xE6, 0xED, 0xF3);
            base.OnRenderItemText(e);
        }
    }

    private sealed class DarkColors : Forms.ProfessionalColorTable
    {
        private static readonly Color Bg = Color.FromArgb(0x16, 0x1E, 0x2E);
        private static readonly Color Hi = Color.FromArgb(0x22, 0x30, 0x4A);
        public override Color ToolStripDropDownBackground => Bg;
        public override Color MenuBorder => Color.FromArgb(0x23, 0x2D, 0x40);
        public override Color MenuItemBorder => Hi;
        public override Color MenuItemSelected => Hi;
        public override Color MenuItemSelectedGradientBegin => Hi;
        public override Color MenuItemSelectedGradientEnd => Hi;
        public override Color ImageMarginGradientBegin => Bg;
        public override Color ImageMarginGradientMiddle => Bg;
        public override Color ImageMarginGradientEnd => Bg;
        public override Color SeparatorDark => Color.FromArgb(0x23, 0x2D, 0x40);
        public override Color SeparatorLight => Bg;
        public override Color CheckBackground => Hi;
        public override Color CheckSelectedBackground => Hi;
    }
}
