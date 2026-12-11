using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using WheelGuard.Core;

namespace WheelGuard;

/// <summary>Tray-only application: no main window.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly string _settingsPath = AppSettings.DefaultPath;
    private readonly AppSettings _settings;
    private readonly WheelFilter _filter = new();
    private readonly MouseHook _hook;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _enabledItem;
    private readonly ToolStripMenuItem _startupItem;
    private readonly Icon _iconOn;
    private readonly Icon _iconOff;
    private SettingsForm? _settingsForm;
    private CalibrationForm? _calibrationForm;
    private ResultsForm? _resultsForm;

    public TrayApp()
    {
        _settings = AppSettings.Load(_settingsPath);
        ApplyFilterSettings();
        _hook = new MouseHook(_filter);

        _iconOn = MakeIcon(Color.FromArgb(0x2E, 0x9E, 0x5B));
        _iconOff = MakeIcon(Color.FromArgb(0x80, 0x80, 0x80));

        _enabledItem = new ToolStripMenuItem("Enabled", null, (_, _) => SetEnabled(!_settings.Enabled));
        _startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup());
        var menu = new ContextMenuStrip();
        menu.Items.Add(_enabledItem);
        menu.Items.Add("Settings…", null, (_, _) => ShowSettings());
        menu.Items.Add("Calibrate my mouse…", null, (_, _) => ShowCalibration());
        menu.Items.Add("Last test results…", null, (_, _) => ShowLastResults());
        menu.Items.Add(_startupItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => _startupItem.Checked = SafeIsStartupEnabled();

        _tray = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => ShowSettings();

        SetEnabled(_settings.Enabled, save: false);
    }

    public WheelFilter Filter => _filter;
    public MouseHook Hook => _hook;
    public AppSettings Settings => _settings;

    public void ApplyFilterSettings()
    {
        _filter.ReverseBlockMs = _settings.ReverseBlockMs;
        _filter.SameDirEnabled = _settings.SameDirEnabled;
        _filter.SameDirBlockMs = _settings.SameDirBlockMs;
        _filter.PostGhostBlockMs = _settings.PostGhostBlockMs;
    }

    public void ShowCalibration()
    {
        if (_calibrationForm is { IsDisposed: false })
        {
            _calibrationForm.Activate();
            return;
        }
        // Calibration needs the hook, even if filtering is switched off.
        bool startedForCalibration = !_hook.IsRunning;
        if (startedForCalibration) _hook.Start();
        _calibrationForm = new CalibrationForm(_hook);
        _calibrationForm.FormClosed += (_, _) =>
        {
            _hook.StopRecording();
            var result = _calibrationForm?.AppliedResult;
            if (result != null) ApplyCalibration(result);
            if (startedForCalibration && !_settings.Enabled) _hook.Stop();
            _calibrationForm = null;
        };
        _calibrationForm.Show();
    }

    public void ShowLastResults()
    {
        if (_resultsForm is { IsDisposed: false })
            _resultsForm.Close();
        CalibrationRecord? record = null;
        try { record = CalibrationStore.LoadLatest(CalibrationStore.DefaultDirectory); } catch (Exception) { }
        if (record == null)
        {
            MessageBox.Show("No saved mouse test yet. Run \"Calibrate my mouse…\" from the tray menu first.",
                "WheelGuard", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _resultsForm = new ResultsForm(record);
        _resultsForm.FormClosed += (_, _) => _resultsForm = null;
        _resultsForm.Show();
    }

    private void ApplyCalibration(CalibrationResult r)
    {
        _settings.ReverseBlockMs = r.ReverseBlockMs;
        _settings.PostGhostBlockMs = r.PostGhostBlockMs;
        _settings.SameDirEnabled = r.SameDirEnabled;
        _settings.SameDirBlockMs = r.SameDirBlockMs;
        _settings.Normalize();
        ApplyFilterSettings();
        SaveSettings();
        _settingsForm?.ReloadValues();
        _tray.ShowBalloonTip(3000, "WheelGuard", "Calibration applied.", ToolTipIcon.Info);
    }

    public void SaveSettings()
    {
        try { _settings.Save(_settingsPath); }
        catch (Exception ex)
        {
            _tray.ShowBalloonTip(3000, "WheelGuard", "Could not save settings: " + ex.Message, ToolTipIcon.Warning);
        }
    }

    private void SetEnabled(bool enabled, bool save = true)
    {
        _settings.Enabled = enabled;
        // Disabled = hook fully removed, so WheelGuard has no effect on input at all.
        if (enabled) _hook.Start(); else _hook.Stop();
        _enabledItem.Checked = enabled;
        _tray.Icon = enabled ? _iconOn : _iconOff;
        _tray.Text = enabled ? "WheelGuard: ON (filtering wheel bounce)" : "WheelGuard: OFF";
        _settingsForm?.RefreshEnabled();
        if (save) SaveSettings();
    }

    private void ToggleStartup()
    {
        try { StartupManager.SetEnabled(!SafeIsStartupEnabled()); }
        catch (Exception ex)
        {
            _tray.ShowBalloonTip(3000, "WheelGuard", "Could not change startup setting: " + ex.Message, ToolTipIcon.Warning);
        }
        _startupItem.Checked = SafeIsStartupEnabled();
    }

    private static bool SafeIsStartupEnabled()
    {
        try { return StartupManager.IsEnabled(); } catch { return false; }
    }

    private void ShowSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            _settingsForm.Activate();
            return;
        }
        _settingsForm = new SettingsForm(this);
        _settingsForm.FormClosed += (_, _) => { SaveSettings(); _settingsForm = null; };
        _settingsForm.Show();
    }

    protected override void ExitThreadCore()
    {
        _hook.Stop();
        _settingsForm?.Close();
        _calibrationForm?.Close();
        _resultsForm?.Close();
        _tray.Visible = false;
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _hook.Dispose();
            _tray.Dispose();
            _iconOn.Dispose();
            _iconOff.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <summary>Draws a simple round icon with a "W" so we ship no binary assets.</summary>
    private static Icon MakeIcon(Color fill)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var brush = new SolidBrush(fill);
            g.FillEllipse(brush, 1, 1, 30, 30);
            using var font = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("W", font, Brushes.White, new RectangleF(0, 0, 32, 32), sf);
        }
        IntPtr h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
