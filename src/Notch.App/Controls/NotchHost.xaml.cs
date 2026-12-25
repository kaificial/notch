using System.Numerics;
using Notch.App.Views;
using Notch.Core.Activities;
using Notch.Core.Layout;
using Notch.Core.Manager;
using Notch.App.Controls.Dots;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace Notch.App.Controls;

/// <summary>What you get with a pill morph. Sizes are in DIPs.</summary>
public sealed class MorphEventArgs(NotchState state, DipSize from, DipSize to) : EventArgs
{
    public NotchState State { get; } = state;

    public DipSize From { get; } = from;

    public DipSize To { get; } = to;
}

/// <summary>
/// The detach gesture (modifier + press-and-hold) went through. The handler docks or undocks the notch, and sets
/// <see cref="ContinueAsDrag"/> if the pill should keep following the cursor until you let go.
/// </summary>
public sealed class DetachHoldEventArgs : EventArgs
{
    public bool ContinueAsDrag { get; set; }
}

/// <summary>
/// Where the pill sits inside the host, in DIPs: the host's horizontal center and height, and the gap above it (when it
/// grows down) or below it (when it grows up, floating near the bottom of the screen).
/// </summary>
public readonly record struct PillFrame(double HalfWidth, double Height, double TopInset, double BottomInset, bool GrowsUp);

/// <summary>
/// The black notch at the top edge. It morphs between Compact and Expanded with one Composition spring on width, height
/// and bottom radius, and stays anchored top-center. Every offset is an ExpressionAnimation of the animated size, so no
/// C# runs per frame. The activity view for the current state is laid out at its final size, faded in, and clipped to
/// the animated body. This view never calls Win32: the window listens to <see cref="MorphStarting"/> and
/// <see cref="MorphCompleted"/> and moves its own hit region.
/// </summary>
/// <remarks>
/// A <c>CompositionPath</c> can't change (you can swap it on a keyframe, but not spring it), so the notch is really
/// three shapes in one ShapeVisual. The body is a rounded rectangle whose top corners sit above y = 0 (off the window),
/// so you only see the bottom radius. Two fixed concave shoulders (Win2D <c>CanvasGeometry</c> paths) ride its top
/// corners by expression, and scale to 0 when the shape becomes a capsule (top taskbar, floating mode).
/// </remarks>
public sealed partial class NotchHost : UserControl
{
    private readonly Compositor _compositor;
    private readonly ShapeVisual _shapeVisual;
    private readonly CompositionRoundedRectangleGeometry _geometry;
    private readonly CompositionPropertySet _layout;
    private readonly CompositionColorBrush _fill;
    private readonly float _shoulder;
    private CompositionScopedBatch? _batch;
    private bool _notch = true;
    private PillFrame _frame;
    private int _morphGeneration;
    private NotchContentSelector? _content;
    private FrameworkElement? _view;
    private Activity? _primary;
    private DipSize _size;

    public NotchHost()
    {
        InitializeComponent();

        _compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        _shoulder = (float)Token<double>("NotchShoulderRadius");

        _layout = _compositor.CreatePropertySet();
        _layout.InsertScalar("HalfWidth", 0f);
        _layout.InsertScalar("Height", 0f);
        _layout.InsertScalar("TopInset", 0f);
        _layout.InsertScalar("BottomInset", 0f);
        _layout.InsertScalar("GrowsUp", 0f);
        _layout.InsertScalar("Notch", 1f); // 1 = stuck to the top edge (with shoulders), 0 = capsule

        // W, H and R (bottom radius) on the property set drive the shape, all on one spring (see Morph). The radius
        // never goes past half the height, so you can't catch a lumpy frame mid-morph. In notch mode the body is R
        // taller and starts R above y = 0, so its top corners are off the window and the top edge is flat against the
        // screen.
        _size = SizeFor(NotchState.Compact);
        _layout.InsertScalar("W", (float)_size.Width);
        _layout.InsertScalar("H", (float)_size.Height);
        _layout.InsertScalar("R", RadiusFor(NotchState.Compact));
        _geometry = _compositor.CreateRoundedRectangleGeometry();
        Bind(_geometry, nameof(CompositionRoundedRectangleGeometry.Size), "Vector2(layout.W, layout.H + Min(layout.R, layout.H / 2) * layout.Notch)");
        Bind(_geometry, nameof(CompositionRoundedRectangleGeometry.CornerRadius), "Vector2(Min(layout.R, layout.H / 2), Min(layout.R, layout.H / 2))");

        // X = HalfWidth - W / 2 keeps the body centered as it grows. Y pins the top edge (docked, or floating in the
        // upper half) or the bottom edge (floating near the bottom), minus the hidden top corners in notch mode.
        Bind(_geometry, nameof(CompositionRoundedRectangleGeometry.Offset),
            $"Vector2(layout.HalfWidth - layout.W / 2, {BodyTop} - Min(layout.R, layout.H / 2) * layout.Notch)");

        _fill = _compositor.CreateColorBrush(Token<Windows.UI.Color>("NotchFillColor"));
        var body = _compositor.CreateSpriteShape(_geometry);
        body.FillBrush = _fill;

        _shapeVisual = _compositor.CreateShapeVisual();
        _shapeVisual.Shapes.Add(body);
        _shapeVisual.Shapes.Add(CreateShoulder(right: false));
        _shapeVisual.Shapes.Add(CreateShoulder(right: true));
        ElementCompositionPreview.SetElementChildVisual(ShapeHost, _shapeVisual);

        // Content is clipped to the same (animated) body, so it never spills out mid-morph. ContentLayer and ShapeHost
        // both fill Root, so they share coordinates.
        ElementCompositionPreview.GetElementVisual(ContentLayer).Clip = _compositor.CreateGeometricClip(_geometry);
        ApplyFrame(new PillFrame(0, 0, 0, PillLayout.ShadowMarginDip, GrowsUp: false));

        _ = DotMotion.Instance; // create it on the UI thread, since AnimationsEnabled reads the system setting live through it
        Toolbar.Segments = ToolbarSegments;
        Toolbar.SelectionChanged += OnToolbarSelection;

        SizeChanged += (_, e) =>
        {
            _shapeVisual.Size = e.NewSize.ToVector2();
            _layout.InsertScalar("HalfWidth", (float)(e.NewSize.Width / 2));
            _layout.InsertScalar("Height", (float)e.NewSize.Height);
        };

        PointerEntered += (_, _) => HoverStarted?.Invoke(this, EventArgs.Empty);
        PointerExited += (_, _) => HoverEnded?.Invoke(this, EventArgs.Empty);
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += OnPointerCaptureLost;
        PointerWheelChanged += OnPointerWheelChanged;

        // Swiping moves the content inside the pill. The pill itself stays put, because the window region clips it.
        ElementCompositionPreview.SetIsTranslationEnabled(PillSlot, true);
        _swipeEnd = DispatcherQueue.CreateTimer();
        _swipeEnd.IsRepeating = false;
        _swipeEnd.Interval = TimeSpan.FromMilliseconds(Token<double>("SwipeGestureGapMs"));
        _swipeEnd.Tick += (_, _) => EndSwipe();

        // Detach gesture: the whole pill (shape + content) scales about its own center while the hold charges up.
        _rootVisual = ElementCompositionPreview.GetElementVisual(Root);
        Bind(_rootVisual, "CenterPoint", $"Vector3(layout.HalfWidth, {BodyTop} + layout.H / 2, 0)");
        _holdTimer = DispatcherQueue.CreateTimer();
        _holdTimer.IsRepeating = false;
        _holdTimer.Interval = TimeSpan.FromMilliseconds(Token<double>("DetachHoldMs"));
        _holdTimer.Tick += (_, _) => OnHoldElapsed();
    }

    /// <summary>
    /// The top edge of the body you can see (host DIPs). The top is fixed when it grows down, the bottom when it grows
    /// up.
    /// </summary>
    private const string BodyTop = "(layout.TopInset * (1 - layout.GrowsUp) + (layout.Height - layout.BottomInset - layout.H) * layout.GrowsUp)";

    /// <summary>
    /// "Animation effects" (system setting). We read it live, so turning it off works without a restart.
    /// </summary>
    private static bool AnimationsEnabled => DotMotion.Instance.AnimationsEnabled;

    private void Bind(CompositionObject target, string property, string expression)
    {
        var animation = _compositor.CreateExpressionAnimation(expression);
        animation.SetReferenceParameter("layout", _layout);
        target.StartAnimation(property, animation);
    }

    /// <summary>
    /// One concave shoulder (radius s): the filled corner between the screen edge and the body, meaning the s × s
    /// square minus the quarter curve <c>Q s 0</c>. It overlaps the body by half a pixel so you don't see a seam, rides
    /// the body's top corner by expression, and scales to 0 towards the body as the notch turns into a capsule.
    /// </summary>
    private CompositionSpriteShape CreateShoulder(bool right)
    {
        var s = _shoulder;
        const float seam = 0.5f;
        using var builder = new CanvasPathBuilder(CanvasDevice.GetSharedDevice());
        if (right)
        {
            // Local origin = body's top-right corner. M -seam 0 H s Q 0 0 0 s H -seam Z
            builder.BeginFigure(-seam, 0);
            builder.AddLine(s, 0);
            builder.AddQuadraticBezier(new Vector2(0, 0), new Vector2(0, s));
            builder.AddLine(-seam, s);
        }
        else
        {
            // Local origin = s left of the body's top-left corner. M 0 0 H s+seam V s H s Q s 0 0 0 Z
            builder.BeginFigure(0, 0);
            builder.AddLine(s + seam, 0);
            builder.AddLine(s + seam, s);
            builder.AddLine(s, s);
            builder.AddQuadraticBezier(new Vector2(s, 0), new Vector2(0, 0));
        }

        builder.EndFigure(CanvasFigureLoop.Closed);
        var geometry = _compositor.CreatePathGeometry(new CompositionPath(CanvasGeometry.CreatePath(builder)));
        var shape = _compositor.CreateSpriteShape(geometry);
        shape.FillBrush = _fill;
        shape.CenterPoint = right ? Vector2.Zero : new Vector2(s, 0); // pull back towards the body's corner
        Bind(shape, nameof(CompositionShape.Offset), right
            ? "Vector2(layout.HalfWidth + layout.W / 2, layout.TopInset)"
            : $"Vector2(layout.HalfWidth - layout.W / 2 - {s.ToString(System.Globalization.CultureInfo.InvariantCulture)}, layout.TopInset)");
        // They also shrink when the notch is lower than Compact, so they slide into the edge with it (Retract).
        var height = Token<double>("CompactHeight").ToString(System.Globalization.CultureInfo.InvariantCulture);
        var scale = $"layout.Notch * Clamp(layout.H / {height}, 0, 1)";
        Bind(shape, nameof(CompositionShape.Scale), $"Vector2({scale}, {scale})");
        return shape;
    }

    /// <summary>
    /// Notch (shoulders, flat top at y = 0) or capsule (top taskbar, floating)? The window decides from the monitor and
    /// placement mode, and sets <see cref="PillFrame.TopInset"/> to match (0 for the notch, the 8 px gap for the
    /// capsule).
    /// </summary>
    public void SetShoulders(bool notch)
    {
        if (notch == _notch)
        {
            return;
        }

        _notch = notch;
        _layout.StopAnimation("Notch");
        if (AnimationsEnabled && IsLoaded)
        {
            _layout.StartAnimation("Notch", Spring(notch ? 1f : 0f, (float)Token<double>("NotchSpringDampingRatio")));
        }
        else
        {
            _layout.InsertScalar("Notch", notch ? 1f : 0f);
        }
    }

    /// <summary>True when the shape is stuck to the top edge (shoulders out).</summary>
    public bool IsNotch => _notch;

    /// <summary>The shoulder radius in DIPs (0 for a capsule), for the window's hit region.</summary>
    public double ShoulderRadius => _notch ? _shoulder : 0;

    // ---- Expanded toolbar (Agents, media controls, gear) ----

    private static readonly IList<ToolbarSegment> ToolbarSegments = [new("Agents")];

    /// <summary>Someone picked the toolbar's Agents segment, so open the agent list.</summary>
    public event EventHandler? AgentsRequested;

    /// <summary>
    /// Selects the segment for what's on screen and stretches the toolbar across the body (we set visibility earlier).
    /// </summary>
    private void UpdateToolbar(NotchState state, double bodyWidth)
    {
        if (state != NotchState.Expanded || Toolbar.Visibility != Visibility.Visible)
        {
            return;
        }

        Toolbar.SelectedIndex = IsAgentsOpen ? 0 : -1; // it's a card, so you can pick Agents from here
        var margin = Token<Thickness>("ExpandedToolbarMargin");
        Toolbar.Width = Math.Max(0, bodyWidth - margin.Left - margin.Right);
    }

    private bool IsAgentsOpen => _primary?.Kind == ActivityKind.AgentRoster;

    private void OnToolbarSelection(object? sender, int index)
    {
        if (!IsAgentsOpen)
        {
            AgentsRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// A touchpad swipe wants to cycle (+1 next, -1 previous). Return false at the end of the list, and the content
    /// rubber-bands instead of moving on. The window sets this.
    /// </summary>
    public Func<int, bool>? SwipeHandler { get; set; }

    /// <summary>Someone clicked the gear in Expanded.</summary>
    public event EventHandler? SettingsRequested;

    /// <summary>
    /// The pill got pressed in floating mode, so a drag might be coming. The window notes where the cursor is now, so
    /// once the drag starts the pill tracks it exactly (no movement lost to the threshold).
    /// </summary>
    public event EventHandler? DragArmed;

    /// <summary>
    /// A drag went past the movement threshold (floating mode only). The window moves itself from the cursor.
    /// </summary>
    public event EventHandler? DragStarted;

    /// <summary>The pointer moved during a drag.</summary>
    public event EventHandler? DragMoved;

    /// <summary>The drag is over (let go, or lost capture).</summary>
    public event EventHandler? DragEnded;

    /// <summary>
    /// When true (floating mode, not Expanded), press-and-move drags the pill, and a click fires when you let go
    /// instead of when you press.
    /// </summary>
    public bool IsDragEnabled { get; set; }

    /// <summary>
    /// Is the detach modifier held right now? The window picks the key (the pill never has keyboard focus, so it reads
    /// the global key state). Null means the detach gesture is off.
    /// </summary>
    public Func<bool>? IsDetachKeyDown { get; set; }

    /// <summary>
    /// The modifier was down through a press-and-hold of DetachHoldMs (not Expanded). The window docks or undocks. The
    /// pill has already shown the hold charging, and plays the release when this returns.
    /// </summary>
    public event EventHandler<DetachHoldEventArgs>? DetachHeld;

    /// <summary>The pill is about to change size, so grow the window to fit both sizes now.</summary>
    public event EventHandler<MorphEventArgs>? MorphStarting;

    /// <summary>The spring settled, so shrink the window to the final size.</summary>
    public event EventHandler<MorphEventArgs>? MorphCompleted;

    /// <summary>The pointer moved onto the pill.</summary>
    public event EventHandler? HoverStarted;

    /// <summary>The pointer left the pill.</summary>
    public event EventHandler? HoverEnded;

    /// <summary>Someone clicked the pill.</summary>
    public event EventHandler? Clicked;

    /// <summary>A right-click on the pill (not while Expanded): get out of the way for a bit.</summary>
    public event EventHandler? HideRequested;

    /// <summary>One wheel notch over the pill: +1 for next (wheel down), -1 for previous (wheel up).</summary>
    public event EventHandler<int>? Scrolled;

    public NotchState State { get; private set; } = NotchState.Compact;

    /// <summary>The size the pill is at (or on its way to), in DIPs.</summary>
    public DipSize CurrentSize => _size;

    /// <summary>The bottom corner radius for this state, in DIPs (never more than half the height).</summary>
    public float CurrentRadius => (float)Math.Min(RadiusFor(State), _size.Height / 2);

    /// <summary>The size for each state, before we've measured its content.</summary>
    public static DipSize SizeFor(NotchState state) => state switch
    {
        NotchState.Expanded => new(Token<double>("ExpandedFallbackWidth"), Token<double>("ExpandedFallbackHeight")),
        _ => new(Token<double>("RestingMinWidth"), Token<double>("CompactHeight")),
    };

    /// <summary>The bottom radius R for each state: compact 19, expanded 32.</summary>
    public static float RadiusFor(NotchState state) =>
        (float)Token<CornerRadius>(state == NotchState.Expanded ? "ExpandedCornerRadius" : "CompactCornerRadius").TopLeft;

    /// <summary>Gives the pill its views. Call it once, before the first <see cref="Present"/>.</summary>
    public void Initialize(NotchContentSelector content)
    {
        _content = content;
        content.LayoutChanged += (_, _) =>
        {
            if (_view is not null)
            {
                Present(State, _primary);
            }
        };
    }

    /// <summary>
    /// Tells the pill where it sits in the host. The window calls this right before it resizes, so the pill doesn't
    /// jump for a frame while layout catches up.
    /// </summary>
    public void SetFrame(PillFrame frame) => ApplyFrame(frame);

    /// <summary>The pill's fill (style + theme). Set on the compositor, so it changes without another layout.</summary>
    public void SetFill(Windows.UI.Color color) => _fill.Color = color;

    private void ApplyFrame(PillFrame frame)
    {
        _frame = frame;
        _layout.InsertScalar("HalfWidth", (float)frame.HalfWidth);
        _layout.InsertScalar("Height", (float)frame.Height);
        _layout.InsertScalar("TopInset", (float)frame.TopInset);
        _layout.InsertScalar("BottomInset", (float)frame.BottomInset);
        _layout.InsertScalar("GrowsUp", frame.GrowsUp ? 1f : 0f);
        LayoutSlots();
    }

    /// <summary>How much height the toolbar row adds above the view (Expanded only).</summary>
    private double ToolbarOffset => Toolbar.Visibility == Visibility.Visible ? Token<double>("ExpandedToolbarOffset") : 0;

    /// <summary>
    /// Content is laid out at its final size, against the same edge the shape is anchored to. In Expanded the toolbar
    /// goes on top (8 px down) and the view starts below it.
    /// </summary>
    private void LayoutSlots()
    {
        var frame = _frame;
        var vertical = frame.GrowsUp ? VerticalAlignment.Bottom : VerticalAlignment.Top;
        var margin = frame.GrowsUp ? new Thickness(0, 0, 0, frame.BottomInset) : new Thickness(0, frame.TopInset, 0, 0);
        foreach (var element in new FrameworkElement[] { OutgoingContent, DebugText })
        {
            element.VerticalAlignment = vertical;
            element.Margin = margin;
        }

        var toolbar = ToolbarOffset;
        PillSlot.VerticalAlignment = vertical;
        PillSlot.Margin = frame.GrowsUp ? margin : new Thickness(0, frame.TopInset + toolbar, 0, 0);

        // Even when it grows up, the toolbar stays at the top of the body: final height above the bottom inset.
        var toolbarMargin = Token<Thickness>("ExpandedToolbarMargin");
        Toolbar.Margin = frame.GrowsUp
            ? new Thickness(0, Math.Max(0, frame.Height - frame.BottomInset - _size.Height) + toolbarMargin.Top, 0, 0)
            : new Thickness(0, frame.TopInset + toolbarMargin.Top, 0, 0);
    }

    /// <summary>
    /// Moves keyboard focus to where the current view wants to start, if it has a spot (only when a hotkey opened it).
    /// </summary>
    public void FocusContent() => (_view as IFocusableContentView)?.FocusDefault();

    /// <summary>Shows or hides the one-line debug text.</summary>
    public void SetDebugText(string? text)
    {
        DebugText.Text = text ?? string.Empty;
        DebugText.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>
    /// Shows <paramref name="primary"/> in <paramref name="state"/>: picks the view, sizes it, and morphs.
    /// </summary>
    public void Present(NotchState state, Activity? primary)
    {
        _primary = primary;
        if (state == NotchState.Hidden)
        {
            (_view as INotchContentView)?.SetShown(false);
            return;
        }

        Morph(state, ShowContent(state, primary, fade: true));
    }

    /// <summary>
    /// Jumps to <paramref name="state"/> with no animation. We use this while the window is hidden, so it's already the
    /// right size next time it shows up.
    /// </summary>
    public void ResetTo(NotchState state)
    {
        if (state == NotchState.Hidden)
        {
            return;
        }

        _morphGeneration++;
        _batch?.Dispose();
        _batch = null;
        State = state;
        DropExiting();
        _size = ShowContent(state, _primary, fade: false);
        (_view as INotchContentView)?.SetShown(false);
        if (_view is not null)
        {
            ResetContentVisual(_view);
        }

        SetShape(_size, RadiusFor(state));
    }

    /// <summary>
    /// Hiding: slides the notch into its edge while its content fades, then calls <paramref name="hidden"/>. If it's
    /// shown again before that (<see cref="Emerge"/>, <see cref="Present"/>), it turns around from wherever it is. With
    /// animations off it just hides.
    /// </summary>
    public void Retract(Action hidden)
    {
        IsHitTestVisible = false; // on its way out, so no hover or clicks
        var generation = ++_morphGeneration;
        _batch?.Dispose();
        _batch = null;
        if (!AnimationsEnabled)
        {
            hidden();
            return;
        }

        _size = TuckedSize();
        _batch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Shrink("W", (float)_size.Width);
        Shrink("H", 0);
        Shrink("R", 0);
        FadeTo(ContentLayer, 0, Ms("RetractFadeMs"));
        _batch.End();
        _batch.Completed += (_, _) =>
        {
            if (generation == _morphGeneration)
            {
                hidden();
            }
        };

        void Shrink(string name, float to)
        {
            var slide = _compositor.CreateScalarKeyFrameAnimation();
            slide.InsertKeyFrame(1f, to, _compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(0.2f, 1f)));
            slide.Duration = Ms("RetractMs");
            _layout.StartAnimation(name, slide);
        }
    }

    /// <summary>
    /// Showing: fades the content back in from wherever the fade got to. The next <see cref="Present"/> grows the
    /// shape.
    /// </summary>
    public void Emerge()
    {
        IsHitTestVisible = true;
        var visual = ElementCompositionPreview.GetElementVisual(ContentLayer);
        if (!AnimationsEnabled)
        {
            visual.StopAnimation(nameof(Visual.Opacity));
            visual.Opacity = 1;
            return;
        }

        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, 1f, ContentEasing());
        fade.DelayTime = Ms("ContentEnterDelayMs");
        fade.Duration = Ms("ContentEnterMs");
        visual.StartAnimation(nameof(Visual.Opacity), fade);
    }

    private DipSize TuckedSize() => new(_size.Width * Token<double>("AppearWidthFraction"), 0);

    /// <summary>
    /// Puts the notch where <see cref="Retract"/> would leave it, no animation, so it can grow back out. Does nothing
    /// with animations off, since it just appears then.
    /// </summary>
    public void TuckAway()
    {
        if (!AnimationsEnabled)
        {
            return;
        }

        _size = TuckedSize();
        SetShape(_size, 0);
        var visual = ElementCompositionPreview.GetElementVisual(ContentLayer);
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.Opacity = 0;
    }

    private void SetShape(DipSize size, float radius)
    {
        foreach (var name in new[] { "W", "H", "R" })
        {
            _layout.StopAnimation(name);
        }

        _layout.InsertScalar("W", (float)size.Width);
        _layout.InsertScalar("H", (float)size.Height);
        _layout.InsertScalar("R", radius);
    }

    // ---- Content ----

    /// <summary>Puts the right view in the pill and gives back the size the notch body needs.</summary>
    private DipSize ShowContent(NotchState state, Activity? primary, bool fade)
    {
        // Resting has no view, just the mascot in the middle (the slot is the only thing in PillSlot).
        var choice = state == NotchState.Resting
            ? new ContentChoice(null, 0, Token<double>("CompactHeight"))
            : _content?.Select(primary, state, s => (SizeFor(s).Width, SizeFor(s).Height))
                ?? new ContentChoice(null, SizeFor(state).Width, SizeFor(state).Height);

        // Show the toolbar before measuring the view, because it pushes the view down and adds to the height.
        var toolbarWasVisible = Toolbar.Visibility == Visibility.Visible;
        var slotWasVisible = Slot.Visibility == Visibility.Visible;
        Toolbar.Visibility = state == NotchState.Expanded ? Visibility.Visible : Visibility.Collapsed;
        LayoutSlots();

        if (!ReferenceEquals(choice.View, _view))
        {
            (_view as INotchContentView)?.SetShown(false);
            var outgoing = _view;
            var outgoingSize = new DipSize(PillContent.Width, PillContent.Height);
            PillContent.Child = null;

            // If a view is still fading out (a quick there-and-back), take it back before showing it again.
            if (choice.View is not null && ReferenceEquals(OutgoingContent.Child, choice.View))
            {
                DropExiting();
            }

            PillContent.Child = choice.View;
            _view = choice.View;
            if (fade && outgoing is not null)
            {
                Exit(outgoing, outgoingSize);
            }

            if (_view is not null)
            {
                if (fade)
                {
                    Enter(_view);
                }
                else
                {
                    ResetContentVisual(_view);
                }
            }
        }

        if (fade && !toolbarWasVisible && Toolbar.Visibility == Visibility.Visible)
        {
            Enter(Toolbar);
        }

        (_view as INotchContentView)?.SetShown(true);
        var size = MeasureContent(choice);
        var extra = UpdateSlot(state);
        var slotVisible = Slot.Visibility == Visibility.Visible;
        if (slotVisible && !slotWasVisible)
        {
            // Closing a card: the mascot and media controls wait for it to fade.
            if (fade)
            {
                Enter(Slot);
            }
            else
            {
                ResetContentVisual(Slot);
            }
        }
        else if (slotWasVisible && !slotVisible)
        {
            // Cleared while nobody can see it, so its first frame back isn't at full strength.
            var slot = ElementCompositionPreview.GetElementVisual(Slot);
            slot.StopAnimation(nameof(Visual.Opacity));
            slot.Opacity = 0;
        }

        if (state == NotchState.Expanded)
        {
            size = size with { Height = size.Height + ToolbarOffset };
        }
        else
        {
            // Same size whether it's resting, working or done, so only the content changes. The wings get whatever the
            // slot leaves.
            size = RestingSize();
            PillContent.Width = state == NotchState.Resting ? 0 : size.Width - extra;
        }

        UpdateToolbar(state, size.Width);
        return size;
    }

    // ---- Mascot ----

    private bool _showMascot = true;

    /// <summary>
    /// "Keep Claude on the notch". Off hides the mascot everywhere. The window sets this from settings.
    /// </summary>
    public bool ShowMascot
    {
        get => _showMascot;
        set
        {
            if (_showMascot != value)
            {
                _showMascot = value;
                if (_view is not null || State == NotchState.Resting)
                {
                    Present(State, _primary);
                }
            }
        }
    }

    private Notch.Core.Mascot.MascotMood _mood;
    private ViewModels.MediaViewModel? _media;
    private double _slotWidth;

    /// <summary>Sets what the mascot is up to (from <c>MascotMoodRules</c>). Both copies share it.</summary>
    public void SetMascotMood(Notch.Core.Mascot.MascotMood mood)
    {
        if (_mood == mood)
        {
            return;
        }

        _mood = mood;
        Mascot.Mood = mood;
        ToolbarMascot.Mood = mood;
        VendorMascot.Mood = mood;
        ToolbarVendorMascot.Mood = mood;
    }

    private Notch.Core.Agents.AgentVendor _vendor;

    /// <summary>
    /// Whose character gets the slot (from <c>MascotMoodRules.VendorFor</c>). Claude gets the mascot. Codex and Grok
    /// get their logo character in the same box, so the pill's size doesn't change.
    /// </summary>
    public void SetMascotVendor(Notch.Core.Agents.AgentVendor vendor)
    {
        if (_vendor == vendor)
        {
            return;
        }

        _vendor = vendor;
        VendorMascot.Vendor = vendor;
        ToolbarVendorMascot.Vendor = vendor;
        ShowCharacter(State);
    }

    private bool IsClaude => _vendor == Notch.Core.Agents.AgentVendor.Claude;

    /// <summary>
    /// Shows the mascot or the logo character, in the slot or the toolbar, for <paramref name="state"/>.
    /// </summary>
    private void ShowCharacter(NotchState state)
    {
        var slot = _showMascot ? Visibility.Visible : Visibility.Collapsed;
        var toolbar = _showMascot && state == NotchState.Expanded ? Visibility.Visible : Visibility.Collapsed;
        Mascot.Visibility = IsClaude ? slot : Visibility.Collapsed;
        VendorMascot.Visibility = IsClaude ? Visibility.Collapsed : slot;
        ToolbarMascot.Visibility = IsClaude ? toolbar : Visibility.Collapsed;
        ToolbarVendorMascot.Visibility = IsClaude ? Visibility.Collapsed : toolbar;
    }

    /// <summary>Puts the media controls beside the mascot. Call it once, after <see cref="Initialize"/>.</summary>
    public void AttachMedia(ViewModels.MediaViewModel media)
    {
        _media = media;
        SlotMedia.ViewModel = media;
        ToolbarMedia.ViewModel = media;
        media.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(media.IsOn) && (_view is not null || State == NotchState.Resting))
            {
                Present(State, _primary); // the controls change how wide the slot is
            }
        };
    }

    /// <summary>
    /// Places the slot (mascot + media controls) for <paramref name="state"/> and gives back the width it adds to the
    /// pill. That's 0 in Resting (the notch is sized around the slot instead) and in Expanded (both ride in the
    /// toolbar).
    /// </summary>
    private double UpdateSlot(NotchState state)
    {
        ShowCharacter(state);
        var media = _media?.IsOn == true ? Visibility.Visible : Visibility.Collapsed;
        SlotMedia.Visibility = media;
        ToolbarMedia.Visibility = media;

        var inSlot = state != NotchState.Expanded && (_showMascot || media == Visibility.Visible);
        Slot.Visibility = inSlot ? Visibility.Visible : Visibility.Collapsed;
        if (!inSlot)
        {
            _slotWidth = 0;
            return 0;
        }

        Slot.Margin = state == NotchState.Resting ? new Thickness(0) : Token<Thickness>("MascotSlotMargin");
        var mediaMargin = Token<Thickness>("MediaSlotMargin");
        SlotMedia.Margin = mediaMargin;
        MeasureSlot();
        if (state != NotchState.Resting)
        {
            return _slotWidth;
        }

        // Mascot at the left end, media controls at the right, and any spare width goes in between.
        var spare = Token<double>("RestingMinWidth") - (2 * Token<double>("RestingPadding")) - _slotWidth;
        if (_showMascot && media == Visibility.Visible && spare > 0)
        {
            SlotMedia.Margin = mediaMargin with { Left = mediaMargin.Left + spare };
            MeasureSlot();
        }

        return 0;
    }

    private void MeasureSlot()
    {
        Slot.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        _slotWidth = Math.Ceiling(Slot.DesiredSize.Width);
    }

    /// <summary>The resting notch: the slot plus padding on each side, but never narrower than the minimum.</summary>
    private DipSize RestingSize() =>
        new(Math.Max(Token<double>("RestingMinWidth"), _slotWidth + (2 * Token<double>("RestingPadding"))), Token<double>("CompactHeight"));

    private DipSize MeasureContent(ContentChoice choice)
    {
        PillContent.Width = choice.Width;
        if (choice.Height is { } fixedHeight)
        {
            PillContent.Height = fixedHeight;
            return new DipSize(choice.Width, fixedHeight);
        }

        var max = choice.MaxHeight ?? Token<double>("ExpandedMaxHeight");
        PillContent.Height = double.NaN;
        PillContent.Measure(new Size(choice.Width, max));
        var height = Math.Ceiling(PillContent.DesiredSize.Height);
        if (height < 1)
        {
            height = Token<double>("ExpandedFallbackHeight"); // can't measure it yet, the next layout change will fix it
        }

        height = Math.Min(height, max);
        PillContent.Height = height;
        return new DipSize(choice.Width, height);
    }

    // ---- Content motion ----
    // Old and new content are never both sharp. The old view moves to OutgoingContent (same place, same old size),
    // fades out in 90 ms, then comes off. The new one fades in and slides 6 px down from the top, starting 80 ms into
    // the morph. We never scale text. Its cards' dot fields sweep in once ("dot reveal"). All on the compositor. With
    // "Animation effects" off it's opacity only, 100 ms, no movement.

    private CompositionScopedBatch? _exitBatch;

    private void Enter(FrameworkElement view)
    {
        var visual = ElementCompositionPreview.GetElementVisual(view);
        ElementCompositionPreview.SetIsTranslationEnabled(view, true);
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.StopAnimation("Translation");
        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0f, 0f);
        fade.InsertKeyFrame(1f, 1f, ContentEasing());
        fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        if (!AnimationsEnabled)
        {
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            fade.Duration = Ms("ReducedMotionFadeMs");
            visual.StartAnimation(nameof(Visual.Opacity), fade);
            return;
        }

        fade.DelayTime = Ms("ContentEnterDelayMs");
        fade.Duration = Ms("ContentEnterMs");
        var rise = _compositor.CreateVector3KeyFrameAnimation();
        rise.InsertKeyFrame(0f, new Vector3(0, -(float)Token<double>("ContentEnterRise"), 0));
        rise.InsertKeyFrame(1f, Vector3.Zero, ContentEasing());
        rise.DelayTime = fade.DelayTime;
        rise.Duration = fade.Duration;
        rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        visual.StartAnimation(nameof(Visual.Opacity), fade);
        visual.StartAnimation("Translation", rise);

        foreach (var card in Descendants<NotchCard>(view))
        {
            card.Reveal(fade.DelayTime);
        }
    }

    private void Exit(FrameworkElement view, DipSize size)
    {
        DropExiting();
        OutgoingContent.Width = size.Width;
        OutgoingContent.Height = size.Height;
        OutgoingContent.Child = view;

        _exitBatch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        FadeTo(view, 0, Ms(AnimationsEnabled ? "ContentExitMs" : "ReducedMotionFadeMs"));
        var batch = _exitBatch;
        batch.End();
        batch.Completed += (_, _) =>
        {
            if (ReferenceEquals(_exitBatch, batch))
            {
                DropExiting();
            }
        };
    }

    private void FadeTo(UIElement element, float to, TimeSpan duration)
    {
        var fade = _compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(1f, to, to > 0 ? ContentEasing() : ExitEasing());
        fade.Duration = duration;
        ElementCompositionPreview.GetElementVisual(element).StartAnimation(nameof(Visual.Opacity), fade);
    }

    /// <summary>Takes off whatever is fading out and puts its visual back to normal for next time.</summary>
    private void DropExiting()
    {
        _exitBatch = null;
        if (OutgoingContent.Child is FrameworkElement old)
        {
            OutgoingContent.Child = null;
            ResetContentVisual(old);
        }
    }

    private static void ResetContentVisual(UIElement view)
    {
        // "Translation" doesn't exist until you enable it, and touching it before that throws E_INVALIDARG.
        ElementCompositionPreview.SetIsTranslationEnabled(view, true);
        var visual = ElementCompositionPreview.GetElementVisual(view);
        visual.StopAnimation(nameof(Visual.Opacity));
        visual.StopAnimation("Translation");
        visual.Opacity = 1;
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                yield return match;
                continue; // cards don't nest
            }

            foreach (var inner in Descendants<T>(child))
            {
                yield return inner;
            }
        }
    }

    private static TimeSpan Ms(string token) => TimeSpan.FromMilliseconds(Token<double>(token));

    /// <summary>Slows down hard: quick to start, long soft landing (an "expo out").</summary>
    private CubicBezierEasingFunction ContentEasing() =>
        _compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

    /// <summary>Exits speed up gently, so the content gets out of the way of the shrinking shape.</summary>
    private CubicBezierEasingFunction ExitEasing() =>
        _compositor.CreateCubicBezierEasingFunction(new Vector2(0.3f, 0f), new Vector2(0.8f, 0.15f));

    // ---- Morph ----

    private void Morph(NotchState state, DipSize to)
    {
        var radius = RadiusFor(state);
        if (to == _size)
        {
            State = state; // same shape (Resting, Compact), so only the content changes
            return;
        }

        var from = _size;
        State = state;
        _size = to;
        var args = new MorphEventArgs(state, from, to);
        MorphStarting?.Invoke(this, args);

        var generation = ++_morphGeneration;
        _batch?.Dispose();
        _batch = _compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        if (AnimationsEnabled)
        {
            // One spring (ζ 0.78, ~380 ms) moves width, height and radius together, and the shoulders stay fixed.
            // Springs start from wherever the animation is now, so changing your mind mid-morph stays smooth. Shrinking
            // doesn't overshoot, since that would squeeze the notch below its resting height before it settles.
            var damping = to.Height < from.Height ? 1f : (float)Token<double>("NotchSpringDampingRatio");
            _layout.StartAnimation("W", Spring((float)to.Width, damping));
            _layout.StartAnimation("H", Spring((float)to.Height, damping));
            _layout.StartAnimation("R", Spring(radius, damping));
        }
        else
        {
            // "Animation effects" off: snap the shape, and fade over 100 ms.
            SetShape(to, radius);
            var fade = _compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0.4f);
            fade.InsertKeyFrame(1f, 1f);
            fade.Duration = Ms("ReducedMotionFadeMs");
            _shapeVisual.StartAnimation(nameof(Visual.Opacity), fade);
        }

        _batch.End();
        _batch.Completed += (_, _) =>
        {
            // A newer morph started before this one settled, so let that one finish the job.
            if (generation == _morphGeneration)
            {
                MorphCompleted?.Invoke(this, args);
            }
        };
    }

    /// <summary>The notch spring (token NotchSpringPeriodMs). With a damping ratio of 1 it never overshoots.</summary>
    private SpringScalarNaturalMotionAnimation Spring(float final, float damping)
    {
        var spring = _compositor.CreateSpringScalarAnimation();
        spring.DampingRatio = damping;
        // Found this out the hard way: Composition's spring "Period" acts as 1/ω₀, not the oscillation period. With
        // Period = 350 ms the pill took ~1.5 s to settle, and the time constant we measured (~0.43 s) matches ω₀ =
        // 1/Period, ζ = 0.8. Our tokens are undamped oscillation periods (T = 2π/ω₀), so convert: Period = T / 2π.
        spring.Period = TimeSpan.FromMilliseconds(Token<double>("NotchSpringPeriodMs") / (2 * Math.PI));
        spring.FinalValue = final;
        return spring;
    }

    // ---- Pointer input: the host only reports it; the view model decides what it means ----

    private const int WheelNotch = 120;
    private int _wheelRemainder;

    private Point? _pressAt;
    private bool _dragging;
    private bool _hidePress;

    // Detach gesture: the hold is charging / has fired for this press.
    private readonly Visual _rootVisual;
    private readonly DispatcherQueueTimer _holdTimer;
    private bool _holdPending;
    private bool _holdFired;

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Buttons inside the pill handle their own presses, so this only fires on the pill itself.
        e.Handled = true;
        if (State != NotchState.Expanded && e.GetCurrentPoint(this).Properties.IsRightButtonPressed)
        {
            // Hide when the button comes up, not down. Otherwise whatever is underneath gets the release and opens its
            // menu.
            _hidePress = CapturePointer(e.Pointer);
            return;
        }

        var left = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed;
        var detach = left && State is not (NotchState.Expanded or NotchState.Hidden) && IsDetachKeyDown?.Invoke() == true;
        if (!left || (!IsDragEnabled && !detach))
        {
            Clicked?.Invoke(this, EventArgs.Empty);
            return;
        }

        // Floating (or the detach modifier is held): wait and see if this is a click, a drag or a hold. The window
        // doesn't move until the threshold, so positions relative to the host are good enough here.
        if (CapturePointer(e.Pointer))
        {
            _pressAt = e.GetCurrentPoint(this).Position;
            DragArmed?.Invoke(this, EventArgs.Empty);
            if (detach)
            {
                StartHold();
            }
        }
        else
        {
            Clicked?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pressAt is not { } start)
        {
            return;
        }

        if (!_dragging)
        {
            // When docked, only the hold pulls the pill loose. After it snaps back, nothing follows the cursor.
            if (!IsDragEnabled || _holdFired)
            {
                return;
            }

            var p = e.GetCurrentPoint(this).Position;
            var threshold = Token<double>("DragThreshold");
            if (Math.Abs(p.X - start.X) < threshold && Math.Abs(p.Y - start.Y) < threshold)
            {
                return;
            }

            CancelHold(); // floating: moving before the hold fires is just a drag
            _dragging = true;
            DragStarted?.Invoke(this, EventArgs.Empty);
        }

        DragMoved?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_hidePress)
        {
            _hidePress = false;
            ReleasePointerCapture(e.Pointer);
            e.Handled = true;
            HideRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (_pressAt is null)
        {
            return;
        }

        var wasDragging = _dragging;
        var held = _holdFired;
        ResetDrag();
        ReleasePointerCapture(e.Pointer);
        e.Handled = true;
        if (wasDragging)
        {
            DragEnded?.Invoke(this, EventArgs.Empty);
        }
        else if (!held)
        {
            Clicked?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _hidePress = false;
        var wasDragging = _dragging;
        ResetDrag();
        if (wasDragging)
        {
            DragEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ResetDrag()
    {
        _pressAt = null;
        _dragging = false;
        if (_holdPending)
        {
            CancelHold();
        }
        else if (_holdFired)
        {
            SetPillOpacity(1); // drop the "carried" look
        }

        _holdFired = false;
    }

    // ---- Detach gesture feedback: sink while charging, spring back as it fires, look carried while dragged ----

    private void StartHold()
    {
        _holdPending = true;
        _holdTimer.Start();
        if (!AnimationsEnabled)
        {
            SetPillOpacity(Token<double>("DetachReducedOpacity"));
            return;
        }

        var target = (float)Token<double>("DetachPressScale");
        var sink = _compositor.CreateVector3KeyFrameAnimation();
        sink.Duration = TimeSpan.FromMilliseconds(Token<double>("DetachHoldMs"));
        sink.InsertKeyFrame(1f, new Vector3(target, target, 1f), _compositor.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f)));
        _rootVisual.StartAnimation(nameof(Visual.Scale), sink);
    }

    /// <summary>The hold was let go, or became a plain drag, before it fired.</summary>
    private void CancelHold()
    {
        _holdTimer.Stop();
        _holdPending = false;
        SpringScaleBack();
        SetPillOpacity(1);
    }

    private void OnHoldElapsed()
    {
        if (!_holdPending || _pressAt is null)
        {
            return;
        }

        _holdPending = false;
        _holdFired = true;
        var args = new DetachHoldEventArgs();
        DetachHeld?.Invoke(this, args);
        SpringScaleBack();
        SetPillOpacity(args.ContinueAsDrag ? Token<double>("DetachCarryOpacity") : 1);
        if (args.ContinueAsDrag)
        {
            _dragging = true;
            DragStarted?.Invoke(this, EventArgs.Empty);
            DragMoved?.Invoke(this, EventArgs.Empty); // catch up on any movement made while the hold was charging
        }
    }

    private void SpringScaleBack()
    {
        _rootVisual.StopAnimation(nameof(Visual.Scale));
        if (!AnimationsEnabled)
        {
            _rootVisual.Scale = Vector3.One;
            return;
        }

        // A lively spring (overshoots a little), so letting go feels like the pill popping loose / clicking into place.
        var spring = _compositor.CreateSpringVector3Animation();
        spring.DampingRatio = (float)Token<double>("RubberBandDampingRatio");
        spring.Period = TimeSpan.FromMilliseconds(Token<double>("RubberBandPeriodMs") / (2 * Math.PI)); // see Spring()
        spring.FinalValue = Vector3.One;
        _rootVisual.StartAnimation(nameof(Visual.Scale), spring);
    }

    private void SetPillOpacity(double opacity)
    {
        _rootVisual.StopAnimation(nameof(Visual.Opacity));
        _rootVisual.Opacity = (float)opacity;
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => SettingsRequested?.Invoke(this, EventArgs.Empty);

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(this).Properties;
        if (properties.IsHorizontalMouseWheel)
        {
            OnHorizontalWheel(properties.MouseWheelDelta);
            e.Handled = true;
            return;
        }

        // Precision touchpads send lots of tiny deltas, so add them up into whole notches. Otherwise one swipe is ten
        // steps.
        _wheelRemainder += properties.MouseWheelDelta;
        while (Math.Abs(_wheelRemainder) >= WheelNotch)
        {
            var down = _wheelRemainder < 0;
            _wheelRemainder += down ? WheelNotch : -WheelNotch;
            Scrolled?.Invoke(this, down ? 1 : -1);
        }

        e.Handled = true;
    }

    // ---- Touchpad swipe ----
    // A two-finger sideways pan on a precision touchpad comes in as a stream of small horizontal wheel deltas (positive
    // = fingers moving left = content moving left = next). One gesture lasts until the stream pauses for
    // SwipeGestureGapMs. While it runs, the content follows your fingers with some resistance, and going past
    // SwipeThreshold cycles once per gesture. At the end of the list the content springs back past where it rests
    // (rubber band). We set offsets per input event (not per frame), and the spring-back runs on the compositor.

    private readonly DispatcherQueueTimer _swipeEnd;
    private double _swipeTotal;
    private bool _swipeFired;

    private void OnHorizontalWheel(int delta)
    {
        _swipeEnd.Stop();
        _swipeEnd.Start();
        if (_swipeFired)
        {
            return; // one step per gesture, so ignore the rest of the inertia
        }

        _swipeTotal += delta;
        var threshold = Token<double>("SwipeThreshold");
        if (Math.Abs(_swipeTotal) < threshold)
        {
            SetSwipeOffset(Resisted(_swipeTotal, threshold));
            return;
        }

        _swipeFired = true;
        var direction = Math.Sign(_swipeTotal);
        var moved = SwipeHandler?.Invoke(direction) ?? false;
        SpringBack(rubberBand: !moved);
    }

    private void EndSwipe()
    {
        if (!_swipeFired && _swipeTotal != 0)
        {
            SpringBack(rubberBand: false); // a short swipe that never got to the threshold
        }

        _swipeTotal = 0;
        _swipeFired = false;
    }

    /// <summary>
    /// How far the content moves during a gesture: it follows your fingers, slowing down towards SwipeMaxOffset.
    /// </summary>
    private static double Resisted(double total, double threshold) =>
        -Token<double>("SwipeMaxOffset") * Math.Tanh(total / threshold);

    private void SetSwipeOffset(double x)
    {
        if (!AnimationsEnabled)
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(PillSlot);
        visual.StopAnimation("Translation.X");
        visual.Properties.InsertVector3("Translation", new Vector3((float)x, 0, 0));
    }

    private void SpringBack(bool rubberBand)
    {
        if (!AnimationsEnabled)
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(PillSlot);
        if (rubberBand)
        {
            // Pull all the way to the edge first so even a fast swipe shows the band, then let a soft spring overshoot
            // back.
            visual.Properties.InsertVector3("Translation", new Vector3((float)Resisted(Math.Sign(_swipeTotal) * 4 * Token<double>("SwipeThreshold"), Token<double>("SwipeThreshold")), 0, 0));
        }

        var spring = _compositor.CreateSpringScalarAnimation();
        spring.DampingRatio = (float)Token<double>(rubberBand ? "RubberBandDampingRatio" : "SpringDampingRatio");
        spring.Period = TimeSpan.FromMilliseconds(Token<double>(rubberBand ? "RubberBandPeriodMs" : "SpringPeriodMs") / (2 * Math.PI));
        spring.FinalValue = 0f;
        visual.StartAnimation("Translation.X", spring);
    }

    private static T Token<T>(string key) => (T)Application.Current.Resources[key];
}
