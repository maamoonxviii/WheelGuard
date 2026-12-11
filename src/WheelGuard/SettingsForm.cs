using WheelGuard.Core;

namespace WheelGuard;

/// <summary>Settings dialog. Changes apply live; they are saved when the dialog closes.</summary>
internal sealed class SettingsForm : Form
{
    private readonly TrayApp _app;
    private readonly TrackBar _reverseSlider;
    private readonly Label _reverseValue;
    private readonly CheckBox _sameDirCheck;
    private readonly NumericUpDown _sameDirValue;
    private readonly NumericUpDown _postGhostValue;
    private readonly Label _blockedLabel;
    private readonly Label _statusLabel;
    private readonly System.Windows.Forms.Timer _refresh;

    public SettingsForm(TrayApp app)
    {
        _app = app;
        var s = app.Settings;

        Text = "WheelGuard Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
        };

        _statusLabel = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(3, 3, 3, 9) };
        layout.Controls.Add(_statusLabel, 0, 0);
        layout.SetColumnSpan(_statusLabel, 2);

        layout.Controls.Add(new Label
        {
            Text = "Block a reversed notch within (ms):",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
        }, 0, 1);
        _reverseValue = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Font = new Font(Font, FontStyle.Bold) };
        layout.Controls.Add(_reverseValue, 1, 1);

        _reverseSlider = new TrackBar
        {
            Minimum = FilterDefaults.ReverseBlockMinMs,
            Maximum = FilterDefaults.ReverseBlockMaxMs,
            TickFrequency = 30,
            SmallChange = 5,
            LargeChange = 30,
            Value = s.ReverseBlockMs,
            Width = 340,
        };
        _reverseSlider.ValueChanged += (_, _) =>
        {
            s.ReverseBlockMs = _reverseSlider.Value;
            _app.ApplyFilterSettings();
            UpdateLabels();
        };
        layout.Controls.Add(_reverseSlider, 0, 2);
        layout.SetColumnSpan(_reverseSlider, 2);

        layout.Controls.Add(new Label
        {
            Text = "Higher = stronger filtering, but a quick genuine change of direction takes longer to register.",
            AutoSize = true,
            MaximumSize = new Size(360, 0),
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(3, 0, 3, 12),
        }, 0, 3);
        layout.SetColumnSpan(layout.GetControlFromPosition(0, 3)!, 2);

        _sameDirCheck = new CheckBox
        {
            Text = "Drop double-steps (same direction) within (ms):",
            AutoSize = true,
            Checked = s.SameDirEnabled,
            Anchor = AnchorStyles.Left,
        };
        _sameDirValue = new NumericUpDown
        {
            Minimum = FilterDefaults.SameDirBlockMinMs,
            Maximum = FilterDefaults.SameDirBlockMaxMs,
            Value = s.SameDirBlockMs,
            Width = 60,
            Enabled = s.SameDirEnabled,
            Anchor = AnchorStyles.Left,
        };
        _sameDirCheck.CheckedChanged += (_, _) =>
        {
            s.SameDirEnabled = _sameDirCheck.Checked;
            _sameDirValue.Enabled = _sameDirCheck.Checked;
            _app.ApplyFilterSettings();
        };
        _sameDirValue.ValueChanged += (_, _) =>
        {
            s.SameDirBlockMs = (int)_sameDirValue.Value;
            _app.ApplyFilterSettings();
        };
        layout.Controls.Add(_sameDirCheck, 0, 4);
        layout.Controls.Add(_sameDirValue, 1, 4);

        layout.Controls.Add(new Label
        {
            Text = "Ignore the extra step after a bounce within (ms, 0 = off):",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
        }, 0, 5);
        _postGhostValue = new NumericUpDown
        {
            Minimum = FilterDefaults.PostGhostBlockMinMs,
            Maximum = FilterDefaults.PostGhostBlockMaxMs,
            Value = s.PostGhostBlockMs,
            Width = 60,
            Anchor = AnchorStyles.Left,
        };
        _postGhostValue.ValueChanged += (_, _) =>
        {
            s.PostGhostBlockMs = (int)_postGhostValue.Value;
            _app.ApplyFilterSettings();
        };
        layout.Controls.Add(_postGhostValue, 1, 5);

        _blockedLabel = new Label { AutoSize = true, Margin = new Padding(3, 15, 3, 3) };
        layout.Controls.Add(_blockedLabel, 0, 6);
        layout.SetColumnSpan(_blockedLabel, 2);

        var calibrate = new Button { Text = "Calibrate my mouse…", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 12, 3, 3) };
        calibrate.Click += (_, _) => _app.ShowCalibration();
        layout.Controls.Add(calibrate, 0, 7);
        layout.SetColumnSpan(calibrate, 2);

        var reset = new Button { Text = "Reset defaults", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 12, 3, 3) };
        reset.Click += (_, _) =>
        {
            _reverseSlider.Value = FilterDefaults.ReverseBlockMs;
            _sameDirValue.Value = FilterDefaults.SameDirBlockMs;
            _sameDirCheck.Checked = false;
            _postGhostValue.Value = FilterDefaults.PostGhostBlockMs;
        };
        var close = new Button { Text = "Close", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 12, 3, 3) };
        close.Click += (_, _) => Close();
        layout.Controls.Add(reset, 0, 8);
        layout.Controls.Add(close, 1, 8);
        AcceptButton = close;
        CancelButton = close;

        Controls.Add(layout);

        _refresh = new System.Windows.Forms.Timer { Interval = 250 };
        _refresh.Tick += (_, _) => UpdateLabels();
        _refresh.Start();
        FormClosed += (_, _) => _refresh.Dispose();

        UpdateLabels();
    }

    public void RefreshEnabled() => UpdateLabels();

    /// <summary>Re-reads values after calibration changed them.</summary>
    public void ReloadValues()
    {
        var s = _app.Settings;
        _reverseSlider.Value = s.ReverseBlockMs;
        _sameDirValue.Value = s.SameDirBlockMs;
        _sameDirCheck.Checked = s.SameDirEnabled;
        _postGhostValue.Value = s.PostGhostBlockMs;
        UpdateLabels();
    }

    private void UpdateLabels()
    {
        _reverseValue.Text = $"{_reverseSlider.Value} ms";
        _blockedLabel.Text = $"Events blocked this session: {_app.Hook.BlockedCount:N0}";
        _statusLabel.Text = _app.Settings.Enabled
            ? "Filtering is ON"
            : "Filtering is OFF (hook removed; enable it from the tray menu)";
    }
}
