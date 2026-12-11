using System.Text;

namespace WheelGuard.Core;

/// <summary>One raw wheel event recorded during calibration (before any filtering).</summary>
public readonly record struct WheelSample(int Delta, uint Time);

/// <summary>What one recorded wheel event turned out to be.</summary>
public enum WheelEventKind
{
    Notch,        // a real click in the intended direction
    Bounce,       // wrong direction, shortly after a notch (ghost reversal)
    BounceExtra,  // intended direction, shortly after a bounce (down-UP-down)
    DoubleStep,   // intended direction, shortly after a notch, no bounce involved
    HiResPart,    // part of one notch on a high-resolution wheel
    StrayTick,    // wrong direction, far from any notch
    Zero,         // zero delta
}

/// <summary>A classified event. GapMs = time since the event it was measured against (-1 = none).</summary>
public readonly record struct ClassifiedEvent(WheelSample Sample, WheelEventKind Kind, int GapMs);

/// <summary>
/// A calibration step in which the user scrolled slowly in one known direction.
/// Missed = times (same clock as WheelSample.Time) when the user pressed "Didn't register".
/// </summary>
public sealed record CalibrationPhase(int ExpectedDirection, IReadOnlyList<WheelSample> Samples, IReadOnlyList<uint>? Missed = null);

/// <summary>What happened to a click the user said didn't register.</summary>
public enum MissKind
{
    NothingSent,   // the mouse sent no event for it
    CameReversed,  // the mouse sent it as a lone wrong-direction tick
}

/// <summary>GapMs = for CameReversed, ms between the previous notch and the wrong-way tick (-1 = unknown).</summary>
public readonly record struct MissedClick(uint Time, MissKind Kind, int GapMs);

public sealed class CalibrationResult
{
    public bool Sufficient { get; init; }
    public bool HiRes { get; init; }
    public int Clicks { get; init; }
    public int Ghosts { get; init; }
    public int IsolatedGhosts { get; init; }
    public int PostGhostRepeats { get; init; }
    public int DoubleSteps { get; init; }
    public int MaxGhostGapMs { get; init; }
    public int MaxPostGhostGapMs { get; init; }
    public int MaxDoubleGapMs { get; init; }
    public int MarkedMisses { get; init; }
    public int MissesNothingSent { get; init; }
    public int MissesReversed { get; init; }
    public int ReversedUncovered { get; init; }

    public int ReverseBlockMs { get; init; } = FilterDefaults.ReverseBlockMs;
    public int PostGhostBlockMs { get; init; } = FilterDefaults.PostGhostBlockMs;
    public bool SameDirEnabled { get; init; }
    public int SameDirBlockMs { get; init; } = FilterDefaults.SameDirBlockMs;

    public string Summary { get; init; } = "";
}

/// <summary>
/// Turns a slow, known-direction scroll recording into filter settings.
///
/// Because the user scrolls slowly (real notches are hundreds of ms apart) and we know the
/// intended direction, every event can be classified:
///  - opposite direction, close to a real notch  -> ghost reversal  (sizes ReverseBlockMs)
///  - opposite direction, far from any notch      -> isolated ghost (reported; a time window can't fix it)
///  - same direction, shortly after a ghost       -> bounce-back step (sizes PostGhostBlockMs)
///  - same direction, shortly after a real notch  -> double-step     (enables the same-direction filter)
///  - same direction, otherwise                   -> a real click
/// </summary>
public static class CalibrationAnalyzer
{
    public const int MinClicksPerPhase = 10;
    /// <summary>Same-direction events closer than this to the previous one belong to the same physical click.</summary>
    public const int ExtraStepWindowMs = 80;
    /// <summary>Ghosts further than this from the last real notch are "isolated".</summary>
    public const int IsolatedGhostMs = 300;
    /// <summary>A "Didn't register" press can explain an event at most this long before it.</summary>
    public const int MissLookbackMs = 2500;
    /// <summary>A wrong-way event closer than this to a notch is that notch's bounce, not a separate click.</summary>
    public const int SeparateClickMinGapMs = 150;

    private sealed class Stats
    {
        public int Clicks, Ghosts, Isolated, Repeats, Doubles, MaxGhostGap, MaxRepeatGap, MaxDoubleGap;
    }

    /// <summary>Counts real clicks in the expected direction (used for the live counter in the wizard).</summary>
    public static int CountClicks(CalibrationPhase phase) => Scan(phase, IsHiRes(new[] { phase })).Clicks;

    public static CalibrationResult Analyze(IReadOnlyList<CalibrationPhase> phases)
    {
        bool hiRes = IsHiRes(phases);
        var perPhase = phases.Select(p => (phase: p, stats: Scan(p, hiRes))).ToList();
        var total = new Stats();
        foreach (var (_, s) in perPhase)
        {
            total.Clicks += s.Clicks;
            total.Ghosts += s.Ghosts;
            total.Isolated += s.Isolated;
            total.Repeats += s.Repeats;
            total.Doubles += s.Doubles;
            total.MaxGhostGap = Math.Max(total.MaxGhostGap, s.MaxGhostGap);
            total.MaxRepeatGap = Math.Max(total.MaxRepeatGap, s.MaxRepeatGap);
            total.MaxDoubleGap = Math.Max(total.MaxDoubleGap, s.MaxDoubleGap);
        }

        var misses = phases.SelectMany(p => ExplainMisses(p, Classify(p, hiRes))).ToList();
        int nothingSent = misses.Count(m => m.Kind == MissKind.NothingSent);
        var reversed = misses.Where(m => m.Kind == MissKind.CameReversed).ToList();
        // Widen the reverse window for reversed clicks, but only as far as is reasonable.
        var coverable = reversed.Where(m => m.GapMs >= 0 && NeededReverseMs(m.GapMs) <= FilterDefaults.ReverseBlockMaxMs).ToList();
        int uncovered = reversed.Count - coverable.Count;

        var shortPhases = perPhase.Where(x => x.stats.Clicks < MinClicksPerPhase).ToList();
        if (shortPhases.Count > 0 || phases.Count == 0)
        {
            string which = string.Join(" and ", shortPhases.Select(x => DirName(x.phase.ExpectedDirection)));
            return new CalibrationResult
            {
                Sufficient = false,
                HiRes = hiRes,
                Clicks = total.Clicks,
                MarkedMisses = misses.Count,
                MissesNothingSent = nothingSent,
                MissesReversed = reversed.Count,
                ReversedUncovered = uncovered,
                Summary = $"Not enough notches recorded while scrolling {which} (need at least {MinClicksPerPhase} each). " +
                          "Nothing was changed - please run the test again and scroll a bit longer.",
            };
        }

        // Reverse window: cover the slowest ghost seen with 50% margin, never below the default.
        int reverse = total.Ghosts > 0
            ? Math.Clamp(Ceil(total.MaxGhostGap * 1.5 + 20), FilterDefaults.ReverseBlockMs, FilterDefaults.ReverseBlockMaxMs)
            : FilterDefaults.ReverseBlockMs;
        if (coverable.Count > 0)
            reverse = Math.Max(reverse, coverable.Max(m => NeededReverseMs(m.GapMs)));

        // Post-bounce window: cover the slowest bounce-back seen; keep the harmless default otherwise.
        int postGhost = total.Repeats > 0
            ? Math.Clamp(Ceil(total.MaxRepeatGap * 1.5 + 10), 20, FilterDefaults.PostGhostBlockMaxMs)
            : FilterDefaults.PostGhostBlockMs;

        // Double-step filter caps fast scrolling, so only turn it on when it is really needed.
        bool sameDir = !hiRes && total.Doubles >= 2;
        int sameDirMs = sameDir
            ? Math.Clamp(Ceil(total.MaxDoubleGap * 1.5 + 3), FilterDefaults.SameDirBlockMinMs, 60)
            : FilterDefaults.SameDirBlockMs;

        var sb = new StringBuilder();
        sb.AppendLine($"Recorded {total.Clicks} real notches.");
        sb.AppendLine(total.Ghosts > 0
            ? $"- {total.Ghosts} bounce(s) in the wrong direction, up to {total.MaxGhostGap} ms after a notch."
            : "- No wrong-direction bounces.");
        if (total.Repeats > 0)
            sb.AppendLine($"- {total.Repeats} extra step(s) right after a bounce (down-UP-down pattern), up to {total.MaxRepeatGap} ms after it.");
        if (total.Doubles > 0 && !hiRes)
            sb.AppendLine($"- {total.Doubles} double-step(s) without a bounce, up to {total.MaxDoubleGap} ms apart.");
        if (total.Isolated > 0)
            sb.AppendLine($"- {total.Isolated} stray wrong-way tick(s) long after a notch.");
        if (hiRes)
            sb.AppendLine("- High-resolution wheel detected: double-step detection skipped.");
        if (misses.Count > 0)
        {
            int attempted = total.Clicks + misses.Count;
            sb.AppendLine($"- You marked {misses.Count} click(s) that didn't register ({100.0 * misses.Count / attempted:0}% of your clicks):");
            if (nothingSent > 0)
                sb.AppendLine($"    {nothingSent}: the mouse sent nothing at all. The wheel sensor missed them; " +
                              "no software can bring back a click that was never sent.");
            if (reversed.Count > 0)
            {
                int maxGap = reversed.Max(m => m.GapMs);
                sb.AppendLine($"    {reversed.Count}: the mouse sent them the WRONG way" +
                              (maxGap >= 0 ? $" (up to {maxGap} ms after the previous notch)." : "."));
                if (coverable.Count > 0)
                    sb.AppendLine($"    The reverse window was widened to {reverse} ms to block {(uncovered == 0 ? "these" : $"{coverable.Count} of them")}.");
                if (uncovered > 0)
                    sb.AppendLine($"    {uncovered} came too long after the previous notch to block without " +
                                  "making real direction changes noticeably slow.");
            }
            if (attempted > 0 && 100.0 * misses.Count / attempted >= 10)
                sb.AppendLine("    That many lost clicks points to a worn wheel sensor: cleaning it, or a warranty claim, is the real fix.");
        }
        sb.AppendLine();
        sb.AppendLine("Recommended settings:");
        sb.AppendLine($"- Block reversed notch within: {reverse} ms");
        sb.AppendLine($"- Ignore repeat after a bounce: {postGhost} ms");
        sb.AppendLine(sameDir ? $"- Double-step filter: ON, {sameDirMs} ms" : "- Double-step filter: OFF (not needed)");

        return new CalibrationResult
        {
            Sufficient = true,
            HiRes = hiRes,
            Clicks = total.Clicks,
            Ghosts = total.Ghosts,
            IsolatedGhosts = total.Isolated,
            PostGhostRepeats = total.Repeats,
            DoubleSteps = hiRes ? 0 : total.Doubles,
            MaxGhostGapMs = total.MaxGhostGap,
            MaxPostGhostGapMs = total.MaxRepeatGap,
            MaxDoubleGapMs = total.MaxDoubleGap,
            MarkedMisses = misses.Count,
            MissesNothingSent = nothingSent,
            MissesReversed = reversed.Count,
            ReversedUncovered = uncovered,
            ReverseBlockMs = reverse,
            PostGhostBlockMs = postGhost,
            SameDirEnabled = sameDir,
            SameDirBlockMs = sameDirMs,
            Summary = sb.ToString().TrimEnd(),
        };
    }

    /// <summary>Classifies every event of a phase. An event's kind depends only on earlier events.</summary>
    public static IReadOnlyList<ClassifiedEvent> Classify(CalibrationPhase phase, bool hiRes)
    {
        var list = new List<ClassifiedEvent>(phase.Samples.Count);
        int expected = Math.Sign(phase.ExpectedDirection);
        bool haveNotch = false, ghostPending = false;
        uint lastSame = 0, lastGhost = 0;

        foreach (var s in phase.Samples)
        {
            int dir = Math.Sign(s.Delta);
            if (dir == 0)
            {
                list.Add(new ClassifiedEvent(s, WheelEventKind.Zero, -1));
                continue;
            }

            if (dir != expected)
            {
                uint gap = haveNotch ? unchecked(s.Time - lastSame) : uint.MaxValue;
                if (gap > IsolatedGhostMs)
                {
                    list.Add(new ClassifiedEvent(s, WheelEventKind.StrayTick, haveNotch ? ClampGap(gap) : -1));
                }
                else
                {
                    list.Add(new ClassifiedEvent(s, WheelEventKind.Bounce, (int)gap));
                    ghostPending = true;
                    lastGhost = s.Time;
                }
                continue;
            }

            uint sinceGhost = unchecked(s.Time - lastGhost);
            uint sinceSame = unchecked(s.Time - lastSame);
            if (ghostPending && sinceGhost < ExtraStepWindowMs)
                list.Add(new ClassifiedEvent(s, WheelEventKind.BounceExtra, (int)sinceGhost));
            else if (haveNotch && sinceSame < ExtraStepWindowMs)
                // hi-res wheels split one notch into several small events: that's normal
                list.Add(new ClassifiedEvent(s, hiRes ? WheelEventKind.HiResPart : WheelEventKind.DoubleStep, (int)sinceSame));
            else
                list.Add(new ClassifiedEvent(s, WheelEventKind.Notch, haveNotch ? ClampGap(sinceSame) : -1));

            ghostPending = false;
            haveNotch = true;
            lastSame = s.Time;
        }
        return list;
    }

    /// <summary>One-line plain-language description, e.g. "↓ bounce (wrong way), 12 ms after a notch".</summary>
    public static string Describe(ClassifiedEvent e)
    {
        string arrow = e.Sample.Delta > 0 ? "↑" : e.Sample.Delta < 0 ? "↓" : "·";
        return e.Kind switch
        {
            WheelEventKind.Notch => $"{arrow} notch",
            WheelEventKind.Bounce => $"{arrow} bounce (wrong way), {e.GapMs} ms after a notch",
            WheelEventKind.BounceExtra => $"{arrow} extra step, {e.GapMs} ms after a bounce",
            WheelEventKind.DoubleStep => $"{arrow} double-step, {e.GapMs} ms after a notch",
            WheelEventKind.HiResPart => $"{arrow} part of the same notch (hi-res wheel)",
            WheelEventKind.StrayTick => e.GapMs >= 0
                ? $"{arrow} stray tick (wrong way), {e.GapMs} ms after a notch"
                : $"{arrow} stray tick (wrong way), before any notch",
            _ => $"{arrow} zero-size event",
        };
    }

    public static bool IsHiRes(CalibrationPhase phase) => IsHiRes(new[] { phase });

    /// <summary>
    /// Explains each "Didn't register" press. Only the most recent event before the press (within
    /// MissLookbackMs, and after the previous press) is considered. If it is a lone wrong-way tick,
    /// or a wrong-way event too late to be the previous notch's bounce, the click came reversed;
    /// otherwise the mouse sent nothing for it. Each event explains at most one press.
    /// </summary>
    public static IReadOnlyList<MissedClick> ExplainMisses(CalibrationPhase phase, IReadOnlyList<ClassifiedEvent> events)
    {
        var result = new List<MissedClick>();
        if (phase.Missed == null) return result;
        var claimed = new HashSet<int>();
        uint? prevMark = null;

        foreach (uint mark in phase.Missed)
        {
            int found = -1;
            for (int i = events.Count - 1; i >= 0; i--)
            {
                uint t = events[i].Sample.Time;
                int age = unchecked((int)(mark - t));
                if (age < 0) continue;                 // happened after the press
                if (age > MissLookbackMs) break;       // too old to be what the user noticed
                if (prevMark.HasValue && unchecked((int)(t - prevMark.Value)) <= 0) break; // already before the previous press

                var e = events[i];
                bool reversedClick = e.Kind == WheelEventKind.StrayTick ||
                                     (e.Kind == WheelEventKind.Bounce && e.GapMs >= SeparateClickMinGapMs);
                if (reversedClick && !claimed.Contains(i))
                    found = i;
                break; // only the most recent event counts
            }

            if (found >= 0)
            {
                claimed.Add(found);
                result.Add(new MissedClick(mark, MissKind.CameReversed, events[found].GapMs));
            }
            else
            {
                result.Add(new MissedClick(mark, MissKind.NothingSent, -1));
            }
            prevMark = mark;
        }
        return result;
    }

    public static string Describe(MissedClick m) => m.Kind == MissKind.NothingSent
        ? "\u270B you: didn't register \u2192 the mouse sent nothing"
        : m.GapMs >= 0
            ? $"\u270B you: didn't register \u2192 it came the wrong way ({m.GapMs} ms after a notch)"
            : "\u270B you: didn't register \u2192 it came the wrong way";

    private static int NeededReverseMs(int gapMs) => (int)Math.Ceiling(gapMs * 1.15 + 20);

    private static Stats Scan(CalibrationPhase phase, bool hiRes)
    {
        var st = new Stats();
        foreach (var e in Classify(phase, hiRes))
        {
            switch (e.Kind)
            {
                case WheelEventKind.Notch: st.Clicks++; break;
                case WheelEventKind.StrayTick: st.Isolated++; break;
                case WheelEventKind.Bounce:
                    st.Ghosts++;
                    st.MaxGhostGap = Math.Max(st.MaxGhostGap, e.GapMs);
                    break;
                case WheelEventKind.BounceExtra:
                    st.Repeats++;
                    st.MaxRepeatGap = Math.Max(st.MaxRepeatGap, e.GapMs);
                    break;
                case WheelEventKind.DoubleStep:
                    st.Doubles++;
                    st.MaxDoubleGap = Math.Max(st.MaxDoubleGap, e.GapMs);
                    break;
            }
        }
        return st;
    }

    private static int ClampGap(uint gap) => gap > int.MaxValue ? int.MaxValue : (int)gap;

    /// <summary>Most events smaller than a standard 120 notch => high-resolution wheel.</summary>
    public static bool IsHiRes(IReadOnlyList<CalibrationPhase> phases)
    {
        var sizes = phases.SelectMany(p => p.Samples).Select(s => Math.Abs(s.Delta)).Where(d => d > 0).ToList();
        if (sizes.Count == 0) return false;
        return sizes.Count(d => d < 120) * 2 > sizes.Count;
    }

    private static int Ceil(double v) => (int)Math.Ceiling(v);
    private static string DirName(int dir) => dir < 0 ? "DOWN" : "UP";
}
