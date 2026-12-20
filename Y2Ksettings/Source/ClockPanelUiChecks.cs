using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class ClockPanelUiChecks
{
    internal static void Run()
    {
        Directory.CreateDirectory(AppPaths.Root);
        var results = new List<string>();
        void Check(bool ok, string message) { results.Add((ok ? "PASS " : "FAIL ") + message); if (!ok) throw new Exception(message); }
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset);
        using var exit = new EventWaitHandle(false, EventResetMode.AutoReset);
        var form = new MapperForm(false, show, exit);
        form.Shown += async (_, _) => {
            try {
                await Task.Delay(150);
                var tabs = form.Controls.OfType<TabControl>().Single();
                var page = tabs.TabPages.Cast<TabPage>().Single(p => p.Text == "Clock");
                tabs.SelectedTab = page; await Task.Delay(100);
                var panel = page.Controls.OfType<FlowLayoutPanel>().Single();
                Check(new[] { "Setup", "Remote", "Margin settings", "AUX", "Themes", "External Video", "Maintenance", "Clock" }.All(name => tabs.TabPages.Cast<TabPage>().Any(p => p.Text == name)), "Clock page added without replacing existing sections");
                var enabled = panel.Controls.OfType<CheckBox>().Single();
                enabled.Checked = false;
                var saved = ClockPanelStore.Load(AppPaths.Root, Path.Combine(AppPaths.Root, "ClockFixture"));
                Check(!saved.Enabled, "Enable switch saves immediately");
                enabled.Checked = true;
                panel.Controls.OfType<TextBox>().Single().Text = "ABC123";
                panel.Controls.OfType<NumericUpDown>().Single().Value = 4;
                panel.Controls.OfType<Button>().Single(b => b.Text == "Save clock settings").PerformClick();
                saved = ClockPanelStore.Load(AppPaths.Root, Path.Combine(AppPaths.Root, "ClockFixture"));
                Check(saved.Enabled && saved.Serial == "ABC123" && saved.ChannelSeconds == 4, "Page saves panel and hold duration");
                var manual = panel.Controls.OfType<DateTimePicker>().Single();
                manual.Value = new DateTime(2026, 11, 8, 15, 17, 0);
                var setTime = panel.Controls.OfType<Button>().Single(b => b.Name == "ClockSetManualTime");
                panel.ScrollControlIntoView(setTime); setTime.PerformClick();
                saved = ClockPanelStore.Load(AppPaths.Root, Path.Combine(AppPaths.Root, "ClockFixture"));
                Check(saved.ManualTime && saved.ManualSeconds == 55020 && saved.Serial == "ABC123", "Manual time button saves chosen hour/minute and preserves panel settings");
                var recheck = panel.Controls.OfType<Button>().Single(b => b.Name == "ClockUsePcTime");
                panel.ScrollControlIntoView(recheck); recheck.PerformClick();
                Check(!ClockPanelStore.Load(AppPaths.Root, Path.Combine(AppPaths.Root, "ClockFixture")).ManualTime, "PC-time button returns to automatic time");
                foreach (var size in new[] { new Size(640,448), new Size(800,568), new Size(1920,1048) }) {
                    form.MinimumSize = new Size(400,280); form.Size = size; await Task.Delay(150);
                    foreach (var control in panel.Controls.Cast<Control>().Where(c => c is Button || c is DateTimePicker || c is TextBox || c is NumericUpDown || c is CheckBox)) {
                        panel.ScrollControlIntoView(control); await Task.Delay(20);
                        var bounds = panel.RectangleToClient(control.RectangleToScreen(control.ClientRectangle));
                        Check(bounds.Top >= 0 && bounds.Bottom <= panel.ClientSize.Height && bounds.Left >= 0 && bounds.Right <= panel.ClientSize.Width,
                            size.Width + "x" + (size.Height+32) + " clock control reachable: " + control.Name + " " + control.Text);
                    }
                    panel.ScrollControlIntoView(recheck);
                    using var capture = new Bitmap(form.Width, form.Height);
                    form.DrawToBitmap(capture, new Rectangle(Point.Empty,capture.Size));
                    capture.Save(Path.Combine(AppPaths.Root, "clock-page-" + size.Width + ".png"));
                }
                using (var bitmap = new Bitmap(form.Width, form.Height)) {
                    form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(AppPaths.Root, "clock-page.png"));
                }
                form.Close(); await Task.Delay(300);
                Check(!form.Visible && !form.IsDisposed, "Window close hides to tray without disposing Settings");
                show.Set(); await Task.Delay(700);
                Check(form.Visible && !form.IsDisposed, "Tray show reopens Settings");
            } catch (Exception ex) { results.Add(ex.ToString()); Environment.ExitCode = 1; }
            finally { File.WriteAllLines(Path.Combine(AppPaths.Root, "clock-ui-results.txt"), results); exit.Set(); }
        };
        Application.Run(form);
        if (!form.IsDisposed) Environment.ExitCode = 1;
        File.AppendAllText(Path.Combine(AppPaths.Root, "clock-ui-results.txt"), (form.IsDisposed ? "PASS " : "FAIL ") + "Tray exit disposes Settings and its clock service" + Environment.NewLine);
    }
}
