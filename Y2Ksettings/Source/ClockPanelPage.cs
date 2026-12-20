using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

internal sealed partial class MapperForm
{
    private ClockPanelService? clockPanel;
    private System.Windows.Forms.Timer? clockPanelTimer;
    private void BuildClockPanel(TabPage page)
    {
        var bridgeRoot = AppPaths.Testing ? Path.Combine(AppPaths.Root, "ClockFixture") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Y2Kable.ClockController");
        clockPanel = new ClockPanelService(AppPaths.Root, bridgeRoot,
            new TdUsbClockPanel(Path.Combine(AppContext.BaseDirectory, "ClockPanel", "td-usb.exe")), AppPaths.Testing);
        var panel = Column(page);
        Note(panel, "Clock / Front panel", 18);
        Note(panel, "Your panel shows the time while Y2Ksettings is running, including in the tray. Changing channels briefly shows the channel number. The viewer can be closed.");
        var enabled = new CheckBox { Name = "ClockEnabled", Text = "Use the clock panel", Checked = clockPanel.Options.Enabled, AutoSize = true, Margin = new Padding(0, 0, 0, 18) };
        panel.Controls.Add(enabled);
        var preview = Note(panel, "", 28); preview.Name = "ClockPreview";
        var status = Note(panel, clockPanel.Status); status.Name = "ClockStatus";
        var source = Note(panel, ""); source.Name = "ClockTimeSource";
        ActionButton(panel, "Use PC time / recheck now", () => clockPanel.UsePcTime()).Name = "ClockUsePcTime";
        Note(panel, "PC time follows Windows automatically. Recheck returns to PC time and immediately refreshes the panel. It does not synchronize Windows with the internet.");
        Note(panel, "Manual panel time");
        var manual = new DateTimePicker { Name = "ClockManualTime", Format = DateTimePickerFormat.Custom,
            CustomFormat = "h:mm tt", ShowUpDown = true, Width = 150, Value = DateTime.Today.Add(DateTime.Now.TimeOfDay), Margin = new Padding(0, 0, 0, 10) };
        if (clockPanel.Options.ManualTime) manual.Value = DateTime.Today.Add(new ClockPanelTime().Read(clockPanel.Options, DateTime.Now, DateTimeOffset.UtcNow, Environment.TickCount64).TimeOfDay);
        panel.Controls.Add(manual);
        ActionButton(panel, "Set manual panel time", () => clockPanel.SetManualTime(new TimeSpan(manual.Value.Hour, manual.Value.Minute, 0))).Name = "ClockSetManualTime";
        Note(panel, "Manual time is saved and keeps ticking. It changes only this panel, not Windows or TV schedules. After a Windows clock correction or daylight-saving change, set it again or choose PC time.");
        Note(panel, "Panel serial number (leave empty to detect one connected panel)");
        var serial = new TextBox { Name = "ClockSerial", Text = clockPanel.Options.Serial, Width = 350, Margin = new Padding(0, 0, 0, 12) }; panel.Controls.Add(serial);
        Note(panel, "Seconds to show the channel number");
        var duration = new NumericUpDown { Name = "ClockDuration", Minimum = .5M, Maximum = 30, DecimalPlaces = 1, Increment = .5M, Value = (decimal)clockPanel.Options.ChannelSeconds, Width = 120, Margin = new Padding(0, 0, 0, 16) }; panel.Controls.Add(duration);
        ActionButton(panel, "Save clock settings", () => {
            clockPanel.Configure(clockPanel.Options with { Enabled = enabled.Checked, Serial = serial.Text.Trim(), ChannelSeconds = (double)duration.Value });
            status.Text = "Saved";
        });
        enabled.CheckedChanged += (_, _) => {
            try { clockPanel.Configure(clockPanel.Options with { Enabled = enabled.Checked }); }
            catch (Exception ex) { status.Text = ex.Message; }
        };
        ActionButton(panel, "Test panel", () => { if (!AppPaths.Testing) clockPanel.Test(); });
        var scan = ActionButton(panel, "Find connected panel", () => { });
        scan.Click += async (_, _) => {
            if (AppPaths.Testing) return;
            scan.Enabled = false;
            try {
                var found = await clockPanel.DetectAsync();
                if (found.Length == 1) { serial.Text = found[0]; clockPanel.Configure(clockPanel.Options with { Serial = found[0] }); }
                else MessageBox.Show(found.Length == 0 ? "No TDFA1104 found. Check the USB cable." : "Connected serials: " + string.Join(", ", found) + ". Enter the intended serial and save.", "Clock panel");
            } catch (Exception ex) { if (!IsDisposed) MessageBox.Show(ex.Message, "Clock panel"); }
            finally { if (!scan.IsDisposed) scan.Enabled = true; }
        };
        Note(panel, "The TDFA1104 uses a decimal point between hours and minutes. Unplugging it is safe; Settings reconnects automatically. Exit Y2Ksettings from the tray to stop and clear the panel.");
        clockPanelTimer = new System.Windows.Forms.Timer { Interval = 250 };
        clockPanelTimer.Tick += (_, _) => {
            status.Text = clockPanel.Status; preview.Text = clockPanel.Preview;
            source.Text = clockPanel.Options.ManualTime ? "Time source: Manual panel time" : "Time source: PC clock — " + DateTime.Now.ToString("h:mm:ss tt");
            if (!serial.Focused && serial.Text.Length == 0 && clockPanel.Options.Serial.Length > 0) serial.Text = clockPanel.Options.Serial;
        };
        clockPanelTimer.Start();
        FormClosed += (_, _) => { clockPanelTimer.Stop(); clockPanelTimer.Dispose(); clockPanel.Dispose(); };
    }
}
