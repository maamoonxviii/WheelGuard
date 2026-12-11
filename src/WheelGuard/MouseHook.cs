using System.Runtime.InteropServices;
using WheelGuard.Core;

namespace WheelGuard;

/// <summary>
/// WH_MOUSE_LL hook running on a dedicated thread with its own message loop.
/// The callback only touches preallocated fields: no allocation, logging or UI work,
/// so it stays far below LowLevelHooksTimeout.
///
/// Watchdog: Windows silently removes a low-level hook that times out. A timer on the
/// hook thread compares the system's last-input tick with the last time our callback
/// ran; if input happened but our callback didn't see it, the hook is reinstalled.
/// (Keyboard input can cause a harmless spurious reinstall; it is rate-limited.)
/// </summary>
public sealed class MouseHook : IDisposable
{
    private readonly WheelFilter _filter;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;
    private readonly ManualResetEventSlim _started = new(false);

    // Kept in a field so the GC never collects the delegate while Windows holds a pointer to it.
    private readonly NativeMethods.LowLevelMouseProc _proc;

    // Calibration recording: preallocated buffer, written only by the hook thread.
    private readonly WheelSample[] _recording = new WheelSample[8192];
    private int _recordCount;
    private volatile bool _isRecording;

    private long _blockedCount;
    private volatile uint _lastCallbackTick;
    private uint _lastReinstallTick;
    private int _reinstallCount;

    private const uint WatchdogIntervalMs = 1000;
    private const uint WatchdogGraceMs = 500;
    private const uint ReinstallCooldownMs = 3000;

    public MouseHook(WheelFilter filter)
    {
        _filter = filter;
        _proc = HookCallback;
    }

    public long BlockedCount => Interlocked.Read(ref _blockedCount);
    public int ReinstallCount => Volatile.Read(ref _reinstallCount);
    public bool IsRunning => _thread != null;

    /// <summary>Starts recording raw (unfiltered) wheel events for calibration.</summary>
    public void StartRecording()
    {
        _isRecording = false;
        Volatile.Write(ref _recordCount, 0);
        _isRecording = true;
    }

    public void StopRecording() => _isRecording = false;

    /// <summary>Copy of the events recorded since StartRecording (call from any thread).</summary>
    public WheelSample[] GetRecording()
    {
        int n = Math.Min(Volatile.Read(ref _recordCount), _recording.Length);
        var copy = new WheelSample[n];
        Array.Copy(_recording, copy, n);
        return copy;
    }

    public void Start()
    {
        if (_thread != null) return;
        _started.Reset();
        _filter.Reset();
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = "WheelGuard hook",
            Priority = ThreadPriority.Highest, // keep the callback responsive when a game pegs the CPU
        };
        _thread.Start();
        _started.Wait();
    }

    /// <summary>Fully removes the hook and ends the thread. While stopped, WheelGuard touches no input at all.</summary>
    public void Stop()
    {
        var t = _thread;
        if (t == null) return;
        NativeMethods.PostThreadMessage(_threadId, NativeMethods.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        t.Join(2000);
        _thread = null;
    }

    public void Dispose() => Stop();

    private void ThreadMain()
    {
        _threadId = NativeMethods.GetCurrentThreadId();
        // Force creation of this thread's message queue before anyone posts to it.
        NativeMethods.PeekMessage(out _, IntPtr.Zero, 0, 0, NativeMethods.PM_NOREMOVE);
        Install();
        _started.Set();

        UIntPtr timerId = NativeMethods.SetTimer(IntPtr.Zero, UIntPtr.Zero, WatchdogIntervalMs, IntPtr.Zero);
        try
        {
            while (NativeMethods.GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == NativeMethods.WM_TIMER)
                    Watchdog();
                // No windows on this thread, so there is nothing to dispatch.
            }
        }
        finally
        {
            NativeMethods.KillTimer(IntPtr.Zero, timerId);
            Uninstall();
        }
    }

    private void Install()
    {
        IntPtr hMod = NativeMethods.GetModuleHandle(null);
        _hook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _proc, hMod, 0);
        _lastCallbackTick = NativeMethods.GetTickCount();
    }

    private void Uninstall()
    {
        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private void Watchdog()
    {
        uint now = NativeMethods.GetTickCount();
        var lii = new NativeMethods.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.LASTINPUTINFO>() };
        if (!NativeMethods.GetLastInputInfo(ref lii)) return;

        bool hookMissing = _hook == IntPtr.Zero;
        // Input arrived after our last callback (with some grace) => our hook probably got dropped.
        bool inputSinceCallback = unchecked((int)(lii.dwTime - _lastCallbackTick)) > (int)WatchdogGraceMs;
        bool cooledDown = unchecked(now - _lastReinstallTick) > ReinstallCooldownMs;

        if ((hookMissing || inputSinceCallback) && cooledDown)
        {
            Uninstall();
            Install();
            _lastReinstallTick = now;
            Interlocked.Increment(ref _reinstallCount);
        }
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            _lastCallbackTick = NativeMethods.GetTickCount();

            // Only vertical wheel is filtered. WM_MOUSEHWHEEL, buttons and movement pass untouched.
            if ((int)wParam == NativeMethods.WM_MOUSEWHEEL)
            {
                unsafe
                {
                    var info = (NativeMethods.MSLLHOOKSTRUCT*)lParam;
                    // Injected events (SendInput from other tools) are never touched.
                    if ((info->flags & NativeMethods.LLMHF_INJECTED) == 0)
                    {
                        short delta = (short)(info->mouseData >> 16); // hi-res wheels send deltas other than ±120
                        if (_isRecording)
                        {
                            int i = _recordCount;
                            if (i < _recording.Length)
                            {
                                _recording[i] = new WheelSample(delta, info->time); // struct write, no allocation
                                Volatile.Write(ref _recordCount, i + 1);
                            }
                        }
                        if (!_filter.Evaluate(WheelFilter.DirectionOf(delta), info->time))
                        {
                            Interlocked.Increment(ref _blockedCount);
                            return (IntPtr)1; // block: do not call CallNextHookEx
                        }
                    }
                }
            }
        }
        return NativeMethods.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }
}
