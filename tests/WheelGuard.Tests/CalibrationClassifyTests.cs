using WheelGuard.Core;
using Xunit;

namespace WheelGuard.Tests;

public class CalibrationClassifyTests
{
    private static CalibrationPhase Up(params (int delta, uint t)[] ev) =>
        new(1, ev.Select(e => new WheelSample(e.delta, e.t)).ToList());

    [Fact]
    public void ClassifiesEachEventKind()
    {
        var phase = Up(
            (120, 1000),   // notch
            (-120, 1012),  // bounce (wrong way, 12 ms after notch)
            (120, 1025),   // extra step after bounce (13 ms)
            (120, 1500),   // notch
            (120, 1508),   // double-step (8 ms)
            (-120, 2100),  // stray tick (592 ms after last up)
            (0, 2200),     // zero delta
            (120, 2600));  // notch

        var ev = CalibrationAnalyzer.Classify(phase, hiRes: false);

        Assert.Equal(new[]
        {
            WheelEventKind.Notch, WheelEventKind.Bounce, WheelEventKind.BounceExtra, WheelEventKind.Notch,
            WheelEventKind.DoubleStep, WheelEventKind.StrayTick, WheelEventKind.Zero, WheelEventKind.Notch,
        }, ev.Select(e => e.Kind));
        Assert.Equal(12, ev[1].GapMs);
        Assert.Equal(13, ev[2].GapMs);
        Assert.Equal(8, ev[4].GapMs);
        Assert.Equal(592, ev[5].GapMs);
        Assert.Equal(-1, ev[0].GapMs); // first event: nothing to measure against
    }

    [Fact]
    public void StrayTickBeforeAnyNotch_HasNoGap()
    {
        var ev = CalibrationAnalyzer.Classify(Up((-120, 1000), (120, 1400)), hiRes: false);
        Assert.Equal(WheelEventKind.StrayTick, ev[0].Kind);
        Assert.Equal(-1, ev[0].GapMs);
        Assert.Equal(WheelEventKind.Notch, ev[1].Kind);
    }

    [Fact]
    public void HiRes_SplitNotch_IsMarkedAsPart()
    {
        var ev = CalibrationAnalyzer.Classify(Up((30, 1000), (30, 1004), (30, 1008)), hiRes: true);
        Assert.Equal(new[] { WheelEventKind.Notch, WheelEventKind.HiResPart, WheelEventKind.HiResPart }, ev.Select(e => e.Kind));
    }

    [Fact]
    public void Describe_UsesArrowsAndPlainWords()
    {
        var ev = CalibrationAnalyzer.Classify(Up((120, 1000), (-120, 1012), (-120, 1700)), hiRes: false);
        Assert.Equal("↑ notch", CalibrationAnalyzer.Describe(ev[0]));
        Assert.Equal("↓ bounce (wrong way), 12 ms after a notch", CalibrationAnalyzer.Describe(ev[1]));
        Assert.Equal("↓ stray tick (wrong way), 700 ms after a notch", CalibrationAnalyzer.Describe(ev[2]));
    }
}
