using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Forms;
using Y2Kable.Core;

internal static partial class ViewerSettings
{
    internal static void BuildReturnToTv(TabPage page, FlowLayoutPanel panel)
    {
        MapperForm.Note(panel, "Return to television", 15);
        MapperForm.Note(panel, "Return from AUX 1 (Station or games) or AUX 2 (physical media). Y2Kable must be running; Settings can be closed. Station games stay open. Disc playback stops when you return.");
        var enabled = new CheckBox { Text = "Enable return shortcut", AutoSize = true, Checked = true };
        var capture = new TextBox { Name = "ReturnToTvShortcut", Width = 360, ReadOnly = true, ForeColor = System.Drawing.Color.Black, BackColor = System.Drawing.Color.White };
        panel.Controls.Add(enabled); panel.Controls.Add(capture);
        MapperForm.Note(panel, "Click the box and press your combination. Use two or more of Ctrl, Alt and Shift.");
        var status = MapperForm.Note(panel, "");
        ReturnToTvShortcut choice = new();
        string Label(ReturnToTvShortcut v) => ((v.Modifiers & 2) != 0 ? "Ctrl + " : "") + ((v.Modifiers & 1) != 0 ? "Alt + " : "") + ((v.Modifiers & 4) != 0 ? "Shift + " : "") + ((Keys)v.Key).ToString();
        void Refresh()
        {
            try { choice = ReturnToTvShortcut.Load(LocalRoot); enabled.Checked = choice.Enabled; capture.Text = Label(choice); }
            catch (Exception ex) { status.Text = ex.Message; }
        }
        bool Owned(ReturnToTvShortcut value)
        {
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(LocalRoot, "return-to-tv-status.json")));
                var r = json.RootElement;
                if (!r.GetProperty("Registered").GetBoolean() || r.GetProperty("Shortcut").Deserialize<ReturnToTvShortcut>() != value) return false;
                using var process = Process.GetProcessById(r.GetProperty("ProcessId").GetInt32());
                return string.Equals(process.MainModule?.FileName, SelectedPath, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }
        capture.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Tab && !e.Control && !e.Alt) return;
            e.SuppressKeyPress = true; e.Handled = true;
            var next = new ReturnToTvShortcut(enabled.Checked, (uint)((e.Alt ? 1 : 0) | (e.Control ? 2 : 0) | (e.Shift ? 4 : 0)), (uint)e.KeyCode);
            try { next.Validate(); choice = next; capture.Text = Label(next); status.Text = "Choose Save shortcut to apply."; }
            catch (ArgumentException) { status.Text = "Hold two or more modifiers, then press a letter, number, function key, Home, End, Page Up, Page Down or Pause."; }
        };
        MapperForm.ActionButton(panel, "Save shortcut", () =>
        {
            try
            {
                var next = choice with { Enabled = enabled.Checked };
                if (next.Enabled && !Owned(next))
                {
                    using var probe = new ReturnToTvHotkey(page.Handle, next);
                    if (!probe.Registered) { status.Text = "That combination is unavailable or already used by another application. Choose another shortcut."; return; }
                }
                next.Save(LocalRoot); choice = next;
                status.Text = next.Enabled ? "Saved. The running viewer applies this within a few seconds; otherwise it applies when Y2Kable starts." : "Return shortcut disabled.";
            }
            catch (Exception ex) { status.Text = ex.Message; }
        });
        var timer = new Timer { Interval = 2500 };
        timer.Tick += (_, _) =>
        {
            if (!page.Visible || !choice.Enabled) return;
            try
            {
                using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(LocalRoot, "return-to-tv-status.json")));
                var r = json.RootElement;
                if (r.GetProperty("Shortcut").Deserialize<ReturnToTvShortcut>() != choice) return;
                if (Owned(choice)) status.Text = "Shortcut active: " + Label(choice);
                else if (r.GetProperty("Error").GetInt32() != 0) status.Text = "The viewer could not register this combination. Choose another shortcut or close the application using it, then save the shortcut again.";
            }
            catch { }
        };
        page.VisibleChanged += (_, _) => { if (page.Visible) Refresh(); };
        page.Disposed += (_, _) => timer.Dispose(); timer.Start(); Refresh();
    }
}
