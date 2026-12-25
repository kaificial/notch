using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Serilog;
using Windows.UI.ViewManagement;

namespace Notch.App.Controls.Dots;

/// <summary>
/// Decides if dot animations get to run. Only when the system "Animation effects" setting is on and the control's
/// window is live. A window marks itself not live with <see cref="SetLive"/> when it's hidden or minimised (like the
/// notch while Hidden), and every dot control stops its compositor animations until it's back. UI thread only.
/// </summary>
public sealed class DotMotion
{
    private static DotMotion? _instance;

    private readonly UISettings _ui = new();
    private readonly DispatcherQueue _dispatcher;
    private readonly ConditionalWeakTable<XamlRoot, object> _paused = [];
    private int _pausedCount;

    private DotMotion()
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("DotMotion must be created on the UI thread.");
        AnimationsEnabled = _ui.AnimationsEnabled;
        _ui.AnimationsEnabledChanged += OnAnimationsEnabledChanged; // this gets raised on a background thread
    }

    /// <summary>The one shared instance (made the first time it's needed, on the UI thread).</summary>
    public static DotMotion Instance => _instance ??= new DotMotion();

    /// <summary>The system "Animation effects" setting. Off means loaders show a still, half-faded pattern.</summary>
    public bool AnimationsEnabled { get; private set; }

    /// <summary><see cref="AnimationsEnabled"/> or some window's liveness changed. Always on the UI thread.</summary>
    public event EventHandler? Changed;

    /// <summary>Should things in <paramref name="root"/> be animating?</summary>
    public bool IsLive(XamlRoot? root) => AnimationsEnabled && !IsPaused(root);

    /// <summary>
    /// True if <paramref name="root"/>'s window is hidden or minimised (nothing in there should tick).
    /// </summary>
    public bool IsPaused(XamlRoot? root) => root is not null && _paused.TryGetValue(root, out _);

    /// <summary>Marks what's in a window as live (shown) or paused (hidden/minimised).</summary>
    public void SetLive(XamlRoot? root, bool live)
    {
        if (root is null || live != IsPaused(root))
        {
            return; // nothing changed
        }

        if (live)
        {
            _paused.Remove(root);
            _pausedCount--;
        }
        else
        {
            _paused.AddOrUpdate(root, this);
            _pausedCount++;
        }

        Log.Information("Dot animations {State} for a window ({Paused} paused)", live ? "resumed" : "paused", _pausedCount);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnAnimationsEnabledChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args) =>
        _dispatcher.TryEnqueue(() =>
        {
            var enabled = _ui.AnimationsEnabled;
            if (enabled == AnimationsEnabled)
            {
                return;
            }

            AnimationsEnabled = enabled;
            Log.Information("Animation effects {State}: dot loaders {Mode}", enabled ? "on" : "off", enabled ? "animate" : "show static patterns");
            Changed?.Invoke(this, EventArgs.Empty);
        });
}
