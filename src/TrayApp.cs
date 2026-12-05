using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using FormsTimer = System.Windows.Forms.Timer;

namespace CodexUsageTray
{
    class TrayApp : ApplicationContext
    {
        enum IconMode { PrimaryPercent, SecondaryPercent, PrimaryElapsed }

        readonly Control invoker;          // marshals poll results back to the UI thread
        readonly PlanUsageClient planClient;
        readonly NotifyIcon tray;
        readonly FlyoutForm flyout;
        readonly FormsTimer tick;
        readonly ToolStripMenuItem[] modeItems;
        readonly ToolStripMenuItem[] intervalItems;
        static readonly int[] IntervalMinutes = { 1, 2, 3, 5, 10, 15 };

        PlanUsage plan;
        string error;
        IconMode mode = IconMode.PrimaryPercent;
        Icon currentIcon;
        bool polling, pollPending, forcePending;
        volatile bool quitting;

        public TrayApp()
        {
            invoker = new Control();
            IntPtr forceHandle = invoker.Handle;

            planClient = new PlanUsageClient();

            flyout = new FlyoutForm();
            flyout.RefreshRequested += (s, e) => Poll(true);

            var menu = new ContextMenuStrip();
            menu.Items.Add("Refresh now", null, (s, e) => Poll(true));
            var modeMenu = new ToolStripMenuItem("Tray icon shows");
            modeItems = new[]
            {
                ModeItem("Primary limit used %", IconMode.PrimaryPercent),
                ModeItem("Secondary limit used %", IconMode.SecondaryPercent),
                ModeItem("Primary window elapsed %", IconMode.PrimaryElapsed),
            };
            modeMenu.DropDownItems.AddRange(modeItems);
            menu.Items.Add(modeMenu);

            var intervalMenu = new ToolStripMenuItem("Refresh every");
            intervalItems = new ToolStripMenuItem[IntervalMinutes.Length];
            for (int i = 0; i < IntervalMinutes.Length; i++)
                intervalItems[i] = IntervalItem(IntervalMinutes[i]);
            intervalMenu.DropDownItems.AddRange(intervalItems);
            menu.Items.Add(intervalMenu);

            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Exit", null, (s, e) => Quit());
            SyncModeChecks();
            SyncIntervalChecks();

            tray = new NotifyIcon();
            tray.ContextMenuStrip = menu;
            tray.Text = "Codex usage: loading…";
            tray.MouseClick += OnTrayClick;
            SetIcon(IconRenderer.Render("…", IconRenderer.Idle));
            tray.Visible = true;

            // Every minute: redraw countdowns; the client only fetches after its interval has passed.
            tick = new FormsTimer { Interval = 60000 };
            tick.Tick += (s, e) => Poll(false);
            tick.Start();

            Poll(true);
        }

        ToolStripMenuItem ModeItem(string text, IconMode m)
        {
            var item = new ToolStripMenuItem(text);
            item.Click += (s, e) => { mode = m; SyncModeChecks(); UpdateTray(); };
            item.Tag = m;
            return item;
        }

        void SyncModeChecks()
        {
            foreach (var item in modeItems) item.Checked = (IconMode)item.Tag == mode;
        }

        ToolStripMenuItem IntervalItem(int minutes)
        {
            var item = new ToolStripMenuItem(minutes == 1 ? "1 minute" : minutes + " minutes");
            item.Tag = minutes;
            item.Click += (s, e) =>
            {
                planClient.Interval = TimeSpan.FromMinutes(minutes);
                SyncIntervalChecks();
                Poll(false);   // a shorter interval may already be due
            };
            return item;
        }

        void SyncIntervalChecks()
        {
            foreach (var item in intervalItems)
                item.Checked = TimeSpan.FromMinutes((int)item.Tag) == planClient.Interval;
        }

        // force: fetch now instead of waiting for the refresh interval.
        void Poll(bool force)
        {
            if (polling) { pollPending = true; forcePending |= force; return; }
            polling = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                planClient.Poll(force);
                PlanUsage last = planClient.Last;
                string err = planClient.Error;

                if (quitting) return;
                try
                {
                    invoker.BeginInvoke((MethodInvoker)delegate
                    {
                        if (quitting) return;
                        polling = false;
                        plan = last;
                        error = err;
                        UpdateTray();
                        if (flyout.Visible) flyout.Populate(plan, error);
                        if (pollPending)
                        {
                            bool f = forcePending;
                            pollPending = forcePending = false;
                            Poll(f);
                        }
                    });
                }
                catch (InvalidOperationException)
                {
                    if (!quitting) throw;
                }
            });
        }

        void UpdateTray()
        {
            if (plan == null)
            {
                SetIcon(IconRenderer.Render(error == null ? "…" : "?", IconRenderer.Idle));
                SetTooltip(error ?? "Codex usage: loading…");
                return;
            }

            DateTimeOffset now = DateTimeOffset.Now;
            Limit primary = plan.Primary, secondary = plan.Secondary;
            string primaryName = Fmt.WindowName(primary.Window, "Primary");
            string secondaryName = Fmt.WindowName(secondary == null ? null : secondary.Window, "Secondary");
            modeItems[0].Text = primaryName + " limit used %";
            modeItems[1].Text = secondaryName + " limit used %";
            modeItems[2].Text = primaryName + " window elapsed %";

            bool elapsedMode = mode == IconMode.PrimaryElapsed;
            Limit selected = mode == IconMode.SecondaryPercent ? secondary : primary;
            double? value = null;
            if (elapsedMode)
            {
                TimeSpan? elapsed = primary.ElapsedAt(now);
                if (elapsed.HasValue)
                    value = Math.Floor(100 * elapsed.Value.TotalMinutes / primary.Window.Value.TotalMinutes);
            }
            else if (selected != null && !selected.HasReset(now))
            {
                value = selected.Percent;
            }

            Color badge = !value.HasValue ? IconRenderer.Idle
                : !elapsedMode && value.Value >= 90 ? IconRenderer.Over
                : IconRenderer.Badge;
            SetIcon(IconRenderer.Render(value.HasValue ? Fmt.Percent(value.Value) : "–", badge));

            string tip = LimitTooltip(primary, primaryName, now);
            if (secondary != null) tip += "\n" + LimitTooltip(secondary, secondaryName, now);
            SetTooltip(tip);
        }

        static string LimitTooltip(Limit limit, string name, DateTimeOffset now)
        {
            if (limit.HasReset(now)) return name + " · awaiting refresh";
            string tip = name + " " + Fmt.Percent(limit.Percent) + "%";
            if (limit.ResetsAt.HasValue) tip += " · " + Fmt.ResetTime(limit, now);
            return tip;
        }

        void SetTooltip(string text)
        {
            // NotifyIcon.Text throws above 63 characters on .NET Framework.
            tray.Text = text.Length > 63 ? text.Substring(0, 62) + "…" : text;
        }

        void SetIcon(Icon icon)
        {
            var old = currentIcon;
            currentIcon = icon;
            tray.Icon = icon;
            IconRenderer.Free(old);
        }

        void OnTrayClick(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            // Clicking the icon while the flyout is open first deactivates (hides) it;
            // don't immediately reopen it on that same click.
            if (flyout.Visible || (DateTime.Now - flyout.LastHidden).TotalMilliseconds < 300)
            {
                flyout.Hide();
                return;
            }
            flyout.Populate(plan, error);
            flyout.ShowNear(Cursor.Position);
        }

        void Quit()
        {
            quitting = true;
            tick.Stop();
            tick.Dispose();
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose();
            IconRenderer.Free(currentIcon);
            flyout.Dispose();
            invoker.Dispose();
            ExitThread();
        }
    }
}
