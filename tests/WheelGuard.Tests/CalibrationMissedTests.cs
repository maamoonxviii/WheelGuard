using WheelGuard.Core;
using Xunit;

namespace WheelGuard.Tests;

/// <summary>The user presses "Didn't register" when a scroll click seemed to get lost.</summary>
public class CalibrationMissedTests
{
    private static CalibrationPhase UpPhase(IEnumerable<(int delta, uint t)> ev, params uint[] marks) =>
        new(1, ev.Select(e => new WheelSample(e.delta, e.t)).ToList(), marks);

    /// <summary>12 clean UP notches, 400 ms apart, starting at 10 000.</summary>
    private static List<(int, uint)> CleanUp(int n = 12) =>
        Enumerable.Range(0, n).Select(i => (120, (uint)(10_000 + i * 400))).ToList();

    private static IReadOnlyList<MissedClick> Explain(CalibrationPhase p) =>
        CalibrationAnalyzer.ExplainMisses(p, CalibrationAnalyzer.Classify(p, hiRes: false));

    [Fact]
    public void NoEventSinceLastNotch_MeansNothingWasSent()
    {
        var ev = CleanUp();
        var misses = Explain(UpPhase(ev, 10_000 + 11 * 400 + 900)); // pressed 900 ms after the last notch
        var m = Assert.Single(misses);
        Assert.Equal(MissKind.NothingSent, m.Kind);
    }

    [Fact]
    public void LoneWrongWayTickBeforePress_MeansClickCameReversed()
    {
        var ev = CleanUp();
        uint last = 10_000 + 11 * 400;
        ev.Add((-120, last + 350));                       // stray tick 350 ms after the last notch
        var m = Assert.Single(Explain(UpPhase(ev, last + 1200)));
        Assert.Equal(MissKind.CameReversed, m.Kind);
        Assert.Equal(350, m.GapMs);
    }

    [Fact]
    public void QuickBounceBeforePress_IsPartOfThePreviousClick_NotTheMissedOne()
    {
        var ev = CleanUp();
        uint last = 10_000 + 11 * 400;
        ev.Add((-120, last + 12));                        // ordinary bounce of the last notch
        var m = Assert.Single(Explain(UpPhase(ev, last + 1000)));
        Assert.Equal(MissKind.NothingSent, m.Kind);
    }

    [Fact]
    public void SlowBounceBeforePress_CountsAsReversedClick()
    {
        var ev = CleanUp();
        uint last = 10_000 + 11 * 400;
        ev.Add((-120, last + 220));                       // "bounce" by timing, but far too late to be the same click
        var m = Assert.Single(Explain(UpPhase(ev, last + 900)));
        Assert.Equal(MissKind.CameReversed, m.Kind);
        Assert.Equal(220, m.GapMs);
    }

    [Fact]
    public void EachTickExplainsOnlyOnePress()
    {
        var ev = CleanUp();
        uint last = 10_000 + 11 * 400;
        ev.Add((-120, last + 350));
        var misses = Explain(UpPhase(ev, last + 900, last + 1700));
        Assert.Equal(new[] { MissKind.CameReversed, MissKind.NothingSent }, misses.Select(x => x.Kind));
    }

    [Fact]
    public void TickOlderThanLookback_IsNotBlamed()
    {
        var ev = CleanUp();
        uint last = 10_000 + 11 * 400;
        ev.Add((-120, last + 350));
        var m = Assert.Single(Explain(UpPhase(ev, last + 350 + CalibrationAnalyzer.MissLookbackMs + 100)));
        Assert.Equal(MissKind.NothingSent, m.Kind);
    }

    [Fact]
    public void EventsAfterThePress_AreIgnored()
    {
        var ev = CleanUp(6);
        uint last = 10_000 + 5 * 400;
        ev.Add((-120, last + 2000));                      // happens after the press
        var m = Assert.Single(Explain(UpPhase(ev, last + 1000)));
        Assert.Equal(MissKind.NothingSent, m.Kind);
    }

    [Fact]
    public void Analyze_ReportsMisses_AndWidensReverseWindowForReversedClicks()
    {
        var down = new CalibrationPhase(-1, Enumerable.Range(0, 12).Select(i => new WheelSample(-120, (uint)(1000 + i * 400))).ToList());
        var ev = CleanUp();
        uint last = 10_000 + 11 * 400;
        ev.Add((-120, last + 350));
        var up = UpPhase(ev, last + 1200, last + 2400);   // one reversed, one nothing-sent

        var r = CalibrationAnalyzer.Analyze(new[] { down, up });

        Assert.Equal(2, r.MarkedMisses);
        Assert.Equal(1, r.MissesNothingSent);
        Assert.Equal(1, r.MissesReversed);
        Assert.Equal(423, r.ReverseBlockMs);              // ceil(350 * 1.15 + 20)
        Assert.Contains("didn't register", r.Summary);
        Assert.Contains("sent nothing", r.Summary);
        Assert.Contains("WRONG way", r.Summary);
    }

    [Fact]
    public void Analyze_ReversedClickTooFarApart_IsReportedButNotChased()
    {
        var down = new CalibrationPhase(-1, Enumerable.Range(0, 12).Select(i => new WheelSample(-120, (uint)(1000 + i * 400))).ToList());
        var ev = CleanUp();
        uint last = 10_000 + 11 * 400;
        ev.Add((-120, last + 900));                       // 900 ms: covering it would delay real reversals too much
        var r = CalibrationAnalyzer.Analyze(new[] { down, UpPhase(ev, last + 1500) });

        Assert.Equal(1, r.MissesReversed);
        Assert.Equal(1, r.ReversedUncovered);
        Assert.Equal(FilterDefaults.ReverseBlockMs, r.ReverseBlockMs);
    }

    [Fact]
    public void Store_RoundTripsMarks()
    {
        var down = new CalibrationPhase(-1, Enumerable.Range(0, 12).Select(i => new WheelSample(-120, (uint)(1000 + i * 400))).ToList());
        var ev = CleanUp();
        uint last = 10_000 + 11 * 400;
        ev.Add((-120, last + 350));
        var phases = new[] { down, UpPhase(ev, last + 1200) };
        var rec = CalibrationRecord.Create(phases, CalibrationAnalyzer.Analyze(phases), DateTime.UtcNow);

        var mark = Assert.Single(rec.Phases[1].Missed);
        Assert.Equal(last + 1200, mark.Time);
        Assert.Equal("CameReversed", mark.Kind);
        Assert.Contains("wrong way", mark.Description);
        Assert.Empty(rec.Phases[0].Missed);
    }
}
