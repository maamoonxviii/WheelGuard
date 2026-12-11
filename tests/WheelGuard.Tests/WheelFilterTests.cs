using WheelGuard.Core;
using Xunit;

namespace WheelGuard.Tests;

public class WheelFilterTests
{
    private const int Down = -1;
    private const int Up = 1;

    private static WheelFilter NewFilter(int reverseMs = 120, bool sameDir = false, int sameDirMs = 15, int postGhostMs = 0) =>
        new() { ReverseBlockMs = reverseMs, SameDirEnabled = sameDir, SameDirBlockMs = sameDirMs, PostGhostBlockMs = postGhostMs };

    [Fact]
    public void NormalScrolling_SameDirection_AllAccepted()
    {
        var f = NewFilter();
        uint t = 1000;
        for (int i = 0; i < 50; i++, t += 8) // fast flick: a notch every 8 ms
            Assert.True(f.Evaluate(Down, t));
    }

    [Fact]
    public void FirstEventEver_IsAccepted()
    {
        Assert.True(NewFilter().Evaluate(Up, 0));
    }

    [Fact]
    public void GhostReversal_InsideWindow_IsBlocked()
    {
        var f = NewFilter();
        Assert.True(f.Evaluate(Down, 1000));
        Assert.True(f.Evaluate(Down, 1030));
        Assert.False(f.Evaluate(Up, 1040));   // the bounce
        Assert.True(f.Evaluate(Down, 1060));  // scrolling continues normally
    }

    [Fact]
    public void ManyGhostReversals_DuringContinuousScroll_AllBlocked()
    {
        var f = NewFilter();
        int blocked = 0;
        uint t = 0;
        for (int i = 0; i < 100; i++)
        {
            t += 25;
            Assert.True(f.Evaluate(Down, t));
            if (i % 3 == 0 && !f.Evaluate(Up, t + 5)) blocked++;
        }
        Assert.Equal(34, blocked);
    }

    [Fact]
    public void BlockedEvents_DoNotMoveTheReference()
    {
        // Ghosts must not "pull" the filter: the window stays anchored on the last ACCEPTED event.
        var f = NewFilter();
        Assert.True(f.Evaluate(Down, 1000));
        Assert.False(f.Evaluate(Up, 1100));
        Assert.True(f.Evaluate(Up, 1120)); // 120 ms after the last accepted Down
    }

    [Fact]
    public void RealReversal_AfterWindow_IsAccepted()
    {
        var f = NewFilter();
        Assert.True(f.Evaluate(Down, 1000));
        Assert.True(f.Evaluate(Up, 1000 + 120));
        Assert.True(f.Evaluate(Up, 1000 + 140));
    }

    [Fact]
    public void FastRealReversal_LosesOnlyTheNotchesInsideWindow()
    {
        // User scrolls down, then quickly flicks up at 20 ms per notch.
        var f = NewFilter();
        Assert.True(f.Evaluate(Down, 1000));
        var results = new List<bool>();
        for (uint t = 1020; t <= 1200; t += 20)
            results.Add(f.Evaluate(Up, t));
        // 1020..1100 (5 notches) are inside 120 ms; 1120 onward goes through.
        Assert.Equal(new[] { false, false, false, false, false, true, true, true, true, true }, results);
    }

    [Fact]
    public void ReverseWindow_IsConfigurable()
    {
        var f = NewFilter(reverseMs: 30);
        Assert.True(f.Evaluate(Down, 1000));
        Assert.False(f.Evaluate(Up, 1029));
        Assert.True(f.Evaluate(Up, 1030));
    }

    [Fact]
    public void SameDirFilter_Off_AllowsDoubleSteps()
    {
        var f = NewFilter(sameDir: false);
        Assert.True(f.Evaluate(Down, 1000));
        Assert.True(f.Evaluate(Down, 1001));
    }

    [Fact]
    public void SameDirFilter_On_DropsDoubleStep()
    {
        var f = NewFilter(sameDir: true, sameDirMs: 15);
        Assert.True(f.Evaluate(Down, 1000));
        Assert.False(f.Evaluate(Down, 1005)); // double-step
        Assert.True(f.Evaluate(Down, 1015));  // 15 ms after last accepted
        Assert.True(f.Evaluate(Down, 1040));
    }

    [Fact]
    public void SameDirFilter_DoesNotAffectReverseLogic()
    {
        var f = NewFilter(sameDir: true, sameDirMs: 15);
        Assert.True(f.Evaluate(Up, 1000));
        Assert.False(f.Evaluate(Down, 1050));
        Assert.True(f.Evaluate(Down, 1200));
    }

    [Fact]
    public void ZeroDirection_IsAccepted_AndNotRecorded()
    {
        var f = NewFilter();
        Assert.True(f.Evaluate(Down, 1000));
        Assert.True(f.Evaluate(0, 1500));
        Assert.False(f.Evaluate(Up, 1010)); // still compared with the Down at 1000
    }

    [Fact]
    public void TimerWraparound_GhostAcrossWrap_IsBlocked()
    {
        var f = NewFilter();
        uint nearMax = uint.MaxValue - 10;
        Assert.True(f.Evaluate(Down, nearMax));
        Assert.False(f.Evaluate(Up, 20)); // 31 ms later, after the 32-bit tick wrapped
    }

    [Fact]
    public void TimerWraparound_RealReversalAcrossWrap_IsAccepted()
    {
        var f = NewFilter();
        Assert.True(f.Evaluate(Down, uint.MaxValue - 50));
        Assert.True(f.Evaluate(Up, 200)); // 251 ms later
    }

    [Fact]
    public void TimerWraparound_SameDirFilterAcrossWrap()
    {
        var f = NewFilter(sameDir: true, sameDirMs: 15);
        Assert.True(f.Evaluate(Down, uint.MaxValue - 2));
        Assert.False(f.Evaluate(Down, 5));  // 8 ms later
        Assert.True(f.Evaluate(Down, 20));  // 23 ms later
    }

    [Fact]
    public void Reset_ForgetsHistory()
    {
        var f = NewFilter();
        Assert.True(f.Evaluate(Down, 1000));
        f.Reset();
        Assert.True(f.Evaluate(Up, 1010));
    }

    [Theory]
    [InlineData(120, 1)]
    [InlineData(-120, -1)]
    [InlineData(15, 1)]     // hi-res wheel fraction
    [InlineData(-8, -1)]
    [InlineData(240, 1)]    // accelerated / coalesced notches
    [InlineData(0, 0)]
    public void DirectionOf_UsesSignOfDelta(int delta, int expected)
    {
        Assert.Equal(expected, WheelFilter.DirectionOf(delta));
    }

    [Fact]
    public void HiResWheel_SmallDeltas_FilteredByDirection()
    {
        var f = NewFilter();
        Assert.True(f.Evaluate(WheelFilter.DirectionOf(-30), 1000));
        Assert.True(f.Evaluate(WheelFilter.DirectionOf(-30), 1004));
        Assert.False(f.Evaluate(WheelFilter.DirectionOf(30), 1008));
    }

    // ---- dropped notches still count as activity (bug: up/down returned with same-dir filter on) ----

    [Fact]
    public void DroppedSameDirNotch_StillExtendsReverseWindow()
    {
        var f = NewFilter(sameDir: true, sameDirMs: 20);
        Assert.True(f.Evaluate(Down, 1000));
        Assert.False(f.Evaluate(Down, 1010)); // double-step dropped, but the wheel is clearly still going down
        Assert.False(f.Evaluate(Up, 1125));   // 115 ms after the last Down seen -> ghost
    }

    // ---- post-bounce filter: down, UP(ghost), down -> the trailing down is the bounce ----

    [Fact]
    public void PostGhost_TrailingSameDirStep_IsDropped()
    {
        var f = NewFilter(postGhostMs: 60);
        Assert.True(f.Evaluate(Down, 1000));
        Assert.False(f.Evaluate(Up, 1010));   // ghost
        Assert.False(f.Evaluate(Down, 1020)); // bounce-back step
        Assert.False(f.Evaluate(Up, 1030));   // second ghost
        Assert.False(f.Evaluate(Down, 1040)); // second bounce-back
        Assert.True(f.Evaluate(Down, 1250));  // next real click
    }

    [Fact]
    public void PostGhost_WindowIsAnchoredOnTheGhost()
    {
        var f = NewFilter(postGhostMs: 60);
        Assert.True(f.Evaluate(Down, 1000));
        Assert.False(f.Evaluate(Up, 1010));
        Assert.True(f.Evaluate(Down, 1070)); // exactly 60 ms after the ghost
    }

    [Fact]
    public void PostGhost_Off_TrailingStepPasses()
    {
        var f = NewFilter(postGhostMs: 0);
        Assert.True(f.Evaluate(Down, 1000));
        Assert.False(f.Evaluate(Up, 1010));
        Assert.True(f.Evaluate(Down, 1020));
    }

    [Fact]
    public void PostGhost_DoesNotSlowCleanFastScrolling()
    {
        var f = NewFilter(postGhostMs: 60);
        for (uint t = 1000; t < 1400; t += 5)
            Assert.True(f.Evaluate(Down, t));
    }

    [Fact]
    public void PostGhost_RealReversalAfterWindow_IsNotAffected()
    {
        var f = NewFilter(postGhostMs: 60);
        Assert.True(f.Evaluate(Down, 1000));
        Assert.False(f.Evaluate(Up, 1050));  // inside reverse window
        Assert.True(f.Evaluate(Up, 1130));   // genuine reversal accepted
        Assert.True(f.Evaluate(Up, 1150));   // and continues (post-ghost state cleared)
    }
}
