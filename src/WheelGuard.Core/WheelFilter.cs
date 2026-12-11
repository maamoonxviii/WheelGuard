namespace WheelGuard.Core;

/// <summary>
/// Pure wheel-bounce filter. No Win32, no allocation, no locks: safe to call from a
/// low-level hook callback. Input is a direction (sign of the wheel delta) and a
/// millisecond timestamp (e.g. MSLLHOOKSTRUCT.time, which wraps every ~49.7 days).
///
/// Thread model: Evaluate() is called from one thread (the hook thread). The tuning
/// properties may be changed from another thread; int/bool writes are atomic and the
/// fields are volatile, so the hook just picks up the new value on the next event.
/// </summary>
public sealed class WheelFilter
{
    private volatile int _reverseBlockMs = FilterDefaults.ReverseBlockMs;
    private volatile bool _sameDirEnabled;
    private volatile int _sameDirBlockMs = FilterDefaults.SameDirBlockMs;

    private volatile int _postGhostBlockMs = FilterDefaults.PostGhostBlockMs;

    private bool _hasLast;
    private int _lastDirection;      // direction of the last ACCEPTED event
    private uint _lastActivity;      // last event seen in that direction (accepted or dropped)
    private uint _lastAccepted;      // last accepted event (for the double-step filter)
    private bool _ghostPending;      // a reversal was just blocked
    private uint _lastGhost;

    /// <summary>Block a reversal arriving within this many ms of the last event in the current direction.</summary>
    public int ReverseBlockMs
    {
        get => _reverseBlockMs;
        set => _reverseBlockMs = Math.Max(0, value);
    }

    /// <summary>Also drop a same-direction notch arriving within SameDirBlockMs (off by default).</summary>
    public bool SameDirEnabled
    {
        get => _sameDirEnabled;
        set => _sameDirEnabled = value;
    }

    public int SameDirBlockMs
    {
        get => _sameDirBlockMs;
        set => _sameDirBlockMs = Math.Max(0, value);
    }

    /// <summary>
    /// Post-bounce filter: after a ghost reversal is blocked, drop same-direction notches arriving
    /// within this many ms of the ghost (a worn encoder bounces down-UP-down). 0 = off.
    /// Only fires right after a bounce, so clean fast scrolling is never slowed.
    /// </summary>
    public int PostGhostBlockMs
    {
        get => _postGhostBlockMs;
        set => _postGhostBlockMs = Math.Max(0, value);
    }

    /// <summary>Converts a raw wheel delta (±120, or smaller steps on hi-res wheels) to -1/0/+1.</summary>
    public static int DirectionOf(int delta) => Math.Sign(delta);

    /// <summary>
    /// Returns true to let the event through, false to block it.
    /// Ghost reversals never change the reference direction, so a burst of ghosts can't
    /// "pull" the filter the wrong way. Unsigned subtraction handles tick wraparound.
    /// </summary>
    public bool Evaluate(int direction, uint timestampMs)
    {
        if (direction == 0)
            return true; // zero delta: nothing to judge, don't record it

        if (!_hasLast)
        {
            Accept(direction, timestampMs);
            return true;
        }

        if (direction != _lastDirection)
        {
            if (unchecked(timestampMs - _lastActivity) < (uint)_reverseBlockMs)
            {
                _ghostPending = true;
                _lastGhost = timestampMs;
                return false;
            }
            Accept(direction, timestampMs);
            return true;
        }

        // Same direction: the wheel is still moving this way, even if we drop the notch.
        _lastActivity = timestampMs;

        if (_ghostPending)
        {
            if (unchecked(timestampMs - _lastGhost) < (uint)_postGhostBlockMs)
                return false;
            _ghostPending = false;
        }

        if (_sameDirEnabled && unchecked(timestampMs - _lastAccepted) < (uint)_sameDirBlockMs)
            return false;

        _lastAccepted = timestampMs;
        return true;
    }

    private void Accept(int direction, uint timestampMs)
    {
        _hasLast = true;
        _lastDirection = direction;
        _lastActivity = timestampMs;
        _lastAccepted = timestampMs;
        _ghostPending = false;
    }

    /// <summary>Forget history (e.g. after re-enabling).</summary>
    public void Reset() => _hasLast = false;
}

public static class FilterDefaults
{
    public const int ReverseBlockMs = 120;
    public const int ReverseBlockMinMs = 30;
    public const int ReverseBlockMaxMs = 500;
    public const int SameDirBlockMs = 15;
    public const int SameDirBlockMinMs = 5;
    public const int SameDirBlockMaxMs = 100;
    public const int PostGhostBlockMs = 60;
    public const int PostGhostBlockMinMs = 0;   // 0 = off
    public const int PostGhostBlockMaxMs = 150;
}
