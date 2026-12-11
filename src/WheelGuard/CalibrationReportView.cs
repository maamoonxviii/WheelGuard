using WheelGuard.Core;

namespace WheelGuard;

/// <summary>
/// Summary text + colour-coded list of every recorded wheel event.
/// Used live during the test, on the result page, and in the "Last test results" viewer.
/// </summary>
internal sealed class CalibrationReportView : UserControl
{
    private sealed record Item(string Text, WheelEventKind? Kind, bool IsMark = false);

    private readonly TextBox _summary;
    private readonly Label _listTitle;
    private readonly ListBox _list;

    public CalibrationReportView()
    {
        _summary = new TextBox
        {
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Dock = DockStyle.Top,
            Height = 170,
            Visible = false,
        };
        _listTitle = new Label
        {
            Text = "What your mouse sent (newest at the bottom):",
            Dock = DockStyle.Top,
            Height = 26,
            TextAlign = ContentAlignment.BottomLeft,
        };
        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false,
            HorizontalScrollbar = true,
        };
        _list.ItemHeight = Math.Max(_list.Font.Height + 4, 18);
        _list.DrawItem += DrawItem;

        // Dock order: last added docks first.
        Controls.Add(_list);
        Controls.Add(_listTitle);
        Controls.Add(_summary);
    }

    public void Clear() => _list.Items.Clear();

    public void SetSummary(string? text)
    {
        _summary.Visible = text != null;
        _summary.Text = text ?? "";
    }

    public void AddHeader(string text) => Append(new Item(text, null));

    public void AddEvent(ClassifiedEvent e) => Append(new Item("   " + CalibrationAnalyzer.Describe(e), e.Kind));

    /// <summary>Rebuilds the live list for one step: events and "Didn't register" marks in time order.</summary>
    public void RenderPhase(int step, int direction, IReadOnlyList<ClassifiedEvent> events, IReadOnlyList<MissedClick> misses)
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            _list.Items.Add(new Item(StepHeader(step, direction), null));
            AddMerged(events.Select(e => (e.Sample.Time, new Item("   " + CalibrationAnalyzer.Describe(e), e.Kind))),
                      misses.Select(m => (m.Time, new Item("   " + CalibrationAnalyzer.Describe(m), null, IsMark: true))));
        }
        finally
        {
            _list.EndUpdate();
        }
        _list.TopIndex = Math.Max(0, _list.Items.Count - 1);
    }

    /// <summary>Adds events and marks interleaved by time (marks go after events at or before them).</summary>
    private void AddMerged(IEnumerable<(uint Time, Item Item)> events, IEnumerable<(uint Time, Item Item)> marks)
    {
        var pending = new Queue<(uint Time, Item Item)>(marks);
        foreach (var (t, item) in events)
        {
            while (pending.Count > 0 && unchecked((int)(t - pending.Peek().Time)) > 0)
                _list.Items.Add(pending.Dequeue().Item);
            _list.Items.Add(item);
        }
        while (pending.Count > 0)
            _list.Items.Add(pending.Dequeue().Item);
    }

    /// <summary>Shows a saved test: summary plus every event, grouped by step.</summary>
    public void ShowRecord(CalibrationRecord record)
    {
        SetSummary(record.Result.Summary);
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            int step = 1;
            foreach (var phase in record.Phases)
            {
                _list.Items.Add(new Item(StepHeader(step++, phase.ExpectedDirection), null));
                AddMerged(
                    phase.Events.Select(e => (e.Time, new Item("   " + e.Description,
                        Enum.TryParse<WheelEventKind>(e.Kind, out var k) ? k : (WheelEventKind?)null))),
                    (phase.Missed ?? new()).Select(m => (m.Time, new Item("   " + m.Description, null, IsMark: true))));
            }
        }
        finally
        {
            _list.EndUpdate();
        }
        _list.TopIndex = 0;
    }

    public static string StepHeader(int step, int direction) =>
        $"Step {step}: scrolling {(direction < 0 ? "DOWN" : "UP")}";

    private void Append(Item item)
    {
        _list.Items.Add(item);
        _list.TopIndex = Math.Max(0, _list.Items.Count - 1); // keep newest visible
    }

    private void DrawItem(object? sender, DrawItemEventArgs e)
    {
        e.DrawBackground();
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        var item = (Item)_list.Items[e.Index];
        bool selected = (e.State & DrawItemState.Selected) != 0;

        Color color = selected ? SystemColors.HighlightText : item.IsMark ? Color.FromArgb(0x15, 0x65, 0xC0) : item.Kind switch
        {
            null => SystemColors.ControlText,
            WheelEventKind.Notch or WheelEventKind.HiResPart or WheelEventKind.Zero => Color.FromArgb(0x1E, 0x7B, 0x34),
            WheelEventKind.Bounce => Color.FromArgb(0xC6, 0x28, 0x28),
            WheelEventKind.BounceExtra or WheelEventKind.DoubleStep => Color.FromArgb(0xB2, 0x5E, 0x00),
            WheelEventKind.StrayTick => Color.FromArgb(0x7B, 0x1F, 0xA2),
            _ => SystemColors.ControlText,
        };
        var font = item.Kind == null && !item.IsMark ? new Font(e.Font!, FontStyle.Bold) : e.Font!;
        try
        {
            TextRenderer.DrawText(e.Graphics, item.Text, font, e.Bounds, color,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        finally
        {
            if (!ReferenceEquals(font, e.Font)) font.Dispose();
        }
        e.DrawFocusRectangle();
    }
}
