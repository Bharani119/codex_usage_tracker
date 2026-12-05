using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CodexUsageTray
{
    // Borderless popup shown above the tray icon; hides itself when it loses focus.
    class FlyoutForm : Form
    {
        static readonly Color Bg = Color.FromArgb(32, 32, 32);
        static readonly Color Fg = Color.FromArgb(240, 240, 240);
        static readonly Color Dim = Color.FromArgb(155, 155, 155);
        static readonly Color Border = Color.FromArgb(70, 70, 70);
        static readonly Color TimeColor = Color.FromArgb(120, 150, 200);
        static readonly Color OverColor = IconRenderer.Over;

        // Windows 11 (build 22000+) can round a window's corners itself and then draws a
        // matching border and shadow. Older Windows keeps our square border and shadow.
        static readonly bool RoundedCorners = WindowsBuild() >= 22000;

        const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWCP_ROUND = 2;
        const int DWMWA_BORDER_COLOR = 34;

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OsVersionInfo
        {
            public int Size, Major, Minor, Build, Platform;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
        }

        // Environment.OSVersion reports Windows 8 to apps without a manifest; ntdll tells the truth.
        [DllImport("ntdll.dll")]
        static extern int RtlGetVersion(ref OsVersionInfo info);

        static int WindowsBuild()
        {
            try
            {
                var v = new OsVersionInfo();
                v.Size = Marshal.SizeOf(typeof(OsVersionInfo));
                return RtlGetVersion(ref v) == 0 ? v.Build : 0;
            }
            catch (Exception) { return 0; }
        }

        readonly TableLayoutPanel table;
        readonly Font headerFont, sectionFont;
        readonly float scale;
        Point anchor;

        public event EventHandler RefreshRequested;
        public DateTime LastHidden { get; private set; }

        public FlyoutForm()
        {
            using (var g = CreateGraphics()) scale = g.DpiX / 96f;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            BackColor = Bg;
            ForeColor = Fg;
            Font = new Font("Segoe UI", 9f);
            headerFont = new Font("Segoe UI Semibold", 11f);
            sectionFont = new Font("Segoe UI Semibold", 9f);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(S(16), S(12), S(16), S(12));
            KeyPreview = true;

            table = new TableLayoutPanel();
            table.ColumnCount = 2;
            table.AutoSize = true;
            table.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            table.Margin = Padding.Empty;
            table.MinimumSize = new Size(S(270), 0);
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            // Form.Padding only affects docked children, so offset the table by it explicitly.
            table.Location = new Point(Padding.Left, Padding.Top);
            Controls.Add(table);
        }

        int S(int px) { return (int)Math.Round(px * scale); }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                if (!RoundedCorners) cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW (square)
                cp.ExStyle |= 0x80;         // WS_EX_TOOLWINDOW: keep out of Alt+Tab
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!RoundedCorners) return;
            int round = DWMWCP_ROUND;
            DwmSetWindowAttribute(Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
            int border = ColorTranslator.ToWin32(Border);   // match the old border colour
            DwmSetWindowAttribute(Handle, DWMWA_BORDER_COLOR, ref border, sizeof(int));
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            Hide();
            LastHidden = DateTime.Now;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Hide(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (RoundedCorners) return;   // Windows draws the border around rounded corners
            using (var pen = new Pen(Border))
                e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        public void ShowNear(Point cursor)
        {
            anchor = cursor;
            if (!IsHandleCreated) CreateHandle();
            PerformLayout();
            Reposition();
            Show();
            Activate();
        }

        void Reposition()
        {
            Screen screen = Screen.FromPoint(anchor);
            Rectangle wa = screen.WorkingArea, b = screen.Bounds;
            int gap = S(10);
            int x = Math.Max(wa.Left + gap, Math.Min(anchor.X - Width / 2, wa.Right - Width - gap));
            int y = wa.Top > b.Top ? wa.Top + gap : wa.Bottom - Height - gap; // taskbar on top vs bottom
            Location = new Point(x, y);
        }

        // plan is the last successful fetch (may be stale); error is the latest problem, if any.
        public void Populate(PlanUsage plan, string error)
        {
            table.SuspendLayout();
            while (table.Controls.Count > 0) table.Controls[0].Dispose();
            table.RowStyles.Clear();
            table.RowCount = 0;

            AddSpanning(MakeLabel("Codex usage", headerFont, Fg, 0));
            DateTimeOffset now = DateTimeOffset.Now;
            string status = "";

            if (plan == null)
            {
                AddSpanning(MakeLabel(error ?? "Loading…", Font, error == null ? Fg : OverColor, S(8)));
            }
            else
            {
                Limit primary = plan.Primary;
                Section(Fmt.WindowName(primary.Window, "Primary") + " limit");
                LimitRows(primary, now);

                TimeSpan? elapsed = primary.ElapsedAt(now);
                if (elapsed.HasValue)
                {
                    TimeSpan window = primary.Window.Value;
                    double fraction = elapsed.Value.TotalMinutes / window.TotalMinutes;
                    Row("Time elapsed", Fmt.Duration(elapsed.Value, false) + " of " + Fmt.Duration(window, false) +
                        "  (" + Fmt.Percent(Math.Floor(fraction * 100)) + "%)");
                    Bar(fraction, TimeColor);
                }

                if (plan.Secondary != null)
                {
                    Section(Fmt.WindowName(plan.Secondary.Window, "Secondary") + " limit");
                    LimitRows(plan.Secondary, now);
                }

                status = "As of " + plan.Fetched.LocalDateTime.ToString("t");
                if (error != null) AddSpanning(MakeLabel("Refresh failed. " + error, Font, OverColor, S(8)));
            }

            var footer = MakeLabel(status, Font, Dim, S(12));
            var refresh = new LinkLabel();
            refresh.Text = "Refresh";
            refresh.AutoSize = true;
            refresh.LinkColor = IconRenderer.Accent;
            refresh.ActiveLinkColor = Fg;
            refresh.Anchor = AnchorStyles.Right;
            refresh.Margin = new Padding(0, S(12), 0, 0);
            refresh.LinkClicked += (o, e) => { if (RefreshRequested != null) RefreshRequested(this, EventArgs.Empty); };
            AddRow(footer, refresh);

            table.ResumeLayout();
            if (Visible) Reposition();
            Invalidate();
        }

        void Section(string title)
        {
            AddSpanning(MakeLabel(title, sectionFont, IconRenderer.Accent, S(12)));
        }

        void Row(string name, string value)
        {
            var v = MakeLabel(value, Font, Fg, 0);
            v.Anchor = AnchorStyles.Right;
            AddRow(MakeLabel(name, Font, Dim, 0), v);
        }

        void LimitRows(Limit limit, DateTimeOffset now)
        {
            if (limit.HasReset(now))
            {
                Row("Used", "Awaiting refresh");
                Bar(0, IconRenderer.Accent);
                return;
            }

            Row("Used", Fmt.Percent(limit.Percent) + "%");
            Bar(limit.Percent / 100.0, limit.Percent >= 90 ? OverColor : IconRenderer.Accent);
            if (limit.ResetsAt.HasValue)
            {
                string reset = Fmt.ResetTime(limit, now);
                Row("Resets", reset + "  (in " + Fmt.Duration(limit.ResetsAt.Value - now, true) + ")");
            }
        }

        void Bar(double value, Color fill)
        {
            var m = new Meter();
            m.Value = value;
            m.Fill = fill;
            m.Height = S(6);
            m.Width = S(100);   // stretched across both columns by the anchor
            m.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            m.Margin = new Padding(0, S(2), 0, S(6));
            AddSpanning(m);
        }

        Label MakeLabel(string text, Font font, Color color, int topMargin)
        {
            var l = new Label();
            l.Text = text;
            l.Font = font;
            l.ForeColor = color;
            l.AutoSize = true;
            l.MaximumSize = new Size(S(360), 0);
            l.Margin = new Padding(0, topMargin + S(2), S(18), S(2));
            return l;
        }

        void AddRow(Control left, Control right)
        {
            int row = table.RowCount++;
            table.Controls.Add(left, 0, row);
            table.Controls.Add(right, 1, row);
        }

        void AddSpanning(Control c)
        {
            int row = table.RowCount++;
            table.Controls.Add(c, 0, row);
            table.SetColumnSpan(c, 2);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                headerFont.Dispose();
                sectionFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
