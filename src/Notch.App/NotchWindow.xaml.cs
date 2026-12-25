using Notch.App.Controls;
using Notch.App.Diagnostics;
using Notch.App.Hosting;
using Notch.App.Interop;
using Notch.App.ViewModels;
using Notch.Core.Layout;
using Notch.Core.Activities;
using Notch.Core.Manager;
using Notch.Core.Reactive;
using Notch.Core.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using System.ComponentModel;
using Windows.Win32;
using WinUIEx;
using WinUIEx.Messaging;

namespace Notch.App;

/// <summary>
/// The window the pill lives in: borderless, transparent, topmost, not in the taskbar or Alt+Tab, and a click never
/// activates it. It handles the Win32 side (placement, hit region, hooks, hotkeys), and the pill itself
/// (<see cref="NotchHost"/>) only draws. It turns raw input into intents for <see cref="NotchViewModel"/>, and shows,
/// hides and morphs the pill to match each snapshot from the manager.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "A Window is not IDisposable; fields are disposed in Closed.")]
public sealed partial class NotchWindow : Window
{
    private const int DebugOverlayHotkeyId = 0x4944; // "ID"
    private const int RegionAntialiasPx = 2;

    /// <summary>
    /// The grow spring goes ~2 % past its target, so the mid-morph hit/paint region leaves room for that.
    /// </summary>
    private const double MorphOvershoot = 1.04;

    private static T Token<T>(string key) => (T)Application.Current.Resources[key];
    private static readonly TimeSpan StartupTrimDelay = TimeSpan.FromSeconds(5);

    private readonly ILogger _logger;
    private readonly NotchViewModel _viewModel;
    private readonly nint _hwnd;
    private readonly DispatcherQueue _dispatcher;
    private readonly WindowMessageMonitor _messages;
    private readonly ForegroundWatcher _foreground;
    private readonly LowLevelInputHooks _inputHooks;
    private readonly DebugOverlay _overlay;
    private readonly GlobalHotkey? _overlayHotkey;
    private readonly SettingsService _settings;
    private readonly HotkeyService _hotkeys;
    private readonly NotchVisibility _visibility;
    private readonly ThemeService _theme;
    private readonly IDisposable _settingsSubscription;
#if DEBUG
    private readonly Debug.FakeActivityMenu _fakeMenu;
    private readonly List<GlobalHotkey> _fakeHotkeys = [];
#endif
    private MonitorSnapshot _monitor;
    private PillPlacement _placement;
    private PixelRect? _appliedWindow;
    private long _morphStarted;
    private bool _shown;

    // Hotkey focus (the notch only takes focus when a hotkey opened it). If the open hotkey brings up a permission or
    // question card, the card gets the keyboard, and the window that was in front gets focus back when it closes.
    private bool _focusOnOpen;
    private bool _tookFocus;
    private readonly ViewModels.MediaViewModel _media;
    private bool _cardWasOpen;
    private Windows.Win32.Foundation.HWND _restoreFocusTo;

    // Floating drag: where the pill and the cursor were at the press, whether the press turned into a drag, and the
    // live (unsaved) position while dragging.
    private (PixelRect Pill, System.Drawing.Point Cursor)? _dragStart;
    private bool _dragging;
    private FloatingPosition? _dragPosition;

    public NotchWindow(
        ILogger<NotchWindow> logger,
        NotchViewModel viewModel,
        SettingsService settings,
        HotkeyService hotkeys,
        ThemeService theme)
    {
        _logger = logger;
        _viewModel = viewModel;
        _settings = settings;
        _hotkeys = hotkeys;
        _theme = theme;
        InitializeComponent();

        _hwnd = this.GetWindowHandle();
        _dispatcher = DispatcherQueue;

        SystemBackdrop = new TransparentTintBackdrop(Colors.Transparent);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }

        AppWindow.IsShownInSwitchers = false;
        WindowStyler.ApplyNotchStyles(_hwnd);

        _messages = new WindowMessageMonitor(_hwnd);
        _messages.WindowMessageReceived += OnWindowMessage;

        Host.Initialize(App.Services.GetRequiredService<Views.NotchContentSelector>());
        Host.MorphStarting += OnMorphStarting;
        Host.MorphCompleted += OnMorphCompleted;
        Host.HoverStarted += (_, _) => _viewModel.Hover();
        Host.HoverEnded += (_, _) => _viewModel.HoverEnd();
        Host.Clicked += (_, _) => _viewModel.Click();
        _visibility = App.Services.GetRequiredService<NotchVisibility>();
        Host.HideRequested += (_, _) => _visibility.QuickHide();
        Host.Scrolled += (_, direction) => _viewModel.Scroll(direction);
        Host.SettingsRequested += (_, _) => _viewModel.OpenSettings();
        _media = App.Services.GetRequiredService<ViewModels.MediaViewModel>();
        Host.AttachMedia(_media);
        _media.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ViewModels.MediaViewModel.IsOn))
            {
                UpdateAlwaysShow();
            }
        };
        Host.AgentsRequested += (_, _) => _viewModel.OpenAgents();
        Host.ShowMascot = _settings.Current.Theme.ShowMascot;
        UpdateAlwaysShow();
        Host.DragArmed += OnDragArmed;
        Host.DragStarted += OnDragStarted;
        Host.DragMoved += OnDragMoved;
        Host.DragEnded += OnDragEnded;
        Host.IsDetachKeyDown = IsDetachKeyDown;
        Host.DetachHeld += OnDetachHeld;

        // Touchpad swipe: false at the end of the list, so the host rubber-bands.
        Host.SwipeHandler = _viewModel.Swipe;

        _theme.Changed += OnThemeChanged;
        Host.SetFill(_theme.PillColor);

        // The pill never has focus, so Esc and "click outside" come from low-level hooks, which are only there while
        // Expanded.
        _inputHooks = new LowLevelInputHooks(_dispatcher);
        _inputHooks.ClickedOutside += (_, _) => _viewModel.OutsideClick();
        _inputHooks.EscapePressed += (_, _) => _viewModel.Escape();

        _viewModel.PropertyChanged += OnViewModelPropertyChanged;

        _overlay = new DebugOverlay(_dispatcher, Host.SetDebugText, logger);
        _overlayHotkey = GlobalHotkey.TryRegisterCtrlAltShift(_hwnd, DebugOverlayHotkeyId, 'D');
        if (_overlayHotkey is null)
        {
            LogHotkeyFailed(_logger);
        }

        // You can change this one. The settings page does it through HotkeyService.
        _hotkeys.Attach(_hwnd, HotkeyGesture.Parse(_settings.Current.Hotkey), HotkeyGesture.Parse(_settings.Current.HideHotkey));

        _foreground = new ForegroundWatcher(_hwnd, logger);
        _foreground.FullscreenChanged += (_, _) => UpdateSuppression();
        _foreground.ForegroundChanged += (_, _) => UpdateSuppression();

        _settingsSubscription = _settings.Changes.Subscribe(new DelegateObserver<SettingsChange>(c =>
            _dispatcher.TryEnqueue(() => OnSettingsChanged(c))));

#if DEBUG
        _fakeMenu = App.Services.GetRequiredService<Debug.FakeActivityMenu>();
        for (var i = 0; i < _fakeMenu.Items.Count; i++)
        {
            var hotkey = GlobalHotkey.TryRegisterCtrlAltShift(_hwnd, Debug.FakeActivityMenu.FirstHotkeyId + i, _fakeMenu.Items[i].Key);
            if (hotkey is not null)
            {
                _fakeHotkeys.Add(hotkey);
            }
        }

        _fakeMenu.LogMenu();
#endif

        _monitor = TargetMonitor();
        Place(Host.CurrentSize, exactRegion: true);

        Closed += OnClosed;
    }

    /// <summary>
    /// Starts watching the foreground window and applies the current snapshot. The window only shows up when the
    /// manager says there's something to show, and it never takes focus from the app you're in.
    /// </summary>
    public void Start()
    {
        _foreground.Start();
        UpdateSuppression();
        Apply(_viewModel.Snapshot);

        // Just once: drop startup-only pages when things have settled (see MemoryTrim). Not a polling timer.
        var trim = _dispatcher.CreateTimer();
        trim.IsRepeating = false;
        trim.Interval = StartupTrimDelay;
        trim.Tick += (_, _) => MemoryTrim.TrimNow();
        trim.Start();

        LogStarted(_logger, _monitor.Scale);
    }

    // ---- Snapshots ----

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotchViewModel.Snapshot))
        {
            Apply(_viewModel.Snapshot);
        }
    }

    /// <summary>An agent's permission or question card is what's open.</summary>
    private static bool IsCardOpen(NotchSnapshot snapshot) =>
        snapshot.State == NotchState.Expanded
        && snapshot.Primary?.State is Notch.Core.Agents.IAgentState { Session.Pending: not null };

    /// <summary>A panel that gets the keyboard when a hotkey opens it: a card or the agent manager.</summary>
    private static bool IsFocusPanelOpen(NotchSnapshot snapshot) =>
        IsCardOpen(snapshot)
        || snapshot is { State: NotchState.Expanded, Primary.Kind: ActivityKind.AgentRoster };

    /// <summary>
    /// Even with nothing else to show, the notch stays on screen for the mascot, or if there's something to control.
    /// </summary>
    private void UpdateAlwaysShow() => _viewModel.SetAlwaysShow(_settings.Current.Theme.ShowMascot || _media.IsOn);

    private bool IsRequestCardOpen => IsCardOpen(_viewModel.Snapshot);

    /// <summary>
    /// Makes the window and pill match a snapshot: show/hide, morph, and the Esc/click-outside hooks.
    /// </summary>
    private void Apply(NotchSnapshot snapshot)
    {
        var focusPanelOpen = IsFocusPanelOpen(snapshot);
        var cardOpen = IsCardOpen(snapshot);
        if (!focusPanelOpen || (_cardWasOpen && !cardOpen))
        {
            _focusOnOpen = false;
            RestoreFocus(); // do this before hiding, so Windows doesn't pick some other window to activate
        }
        else if (_tookFocus && cardOpen && !_cardWasOpen)
        {
            _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, Host.FocusContent); // a card opened from its row in the list
        }

        _cardWasOpen = cardOpen;

        if (snapshot.State == NotchState.Hidden)
        {
            _inputHooks.Stop();
            Controls.Dots.DotMotion.Instance.SetLive(Host.XamlRoot, live: false); // dot loaders stop ticking
            Host.Present(NotchState.Hidden, snapshot.Primary); // stops content animations
            if (_shown)
            {
                _shown = false;
                Host.Retract(OnRetracted);
            }

            return;
        }

        Controls.Dots.DotMotion.Instance.SetLive(Host.XamlRoot, live: true);
        Host.SetMascotMood(_viewModel.MascotMood);
        Host.SetMascotVendor(_viewModel.MascotVendor);
        if (!_shown)
        {
            _shown = true;
            if (!AppWindow.IsVisible)
            {
                // Show up with the new activity's content (or the resting notch), and don't morph from the last one's.
                Host.Present(NotchState.Hidden, snapshot.Primary);
                Host.ResetTo(snapshot.State == NotchState.Resting ? NotchState.Resting : NotchState.Compact);
                _monitor = TargetMonitor();
                Replace();
                Host.TuckAway(); // Present below then grows it out of the edge
                ShowTopmost();
            }

            Host.Emerge(); // still sliding away, so it turns around from where it is
        }

        // Peek (a request coming through while hidden or in a fullscreen app) looks like Compact.
        Host.Present(snapshot.State == NotchState.Peek ? NotchState.Compact : snapshot.State, snapshot.Primary);
        UpdateDragEnabled();
        if (snapshot.State == NotchState.Expanded)
        {
            _inputHooks.Start(IsOnPill);
        }
        else
        {
            _inputHooks.Stop();
        }

        if (focusPanelOpen && _focusOnOpen)
        {
            _focusOnOpen = false;
            TakeFocus();
        }
    }

    /// <summary>The notch has slid out of sight, so hide the window, ready to come back as Compact.</summary>
    private void OnRetracted()
    {
        AppWindow.Hide();
        Host.ResetTo(NotchState.Compact);
        Host.TuckAway(); // do it now, so the last full-size frame doesn't flash up when the window shows again
    }

    // ---- Hotkey focus ----

    /// <summary>
    /// The open hotkey: remember which app is in front, so a card it opens can take the keyboard and give it back.
    /// </summary>
    private void OnOpenHotkey()
    {
        RememberFocusTarget();
        _focusOnOpen = true;
        _viewModel.Hotkey();
    }

    private void RememberFocusTarget()
    {
        var own = new Windows.Win32.Foundation.HWND(_hwnd);
        var foreground = PInvoke.GetForegroundWindow();
        if (foreground != own)
        {
            _restoreFocusTo = foreground; // already open and focused, so keep the original target
        }
    }

    /// <summary>A hotkey opened it, so become the foreground window and let the open panel have the keyboard.</summary>
    private void TakeFocus()
    {
        if (!PInvoke.SetForegroundWindow(new Windows.Win32.Foundation.HWND(_hwnd)))
        {
            LogFocusRefused(_logger);
            return;
        }

        _tookFocus = true;
        // The view might have been made for this snapshot and not be loaded yet, so focus once layout has run.
        _dispatcher.TryEnqueue(DispatcherQueuePriority.Low, Host.FocusContent);
    }

    /// <summary>Gives focus back to the window that was in front at the hotkey, but only if we still have it.</summary>
    private void RestoreFocus()
    {
        if (!_tookFocus)
        {
            return;
        }

        _tookFocus = false;
        var own = new Windows.Win32.Foundation.HWND(_hwnd);
        if (PInvoke.GetForegroundWindow() == own && !_restoreFocusTo.IsNull && PInvoke.IsWindow(_restoreFocusTo))
        {
            PInvoke.SetForegroundWindow(_restoreFocusTo);
        }
    }

    /// <summary>Shows without activating, and puts the window in the topmost band.</summary>
    /// <remarks>
    /// A quirk we saw with WinAppSDK 2.7: after AppWindow.Show(false), OverlappedPresenter.IsAlwaysOnTop says true but
    /// the HWND has no WS_EX_TOPMOST. AppWindow also undoes an outside SetWindowPos(HWND_TOPMOST) to match its own
    /// state. Turning IsAlwaysOnTop off and on after Show makes the presenter actually apply it.
    /// </remarks>
    private void ShowTopmost()
    {
        AppWindow.Show(activateWindow: false);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = false;
            presenter.IsAlwaysOnTop = true;
        }
    }

    // ---- Placement ----

    private bool IsFloating => _settings.Current.Placement.Mode == PlacementMode.Floating;

    /// <summary>
    /// Stuck to the monitor's top edge (y = 0), unless a taskbar/app bar has the top or the notch floats. Then it's a
    /// capsule 8 px below the work area.
    /// </summary>
    private bool IsNotch =>
        NotchGeometry.Resolve(_monitor.Bounds, _monitor.WorkArea, _settings.Current.Placement.Mode) == ShoulderMode.Notch;

    /// <summary>
    /// Where a pill of <paramref name="pillBox"/> size goes on the current monitor, docked or floating.
    /// </summary>
    private PillPlacement ComputePlacement(DipSize pillBox)
    {
        if (!IsFloating)
        {
            return IsNotch
                ? PillLayout.Dock(_monitor.Bounds, pillBox, _monitor.Scale, topGapDip: 0)
                : PillLayout.Dock(_monitor.WorkArea, pillBox, _monitor.Scale);
        }

        var position = _dragPosition
            ?? (_settings.Current.Placement.Floating.TryGetValue(_monitor.Id, out var saved) ? saved : null)
            ?? FloatingLayout.DefaultPosition(_monitor.WorkArea, _monitor.Scale);
        return FloatingLayout.Place(_monitor.WorkArea, position, pillBox, _monitor.Scale);
    }

    /// <summary>
    /// Moves the window so it holds a pill of <paramref name="pillBox"/> size where the placement mode says. With
    /// <paramref name="exactRegion"/> the hit region is the rounded pill (at rest), otherwise the whole pill box
    /// (mid-morph).
    /// </summary>
    private void Place(DipSize pillBox, bool exactRegion)
    {
        // The window is a fixed "canvas" with room for the largest pill, so a morph only changes the hit region and
        // never resizes the window. A resize reallocates the swap chain, and that's what made morphs flash and stutter.
        // It only moves when the canvas does (another monitor, a floating drag, a pill bigger than the canvas).
        var scale = _monitor.Scale;
        var canvas = new DipSize(
            Math.Max(Token<double>("CanvasPillWidth"), pillBox.Width),
            Math.Max(Token<double>("CanvasPillHeight"), pillBox.Height));
        var notch = IsNotch;
        _placement = IsFloating
            ? PillLayout.Canvas(ComputePlacement(pillBox), canvas, scale)
            : notch
                ? PillLayout.DockCanvas(_monitor.Bounds, pillBox, canvas, scale, topGapDip: 0)
                : PillLayout.DockCanvas(_monitor.WorkArea, pillBox, canvas, scale);

        // Tell the pill where it sits before the HWND moves, so it doesn't jump while layout catches up.
        var w = _placement.Window;
        var p = _placement.Pill;
        Host.SetShoulders(notch);
        Host.SetFrame(new PillFrame(w.Width / scale / 2, w.Height / scale, p.Y / scale, (w.Height - p.Bottom) / scale, _placement.GrowsUp));
        if (_appliedWindow != w)
        {
            _appliedWindow = w;
            WindowStyler.SetBounds(_hwnd, w);
        }

        var shoulderPx = (int)Math.Ceiling(Host.ShoulderRadius * scale);
        if (exactRegion)
        {
            // The GDI region has hard edges. Keep it a bit outside the shape so it doesn't cut into the notch's
            // anti-aliased edge (otherwise you get jagged corners). Clicks within those 2 px still hit the notch.
            var aa = RegionAntialiasPx / scale;
            var shape = new NotchShape(
                (p.Width / scale) + (2 * aa),
                (p.Height / scale) + (notch ? aa : 2 * aa),
                Host.CurrentRadius + aa,
                Host.ShoulderRadius);
            var originX = p.X - RegionAntialiasPx;
            var originY = notch ? p.Y : p.Y - RegionAntialiasPx;
            var outline = NotchGeometry.Outline(shape, scale)
                .Select(pt => (pt.X + originX, pt.Y + originY))
                .ToList();
            WindowStyler.SetHitRegion(_hwnd, outline);
        }
        else
        {
            // Mid-morph: the whole box both sizes need, widened for the shoulders.
            WindowStyler.SetHitRegion(_hwnd, new PixelRect(p.X - shoulderPx, p.Y, p.Width + (2 * shoulderPx), p.Height), 0);
        }
    }

    private void Replace() => Place(Host.CurrentSize, exactRegion: true);

    /// <summary>
    /// The monitor the user picked (setting <c>placement.monitor</c>). The notch stays there. Only the setting, a
    /// floating drag onto another monitor, or unplugging that monitor moves it.
    /// </summary>
    private MonitorSnapshot TargetMonitor() => MonitorPlacement.Chosen(_settings.Current.Placement.Monitor);

    private void OnMorphStarting(object? sender, MorphEventArgs e)
    {
        _morphStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        // The hit region while the springs run: both sizes, plus room for the grow spring's small overshoot.
        var union = PillLayout.Union(e.From, e.To);
        Place(new DipSize(union.Width * MorphOvershoot, union.Height * MorphOvershoot), exactRegion: false);
    }

    private void OnMorphCompleted(object? sender, MorphEventArgs e)
    {
        Place(e.To, exactRegion: true);
        var elapsedMs = System.Diagnostics.Stopwatch.GetElapsedTime(_morphStarted).TotalMilliseconds;
        LogMorph(_logger, e.State, elapsedMs);
    }

    // ---- Hit testing for the click-outside hook ----

    private bool IsOnPill(int screenX, int screenY)
    {
        // Hooks only run while Expanded, so the current size is the expanded one. This follows the outline (shoulders
        // and rounded corners), same shape as the hit region.
        var expanded = ComputePlacement(Host.CurrentSize);
        var scale = _monitor.Scale;
        var shape = new NotchShape(Host.CurrentSize.Width, Host.CurrentSize.Height, Host.CurrentRadius, Host.ShoulderRadius);
        var x = (screenX - expanded.Window.X - expanded.Pill.X) / scale;
        var y = (screenY - expanded.Window.Y - expanded.Pill.Y) / scale;
        return NotchGeometry.Contains(shape, x, y);
    }

    // ---- Floating drag (drag to move; snap to edges and center; saved per monitor) ----

    private void UpdateDragEnabled() => Host.IsDragEnabled = IsFloating && Host.State != NotchState.Expanded;

    /// <summary>The pill's rect on screen at the size it's heading for (not the bigger box we use mid-morph).</summary>
    private PixelRect PillOnScreen()
    {
        var placement = ComputePlacement(Host.CurrentSize);
        return new(placement.Window.X + placement.Pill.X, placement.Window.Y + placement.Pill.Y, placement.Pill.Width, placement.Pill.Height);
    }

    private void OnDragArmed(object? sender, EventArgs e)
    {
        PInvoke.GetCursorPos(out var cursor);
        _dragStart = (PillOnScreen(), cursor);
    }

    private void OnDragStarted(object? sender, EventArgs e)
    {
        _dragging = true;
        _viewModel.HoverEnd(); // no hover peek while you're carrying the pill
    }

    private void OnDragMoved(object? sender, EventArgs e)
    {
        if (!_dragging || _dragStart is not { } start)
        {
            return;
        }

        PInvoke.GetCursorPos(out var cursor);
        var moved = start.Pill with { X = start.Pill.X + cursor.X - start.Cursor.X, Y = start.Pill.Y + cursor.Y - start.Cursor.Y };

        // Follow the pill onto whichever monitor its center is over, since positions are per monitor.
        var monitor = MonitorPlacement.AtPoint(moved.X + (moved.Width / 2), moved.Y + (moved.Height / 2), _monitor);
        _monitor = monitor;
        _dragPosition = FloatingLayout.Snap(monitor.WorkArea, moved, monitor.Scale, snap: false);
        Replace();
    }

    private void OnDragEnded(object? sender, EventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;

        var pill = PillOnScreen();
        var monitor = MonitorPlacement.AtPoint(pill.X + (pill.Width / 2), pill.Y + (pill.Height / 2), _monitor);
        var snapped = FloatingLayout.Snap(monitor.WorkArea, pill, monitor.Scale);
        _dragStart = null;
        _dragPosition = null;
        _monitor = monitor;

        // Dropping it on another monitor means you're choosing that monitor. On the same one the setting stays as it
        // is, so "primary" still means primary and we still remember an unplugged choice.
        var moved = monitor.Handle != TargetMonitor().Handle;
        _settings.Update(s => s with
        {
            Placement = s.Placement with
            {
                Monitor = moved ? monitor.Id : s.Placement.Monitor,
                Floating = s.Placement.Floating.SetItem(monitor.Id, snapped),
            },
        });
        LogDragSaved(_logger, snapped.X, snapped.Y, monitor.Id);
        Replace();
    }

    // ---- Detach / re-attach (Ctrl + press-and-hold the pill) ----

    /// <summary>
    /// Ctrl is the detach modifier. The pill never has keyboard focus, so we read the global key state. A letter or
    /// Space would also get typed into the app in front.
    /// </summary>
    private static bool IsDetachKeyDown() =>
        (PInvoke.GetAsyncKeyState((int)Windows.Win32.UI.Input.KeyboardAndMouse.VIRTUAL_KEY.VK_CONTROL) & 0x8000) != 0;

    /// <summary>
    /// Docked: comes loose where the pill is and keeps following the cursor (the drop saves the floating position like
    /// a normal drag). Floating: snaps back to the top. Either way it's the same setting as Settings → Position.
    /// </summary>
    private void OnDetachHeld(object? sender, DetachHoldEventArgs e)
    {
        if (IsFloating)
        {
            _dragStart = null;
            _dragPosition = null;
            _settings.Update(s => s with { Placement = s.Placement with { Mode = PlacementMode.Docked } });
            e.ContinueAsDrag = false;
            LogAttached(_logger);
        }
        else
        {
            // Start floating exactly where the docked pill is, and the drag takes it from there (_dragStart was set at
            // the press).
            _dragPosition = FloatingLayout.Snap(_monitor.WorkArea, PillOnScreen(), _monitor.Scale, snap: false);
            _settings.Update(s => s with { Placement = s.Placement with { Mode = PlacementMode.Floating } });
            e.ContinueAsDrag = true;
            LogDetached(_logger);
        }

        UpdateDragEnabled();
        Replace();
    }

    // ---- Settings and environment ----

    private void OnSettingsChanged(SettingsChange change)
    {
        var (old, now) = (change.Old, change.New);
        if (!old.Placement.Equals(now.Placement))
        {
            if (old.Placement.Monitor != now.Placement.Monitor)
            {
                _monitor = TargetMonitor();
            }

            UpdateDragEnabled();
            Replace();
        }

        if (old.HideInFullscreen != now.HideInFullscreen || !old.ExcludedApps.Equals(now.ExcludedApps))
        {
            UpdateSuppression();
        }

        if (old.Theme.ShowMascot != now.Theme.ShowMascot)
        {
            Host.ShowMascot = now.Theme.ShowMascot;
            UpdateAlwaysShow();
        }
    }

    /// <summary>
    /// Hides the notch when a fullscreen app (if "hide in fullscreen" is on) or an excluded app is in front.
    /// </summary>
    private void UpdateSuppression()
    {
        var s = _settings.Current;
        _viewModel.FullscreenChanged(SuppressionPolicy.ShouldHide(_foreground.IsFullscreen, s.HideInFullscreen, _foreground.ForegroundExe, s.ExcludedApps));
    }

    private void OnThemeChanged(object? sender, EventArgs e) => Host.SetFill(_theme.PillColor);

    // ---- Window messages ----

    private void OnWindowMessage(object? sender, WindowMessageEventArgs e)
    {
        switch (e.Message.MessageId)
        {
            case PInvoke.WM_MOUSEACTIVATE when IsRequestCardOpen && !_tookFocus:
                // A permission or question card is open (not by hotkey) and the user clicked into it, say on an answer
                // box. They want to type, so let it activate, and give focus back to the previous app when the panel
                // closes.
                RememberFocusTarget();
                _tookFocus = true;
                e.Result = (nint)PInvoke.MA_ACTIVATE;
                e.Handled = true;
                break;

            case PInvoke.WM_MOUSEACTIVATE:
                // Clicking the pill should never take focus from the app you're typing in.
                e.Result = (nint)PInvoke.MA_NOACTIVATE;
                e.Handled = true;
                break;

            case PInvoke.WM_DPICHANGED:
                // Let WinUI rescale the XAML, then put the window where we want it (ignore the suggested rect).
                _dispatcher.TryEnqueue(() =>
                {
                    _monitor = _dragging ? MonitorPlacement.ForWindow(_hwnd) : TargetMonitor();
                    Replace();
                });
                break;

            case PInvoke.WM_DISPLAYCHANGE:
            case PInvoke.WM_SETTINGCHANGE when (uint)e.Message.WParam == (uint)Windows.Win32.UI.WindowsAndMessaging.SYSTEM_PARAMETERS_INFO_ACTION.SPI_SETWORKAREA:
                _dispatcher.TryEnqueue(() =>
                {
                    MonitorPlacement.ForgetDevices();
                    _monitor = TargetMonitor();
                    Replace();
                });
                break;

            case PInvoke.WM_HOTKEY when (int)e.Message.WParam == DebugOverlayHotkeyId:
                _overlay.Toggle();
                e.Handled = true;
                break;

            case PInvoke.WM_HOTKEY when (int)e.Message.WParam == HotkeyService.OpenHotkeyId:
                OnOpenHotkey();
                e.Handled = true;
                break;

            case PInvoke.WM_HOTKEY when (int)e.Message.WParam == HotkeyService.HideHotkeyId:
                _visibility.ToggleQuickHide();
                e.Handled = true;
                break;

#if DEBUG
            case PInvoke.WM_HOTKEY when _fakeMenu.Invoke((int)e.Message.WParam):
                e.Handled = true;
                break;
#endif
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _overlay.Dispose();
        _overlayHotkey?.Dispose();
        _hotkeys.Dispose();
        _settingsSubscription.Dispose();
        _theme.Changed -= OnThemeChanged;
#if DEBUG
        foreach (var hotkey in _fakeHotkeys)
        {
            hotkey.Dispose();
        }
#endif
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _inputHooks.Dispose();
        _foreground.Dispose();
        _messages.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Notch window started at scale {Scale}")]
    private static partial void LogStarted(ILogger logger, double scale);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Morph to {State} settled after {Ms:0} ms")]
    private static partial void LogMorph(ILogger logger, NotchState state, double ms);

    [LoggerMessage(Level = LogLevel.Information, Message = "Floating position saved: ({X}, {Y}) on {Monitor}")]
    private static partial void LogDragSaved(ILogger logger, double x, double y, string monitor);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notch detached from the top edge (now floating)")]
    private static partial void LogDetached(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Notch re-attached to the top edge (now docked)")]
    private static partial void LogAttached(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Windows refused to bring the notch forward for a hotkey panel; its input needs a click")]
    private static partial void LogFocusRefused(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ctrl+Alt+Shift+D is taken by another app; debug overlay hotkey unavailable")]
    private static partial void LogHotkeyFailed(ILogger logger);
}
