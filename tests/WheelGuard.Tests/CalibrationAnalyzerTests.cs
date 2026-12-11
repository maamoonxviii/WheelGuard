using WheelGuard.Core;
using Xunit;

namespace WheelGuard.Tests;

public class CalibrationAnalyzerTests
{
    private const int Down = -1;
    private const int Up = 1;

    /// <summary>Builds a slow-scroll phase: one real notch every 400 ms, plus optional extra events per click.</summary>
    private static CalibrationPhase Phase(int dir, int clicks, Func<int, IEnumerable<(int offsetMs, int dir)>>? extras = null,
        uint start = 10_000, int delta = 120)
    {
        var samples = new List<WheelSample>();
        for (int i = 0; i < clicks; i++)
        {
            uint t = unchecked(start + (uint)(i * 400));
            samples.Add(new WheelSample(dir * delta, t));
            if (extras != null)
                foreach (var (off, d) in extras(i))
                    samples.Add(new WheelSample(d * delta, unchecked(t + (uint)off)));
        }
        return new CalibrationPhase(dir, samples);
    }

    private static CalibrationResult Run(params CalibrationPhase[] phases) => CalibrationAnalyzer.Analyze(phases);

    [Fact]
    public void CleanWheel_KeepsDefaults_NoDoubleStepFilter()
    {
        var r = Run(Phase(Down, 25), Phase(Up, 25));
        Assert.True(r.Sufficient);
        Assert.Equal(50, r.Clicks);
        Assert.Equal(0, r.Ghosts);
        Assert.Equal(0, r.DoubleSteps);
        Assert.Equal(FilterDefaults.ReverseBlockMs, r.ReverseBlockMs);
        Assert.False(r.SameDirEnabled);
        Assert.Equal(FilterDefaults.PostGhostBlockMs, r.PostGhostBlockMs);
    }

    [Fact]
    public void DownUpDownBounce_DetectsGhostsAndRepeats()
    {
        // every 3rd click: ghost UP at +12 ms, bounce-back DOWN at +25 ms
        var r = Run(
            Phase(Down, 24, i => i % 3 == 0 ? new[] { (12, Up), (25, Down) } : Array.Empty<(int, int)>()),
            Phase(Up, 24));
        Assert.True(r.Sufficient);
        Assert.Equal(48, r.Clicks);
        Assert.Equal(8, r.Ghosts);
        Assert.Equal(8, r.PostGhostRepeats);
        Assert.Equal(0, r.DoubleSteps);
        Assert.Equal(120, r.ReverseBlockMs);   // never below the default: max(120, 12*1.5+20)
        Assert.Equal(30, r.PostGhostBlockMs);  // ceil(13*1.5+10)
        Assert.False(r.SameDirEnabled);
    }

    [Fact]
    public void LateGhosts_WidenTheReverseWindow()
    {
        var r = Run(
            Phase(Down, 20, i => i % 5 == 0 ? new[] { (90, Up) } : Array.Empty<(int, int)>()),
            Phase(Up, 20));
        Assert.Equal(4, r.Ghosts);
        Assert.Equal(155, r.ReverseBlockMs);   // 90*1.5+20
    }

    [Fact]
    public void PureDoubleSteps_EnableSameDirFilter()
    {
        var r = Run(
            Phase(Down, 20, i => i % 4 == 0 ? new[] { (8, Down) } : Array.Empty<(int, int)>()),
            Phase(Up, 20, i => i % 4 == 0 ? new[] { (6, Up) } : Array.Empty<(int, int)>()));
        Assert.Equal(40, r.Clicks);
        Assert.Equal(10, r.DoubleSteps);
        Assert.True(r.SameDirEnabled);
        Assert.Equal(15, r.SameDirBlockMs);    // ceil(8*1.5+3)
    }

    [Fact]
    public void IsolatedGhost_FarFromAnyClick_IsReportedButIgnored()
    {
        var r = Run(
            Phase(Down, 20, i => i == 5 ? new[] { (350, Up) } : Array.Empty<(int, int)>()),
            Phase(Up, 20));
        Assert.Equal(0, r.Ghosts);
        Assert.Equal(1, r.IsolatedGhosts);
        Assert.Equal(FilterDefaults.ReverseBlockMs, r.ReverseBlockMs);
    }

    [Fact]
    public void TooFewClicks_IsInsufficient()
    {
        var r = Run(Phase(Down, 25), Phase(Up, 5));
        Assert.False(r.Sufficient);
        Assert.Contains("UP", r.Summary);
    }

    [Fact]
    public void HiResWheel_SmallDeltasPerNotch_NotMistakenForDoubleSteps()
    {
        // each notch arrives as 4 events of delta 30, 4 ms apart
        var r = Run(
            Phase(Down, 20, _ => new[] { (4, Down), (8, Down), (12, Down) }, delta: 30),
            Phase(Up, 20, _ => new[] { (4, Up), (8, Up), (12, Up) }, delta: 30));
        Assert.True(r.HiRes);
        Assert.Equal(40, r.Clicks);
        Assert.Equal(0, r.DoubleSteps);
        Assert.False(r.SameDirEnabled);
    }

    [Fact]
    public void TimestampsAcrossTickWraparound_AreHandled()
    {
        var r = Run(
            Phase(Down, 20, i => i % 2 == 0 ? new[] { (20, Up) } : Array.Empty<(int, int)>(), start: uint.MaxValue - 3000),
            Phase(Up, 20));
        Assert.Equal(40, r.Clicks);
        Assert.Equal(10, r.Ghosts);
        Assert.Equal(0, r.IsolatedGhosts);
    }

    [Fact]
    public void RecommendationsActuallyFilterTheRecordedBounces()
    {
        // End-to-end: the recommended settings, replayed through WheelFilter, leave exactly one step per click.
        var down = Phase(Down, 24, i => i % 2 == 0 ? new[] { (10, Up), (22, Down), (30, Up), (41, Down) } : Array.Empty<(int, int)>());
        var r = Run(down, Phase(Up, 24));

        var f = new WheelFilter
        {
            ReverseBlockMs = r.ReverseBlockMs,
            PostGhostBlockMs = r.PostGhostBlockMs,
            SameDirEnabled = r.SameDirEnabled,
            SameDirBlockMs = r.SameDirBlockMs,
        };
        int passedDown = 0, passedUp = 0;
        foreach (var s in down.Samples)
            if (f.Evaluate(WheelFilter.DirectionOf(s.Delta), s.Time))
            {
                if (s.Delta < 0) passedDown++; else passedUp++;
            }
        Assert.Equal(24, passedDown);
        Assert.Equal(0, passedUp);
    }
}
