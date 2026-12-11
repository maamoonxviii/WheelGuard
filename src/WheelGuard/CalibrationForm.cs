using WheelGuard.Core;

namespace WheelGuard;

/// <summary>
/// Guided mouse test: the user scrolls slowly DOWN, then UP. Raw wheel events are recorded
/// by the hook (before filtering), shown live with their classification, analysed, saved to
/// %APPDATA%\WheelGuard\calibrations, and recommended settings are offered.
/// </summary>
internal sealed class CalibrationForm : Form
{
    private const int TargetClicks = 25;

    private readonly MouseHook _hook;
    private readonly Label _title;
    private readonly Label _instructions;
    private readonly Label _progress;
    private readonly ProgressBar _bar;
    private readonly CalibrationReportView _view;
    private readonly Label _savedNote;
    private readonly FlowLayoutPanel _markPanel;
    private readonly Button _missed;
    private readonly Button _undo;
    private readonly List<uint> _marks = new();
    private readonly FlowLayoutPanel _buttons;
    private readonly Button _primary;
    private readonly Button _cancel;
    private readonly System.Windows.Forms.Timer _timer;

    private readonly List<CalibrationPhase> _phases = new();
    private int _phaseDirection; // -1 = down, +1 = up, 0 = not recording
    private int _shownEvents;
    private CalibrationResult? _result;
    private CalibrationRecord? _record;

    /// <summary>Set when the user clicked Apply.</summary>
    public CalibrationResult? AppliedResult { get; private set; }

    public CalibrationForm(MouseHook hook)
    {
        _hook = hook;

        Text = "WheelGuard - Calibrate my mouse";
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 600);
        MinimumSize = new Size(440, 480);
        Padding = new Padding(16);

        _title = new Label { Font = new Font(Font.FontFamily, 14, FontStyle.Bold), AutoSize = false, Dock = DockStyle.Top, Height = 40 };
        _instructions = new Label { AutoSize = false, Dock = DockStyle.Top, Height = 150 };
        _progress = new Label { Font = new Font(Font.FontFamily, 12, FontStyle.Bold), AutoSize = false, Dock = DockStyle.Top, Height = 32 };
        _bar = new ProgressBar { Dock = DockStyle.Top, Maximum = TargetClicks, Height = 22 };
        _view = new CalibrationReportView { Dock = DockStyle.Fill, Visible = false };

        _missed = new Button
        {
            Text = "Didn't register  (Space)",
            AutoSize = true,
            Font = new Font(Font.FontFamily, 10, FontStyle.Bold),
            Padding = new Padding(8, 2, 8, 2),
        };
        _missed.Click += (_, _) => MarkMissed();
        _undo = new Button { Text = "Undo last mark", AutoSize = true, Enabled = false, Margin = new Padding(8, 6, 3, 3) };
        _undo.Click += (_, _) => UndoMark();
        _markPanel = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Visible = false, Padding = new Padding(0, 6, 0, 0) };
        _markPanel.Controls.Add(_missed);
        _markPanel.Controls.Add(_undo);
        _savedNote = new Label { Dock = DockStyle.Bottom, Height = 22, ForeColor = SystemColors.GrayText, AutoEllipsis = true };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 40 };
        _cancel = new Button { Text = "Cancel", AutoSize = true };
        _cancel.Click += (_, _) => Close();
        _primary = new Button { Text = "Start", AutoSize = true };
        _primary.Click += (_, _) => OnPrimary();
        buttons.Controls.Add(_cancel);
        buttons.Controls.Add(_primary);
        CancelButton = _cancel;

        _buttons = buttons;
        Controls.AddRange(DockOrder());

        _timer = new System.Windows.Forms.Timer { Interval = 100 };
        _timer.Tick += (_, _) => OnTick();
        FormClosed += (_, _) => { _timer.Dispose(); _hook.StopRecording(); };

        ShowIntro();
    }

    private void ShowIntro()
    {
        _phases.Clear();
        _phaseDirection = 0;
        _result = null;
        _record = null;
        _title.Text = "Let's measure your wheel";
        _instructions.Visible = true;
        _instructions.Height = 150;
        _instructions.Text =
            "This takes about a minute. You'll scroll slowly DOWN, then slowly UP, one notch at a time " +
            "(about two notches per second). WheelGuard records exactly what your mouse sends, before any " +
            "filtering, shows you each event as it arrives, and picks the settings that filter the bounces.\n\n" +
            "Keep the mouse pointer over this window while scrolling.";
        _progress.Visible = false;
        _bar.Visible = false;
        _markPanel.Visible = false;
        _view.Visible = false;
        _view.Clear();
        _view.SetSummary(null);
        _savedNote.Text = "";
        _primary.Text = "Start";
        _primary.Enabled = true;
        FixLayout();
    }

    private void OnPrimary()
    {
        if (_phaseDirection == 0 && _result == null)
        {
            StartPhase(-1);
        }
        else if (_result is { Sufficient: true })
        {
            AppliedResult = _result;
            if (_record != null)
            {
                _record.Applied = true;
                TrySave(_record);
            }
            Close();
        }
        else
        {
            ShowIntro(); // "Try again"
        }
    }

    private void StartPhase(int direction)
    {
        _phaseDirection = direction;
        _shownEvents = 0;
        string dir = direction < 0 ? "DOWN" : "UP";
        int step = direction < 0 ? 1 : 2;
        _title.Text = $"Step {step} of 2: scroll {dir}";
        _instructions.Height = 92;
        _instructions.Text =
            $"Scroll {dir} slowly, ONE notch at a time - about two notches per second. " +
            "Bounces are expected: they're what we're measuring.\n" +
            "If you turn the wheel and no green notch appears, press Space (or the button) once.";
        _marks.Clear();
        _undo.Enabled = false;
        _markPanel.Visible = true;
        FixLayout();
        _progress.Visible = true;
        _bar.Visible = true;
        _bar.Value = 0;
        _progress.Text = $"Notches: 0 / {TargetClicks}";
        _view.Visible = true;
        _view.SetSummary(null);
        _view.Clear(); // each step shows its own events; the result page shows both
        _view.AddHeader(CalibrationReportView.StepHeader(step, direction));
        _primary.Enabled = false;
        _hook.StartRecording();
        _timer.Start();
    }

    private void OnTick()
    {
        if (_phaseDirection == 0) return;
        var phase = CurrentPhase();
        var events = CalibrationAnalyzer.Classify(phase, CalibrationAnalyzer.IsHiRes(phase));

        // Classification of an event only depends on earlier events, so appending is safe.
        for (int i = _shownEvents; i < events.Count; i++)
            _view.AddEvent(events[i]);
        _shownEvents = events.Count;

        // Clicks you marked as missed still count as clicks you made.
        int clicks = events.Count(e => e.Kind == WheelEventKind.Notch) + _marks.Count;
        _bar.Value = Math.Min(clicks, TargetClicks);
        _progress.Text = $"Notches: {Math.Min(clicks, TargetClicks)} / {TargetClicks}";
        if (clicks < TargetClicks) return;

        _timer.Stop();
        _hook.StopRecording();
        _markPanel.Visible = false;
        _phases.Add(phase);
        if (_phaseDirection < 0)
            StartPhase(+1);
        else
            ShowResult();
    }

    /// <summary>Child order = docking order (index 0 docks last, so the Fill view must be first).</summary>
    private Control[] DockOrder() =>
        new Control[] { _view, _markPanel, _bar, _progress, _instructions, _title, _savedNote, _buttons };

    /// <summary>
    /// Showing a hidden control for the first time can move it in the child order, which breaks
    /// docking (the list then covers the counter). Re-apply the intended order on every page change.
    /// </summary>
    private void FixLayout()
    {
        SuspendLayout();
        var order = DockOrder();
        for (int i = 0; i < order.Length; i++)
            Controls.SetChildIndex(order[i], i);
        ResumeLayout(performLayout: true);
    }

    private CalibrationPhase CurrentPhase() =>
        new(_phaseDirection, _hook.GetRecording(), _marks.ToArray());

    /// <summary>Space anywhere in the window marks a missed click (instead of pressing a focused button).</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Space && _phaseDirection != 0)
        {
            MarkMissed();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void MarkMissed()
    {
        if (_phaseDirection == 0) return;
        _marks.Add(unchecked((uint)Environment.TickCount)); // same clock as the hook's event times
        _undo.Enabled = true;
        RenderLive();
    }

    private void UndoMark()
    {
        if (_marks.Count == 0) return;
        _marks.RemoveAt(_marks.Count - 1);
        _undo.Enabled = _marks.Count > 0;
        RenderLive();
    }

    private void RenderLive()
    {
        var phase = CurrentPhase();
        var events = CalibrationAnalyzer.Classify(phase, CalibrationAnalyzer.IsHiRes(phase));
        _view.RenderPhase(_phaseDirection < 0 ? 1 : 2, _phaseDirection, events, CalibrationAnalyzer.ExplainMisses(phase, events));
        _shownEvents = events.Count;
        OnTick();
    }

    private void ShowResult()
    {
        _phaseDirection = 0;
        _result = CalibrationAnalyzer.Analyze(_phases);
        _record = CalibrationRecord.Create(_phases, _result, DateTime.UtcNow);
        string? path = TrySave(_record);

        _progress.Visible = false;
        _bar.Visible = false;
        _instructions.Visible = false;
        _title.Text = _result.Sufficient ? "Done - here's what your mouse does" : "Not enough data";
        _view.ShowRecord(_record);
        _savedNote.Text = path != null
            ? "Saved - reopen any time from the tray: Last test results…"
            : "Could not save this test to disk.";
        _primary.Text = _result.Sufficient ? "Apply" : "Try again";
        _primary.Enabled = true;
        AcceptButton = _primary;
        FixLayout();
    }

    private static string? TrySave(CalibrationRecord record)
    {
        try { return CalibrationStore.Save(record, CalibrationStore.DefaultDirectory); }
        catch (Exception) { return null; } // never lose the on-screen result because of a disk problem
    }
}
