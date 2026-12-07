using System.Windows.Media;
using System.Windows.Threading;

namespace PcHealth.Controls;

/// <summary>
/// How much the screen moves, set once at startup from the "drawing" setting:
/// gliding numbers and sliding charts, five gauge updates a second, the widget shadow,
/// and how often per-frame work runs (every screen frame, or a fixed number of frames a second).
/// </summary>
public static class Motion
{
    /// <summary>Numbers glide and charts slide; off = they jump to the new value.</summary>
    public static bool Smooth { get; set; } = true;
    /// <summary>Gauges and numbers follow the fast sampler (five times a second); off = once per normal update.</summary>
    public static bool Fast { get; set; } = true;
    /// <summary>Blurred shadow under the widget.</summary>
    public static bool Shadow { get; set; } = true;
    /// <summary>Frames a second for per-frame work and animations; 0 = every screen frame.</summary>
    public static int Fps { get; set; }

    private static EventHandler? _frame;
    private static DispatcherTimer? _timer;
    private static bool _running;

    /// <summary>
    /// Raised once a frame while anyone listens (at <see cref="Fps"/> when it is set).
    /// Listen only while something is moving: any listener keeps the window redrawing.
    /// </summary>
    public static event EventHandler Frame
    {
        add { _frame += value; Run(true); }
        remove { _frame -= value; if (_frame == null) Run(false); }
    }

    private static void Run(bool on)
    {
        if (on == _running) return;
        _running = on;
        if (Fps <= 0)
        {
            if (on) CompositionTarget.Rendering += Raise; else CompositionTarget.Rendering -= Raise;
            return;
        }
        if (_timer == null)
        {
            _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(1000.0 / Fps) };
            _timer.Tick += Raise;
        }
        if (on) _timer.Start(); else _timer.Stop();
    }

    private static void Raise(object? sender, EventArgs e) => _frame?.Invoke(sender, e);
}
