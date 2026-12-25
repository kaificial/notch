using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Media;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace Notch.App.Diagnostics;

/// <summary>
/// A hidden debug overlay (Ctrl+Alt+Shift+D): XAML frame rate, display refresh, DWM dropped frames and working set,
/// updated once a second. Nothing runs while it's hidden.
/// </summary>
/// <remarks>
/// The pill morphs on the compositor thread, so the XAML frame rate is only a stand-in for it. DWM's dropped-frame
/// counter tells you more about whether morph frames made it to the screen on time.
/// </remarks>
internal sealed partial class DebugOverlay(DispatcherQueue dispatcher, Action<string?> render, ILogger logger) : IDisposable
{
    private DispatcherQueueTimer? _timer;
    private int _frames;
    private ulong _lastDropped;
    private long _lastTick;

    public bool IsVisible => _timer is not null;

    public void Toggle()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            Show();
        }
    }

    private void Show()
    {
        _frames = 0;
        _lastTick = Stopwatch.GetTimestamp();
        _lastDropped = DwmTiming().Dropped;
        CompositionTarget.Rendering += OnRendering;

        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromSeconds(1);
        _timer.Tick += (_, _) => Update();
        _timer.Start();
        render("…");
    }

    private void Hide()
    {
        CompositionTarget.Rendering -= OnRendering;
        _timer?.Stop();
        _timer = null;
        render(null);
    }

    private void OnRendering(object? sender, object e) => _frames++;

    private void Update()
    {
        var now = Stopwatch.GetTimestamp();
        var fps = _frames / Stopwatch.GetElapsedTime(_lastTick, now).TotalSeconds;
        _frames = 0;
        _lastTick = now;

        var (hz, dropped) = DwmTiming();
        var droppedDelta = dropped >= _lastDropped ? dropped - _lastDropped : 0;
        _lastDropped = dropped;

        using var process = Process.GetCurrentProcess();
        var mb = process.WorkingSet64 / (1024.0 * 1024.0);

        render(string.Create(CultureInfo.InvariantCulture, $"{fps:0} fps · {hz:0} Hz · drop {droppedDelta} · {mb:0.0} MB"));
        LogSample(logger, fps, hz, droppedDelta, mb);
    }

    private static unsafe (double Hz, ulong Dropped) DwmTiming()
    {
        // HWND null = timing for the whole desktop (Windows 8.1+).
        var info = new Windows.Win32.Graphics.Dwm.DWM_TIMING_INFO { cbSize = (uint)sizeof(Windows.Win32.Graphics.Dwm.DWM_TIMING_INFO) };
        if (PInvoke.DwmGetCompositionTimingInfo(HWND.Null, &info).Failed)
        {
            return (0, 0);
        }

        var hz = info.rateRefresh.uiDenominator == 0 ? 0 : info.rateRefresh.uiNumerator / (double)info.rateRefresh.uiDenominator;
        return (hz, info.cFramesDropped);
    }

    public void Dispose() => Hide();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Overlay: {Fps:0} fps, {Hz:0} Hz, {Dropped} dropped, {WorkingSetMb:0.0} MB")]
    private static partial void LogSample(ILogger logger, double fps, double hz, ulong dropped, double workingSetMb);
}
