using System.Numerics;
using Notch.App.Controls.Dots;
using Notch.Core.Mascot;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.UI;

namespace Notch.App.Controls.Mascot;

/// <summary>
/// What every character on the notch has in common (Claude's mascot, the Codex and Grok logos): a 12 × 8 cell box with
/// cells snapped to whole device pixels, the mood props, switching moods, and the idle rest. A character draws itself
/// in <see cref="Build"/> and moves in <see cref="Play"/>. It's all compositor keyframes, so no C# runs per frame.
/// Nothing animates while it's unloaded, hidden, collapsed or "Animation effects" is off (it just holds the neutral
/// pose). It's only there to look at, and the host tells Narrator the state.
/// </summary>
public abstract partial class MascotCharacter : DotElement
{
    public static readonly DependencyProperty MoodProperty = DependencyProperty.Register(
        nameof(Mood), typeof(MascotMood), typeof(MascotCharacter), new PropertyMetadata(MascotMood.Idle, (d, _) => ((MascotCharacter)d).ApplyMotion()));

    public static readonly DependencyProperty CellSizeProperty = DependencyProperty.Register(
        nameof(CellSize), typeof(double), typeof(MascotCharacter), new PropertyMetadata(double.NaN, (d, _) => ((MascotCharacter)d).Relayout()));

    private protected const int Columns = 12;
    private protected const int Rows = 8;

    /// <summary>One pixel beat (times are in seconds, distances in screen pixels).</summary>
    private protected const float Beat = 0.125f;

    /// <summary>Room above the art for the hop, in cells (drawn outside the layout box).</summary>
    private const int Headroom = 4;

    private const float SettleSeconds = 0.16f;
    private const float HopPixels = 6;

    /// <summary>How long an idle character stays still between routines.</summary>
    private static readonly TimeSpan IdleRest = TimeSpan.FromSeconds(20);

    private readonly List<(CompositionObject Target, string Property)> _active = [];
    private CompositionContainerShape? _all;
    private Vector2 _origin;
    private MascotMood? _running;
    private int _generation;

    // Mood props. Hidden (scale 0) unless it's their mood.
    private CompositionContainerShape[] _thoughts = [];
    private CompositionContainerShape _keyFlash = null!;
    private CompositionContainerShape _glint = null!;
    private CompositionContainerShape[] _speedLines = [];
    private CompositionContainerShape[] _sparks = [];
    private CompositionContainerShape _alert = null!;

    private protected MascotCharacter()
    {
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => ApplyMotion());
    }

    public MascotMood Mood
    {
        get => (MascotMood)GetValue(MoodProperty);
        set => SetValue(MoodProperty, value);
    }

    /// <summary>
    /// How big one cell is in DIPs (the <c>MascotCellSize</c> token by default), rounded to whole device pixels.
    /// </summary>
    public double CellSize
    {
        get => (double)GetValue(CellSizeProperty);
        set => SetValue(CellSizeProperty, value);
    }

    /// <summary>False if there's nothing to draw, and then the control takes no space.</summary>
    private protected virtual bool HasArt => true;

    /// <summary>One cell in device pixels, one cell in DIPs, and one device pixel in DIPs.</summary>
    private protected int CellPx { get; private set; }

    private protected float Cell { get; private set; }

    private protected float Px { get; private set; }

    private protected CompositionEasingFunction Linear { get; private set; } = null!;

    /// <summary>Stays on the last value and jumps at the keyframe (pixel beats).</summary>
    private protected StepEasingFunction Step { get; private set; } = null!;

    private protected CompositionEasingFunction QuadOut { get; private set; } = null!;

    private protected CompositionEasingFunction CubicIn { get; private set; } = null!;

    private protected CompositionEasingFunction SineOut { get; private set; } = null!;

    private protected CompositionEasingFunction SineInOut { get; private set; } = null!;

    /// <summary>
    /// The page it reads, and the keyboard and telescope it holds. The moods that need them show them.
    /// </summary>
    private protected CompositionContainerShape Page { get; private set; } = null!;

    private protected CompositionContainerShape Keyboard { get; private set; } = null!;

    private protected CompositionContainerShape Telescope { get; private set; } = null!;

    /// <summary>The character's own moving parts. Neutral means no offset, no turn, scale 1.</summary>
    private protected abstract IEnumerable<CompositionContainerShape> Parts { get; }

    /// <summary>The cell in DIPs: the size you asked for, rounded to whole device pixels (at least one).</summary>
    private float CellDips
    {
        get
        {
            var requested = double.IsNaN(CellSize) || CellSize <= 0 ? Token("MascotCellSize") : CellSize;
            var scale = PixelScale;
            return MathF.Max(1, MathF.Round((float)requested * scale, MidpointRounding.AwayFromZero)) / scale;
        }
    }

    private float PixelScale => (float)(XamlRoot?.RasterizationScale ?? 1);

    /// <summary>Props that only exist during a mood. Their neutral pose is hidden (scale 0).</summary>
    private IEnumerable<CompositionContainerShape> Extras =>
        [.. _thoughts, Page, Keyboard, _keyFlash, Telescope, _glint, .. _speedLines, .. _sparks, _alert];

    protected override Size MeasureOverride(Size availableSize) =>
        HasArt ? new(Columns * CellDips, Rows * CellDips) : new(0, 0);

    /// <summary>Draws the character into <paramref name="all"/> and calls <see cref="AddProps"/>.</summary>
    private protected abstract void Build(CompositionContainerShape all);

    /// <summary>
    /// Starts a mood's animations from the neutral pose. Use <see cref="Loop"/> for a mood that lasts, and
    /// <see cref="Once"/> for Idle (one routine, we handle the rest and repeat here) and Celebrate (it hands over to
    /// Idle).
    /// </summary>
    private protected abstract void Play(MascotMood mood);

    protected override void Rebuild()
    {
        _generation++;
        _active.Clear();
        Root.Children.RemoveAll();
        _running = null;
        _all = null;
        if (!HasArt)
        {
            return;
        }

        Px = 1 / PixelScale;
        Cell = CellDips;
        CellPx = Math.Max(1, (int)MathF.Round(Cell / Px));
        _origin = new Vector2(0, Headroom * Cell);
        CreateEasings();

        var visual = Compositor.CreateShapeVisual();
        visual.Size = new Vector2(Columns * Cell, (Rows + Headroom) * Cell);
        visual.Offset = new Vector3(0, -_origin.Y, 0);

        _all = Compositor.CreateContainerShape();
        _all.Offset = _origin;
        Build(_all);
        foreach (var extra in Extras)
        {
            extra.Scale = Vector2.Zero;
        }

        visual.Shapes.Add(_all);
        Root.Children.InsertAtTop(visual);
    }

    protected override void ApplyMotion()
    {
        if (_all is null)
        {
            return;
        }

        MascotMood? want = IsLive && Visibility == Visibility.Visible ? Mood : null;
        if (want == _running)
        {
            return;
        }

        var generation = ++_generation;
        var from = _running;
        _running = want;
        if (want is not { } mood)
        {
            Stop();
            return;
        }

        if (from is null)
        {
            Start(mood, generation); // already in the neutral pose, so there's nothing to settle
            return;
        }

        // Don't queue, just cut in: the current mood stops where it is and eases back to neutral, then the new one
        // starts.
        WhenDone(Settle(), generation, () => Start(mood, generation));
    }

    /// <summary>The art or its size changed, so measure and draw it again.</summary>
    private protected void Relayout()
    {
        InvalidateMeasure();
        Invalidate();
    }

    // ---- Moods: starting, resting, stopping ----

    private void Start(MascotMood mood, int generation)
    {
        StopActive();
        switch (mood)
        {
            case MascotMood.Idle:
                Idle(generation);
                break;
            case MascotMood.Celebrate:
                // One-shot: when it lands, go to the idle routine and don't play it again.
                WhenDone(Batch(() => Play(mood)), generation, () =>
                {
                    StopActive();
                    Idle(generation);
                });
                break;
            default:
                Play(mood);
                break;
        }
    }

    /// <summary>
    /// One idle routine, then it stays still for <see cref="IdleRest"/>. This mood is on all day, and a running
    /// animation keeps the compositor drawing every frame (about 10 % of a core) even when nothing is moving.
    /// </summary>
    private void Idle(int generation) =>
        WhenDone(Batch(() => Play(MascotMood.Idle)), generation, () => Rest(generation));

    /// <summary>A single timer until the next idle routine. Dropped if the mood changes or the notch hides.</summary>
    private void Rest(int generation)
    {
        StopActive();
        var rest = DispatcherQueue.CreateTimer();
        rest.IsRepeating = false;
        rest.Interval = IdleRest;
        rest.Tick += (_, _) =>
        {
            if (generation == _generation)
            {
                Idle(generation);
            }
        };
        rest.Start();
    }

    private CompositionScopedBatch Batch(Action start)
    {
        var batch = Compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        start();
        batch.End();
        return batch;
    }

    /// <summary>
    /// Runs <paramref name="next"/> on the UI thread when the batch ends, unless the mood has changed by then.
    /// </summary>
    private void WhenDone(CompositionScopedBatch batch, int generation, Action next) =>
        batch.Completed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            if (generation == _generation)
            {
                next();
            }
        });

    /// <summary>Stops everything and snaps to the neutral pose (hidden, collapsed, reduced motion).</summary>
    private void Stop()
    {
        StopActive();
        _all!.Offset = _origin;
        foreach (var part in Parts)
        {
            part.Offset = Vector2.Zero;
            part.Scale = Vector2.One;
            part.RotationAngleInDegrees = 0;
        }

        foreach (var extra in Extras)
        {
            extra.Offset = Vector2.Zero;
            extra.Scale = Vector2.Zero;
        }
    }

    /// <summary>Stops the current mood where it is and eases every part back to neutral (160 ms).</summary>
    private CompositionScopedBatch Settle()
    {
        StopActive();
        return Batch(() =>
        {
            Ease(_all!, "Offset", _origin);
            foreach (var part in Parts)
            {
                Ease(part, "Offset", Vector2.Zero);
                Ease(part, "Scale", Vector2.One);
                var rotation = Compositor.CreateScalarKeyFrameAnimation();
                rotation.InsertKeyFrame(1, 0, QuadOut);
                rotation.Duration = TimeSpan.FromSeconds(SettleSeconds);
                part.StartAnimation("RotationAngleInDegrees", rotation);
            }

            // Extras keep showing what they show until things settle, then disappear.
            foreach (var extra in Extras)
            {
                var hide = Compositor.CreateVector2KeyFrameAnimation();
                hide.InsertKeyFrame(1, Vector2.Zero, Step);
                hide.Duration = TimeSpan.FromSeconds(SettleSeconds);
                extra.StartAnimation("Scale", hide);
                Ease(extra, "Offset", Vector2.Zero);
            }
        });

        void Ease(CompositionObject target, string property, Vector2 to)
        {
            var a = Compositor.CreateVector2KeyFrameAnimation();
            a.InsertKeyFrame(1, to, QuadOut);
            a.Duration = TimeSpan.FromSeconds(SettleSeconds);
            target.StartAnimation(property, a);
        }
    }

    private void StopActive()
    {
        foreach (var (target, property) in _active)
        {
            target.StopAnimation(property);
        }

        _active.Clear();
    }

    // ---- Props and the motions every character shares ----

    /// <summary>
    /// Builds the props, with every edge snapped to the device-pixel grid. The things it holds ride on
    /// <paramref name="body"/> (<paramref name="handDrop"/> / <paramref name="scopeDrop"/> cells lower than on Claude's
    /// mascot, to suit the character's face). The rest floats in <paramref name="all"/>. <paramref name="outline"/>
    /// puts a one-pixel edge around the held ones, for a body as light as the page.
    /// </summary>
    private protected void AddProps(
        CompositionContainerShape all, CompositionContainerShape body, float handDrop = 0, float scopeDrop = 0, Color? outline = null)
    {
        var gear = ResourceColor("MascotGearBrush");
        var note = ResourceColor("MascotNoteBrush");
        var paper = ResourceColor("MascotPaperBrush");
        var amber = ResourceColor("AmberBrush");
        const double third = 1 / 3.0, twoThirds = 2 / 3.0;

        // Thought bubbles, small to big, rising up and right of the head into the headroom.
        _thoughts =
        [
            Snapped(new(9.5f, -0.17f), (new Rect(9.33, -0.33, third, third), paper)),
            Snapped(new(10.33f, -1f), (new Rect(10, -1.33, twoThirds, twoThirds), paper)),
            Snapped(new(11.5f, -1.83f), (new Rect(11, -2.33, 1, 1), paper)),
        ];

        // These ride the body and lean with it: the page, the keyboard and its key flash, the telescope and its glint.
        Page = Held(new(6, 4), handDrop, (new Rect(3, 2.67, 6, 2.67), paper), (new Rect(3.67, 3.33, 4.67, third), gear), (new Rect(3.67, 4.33, 3.33, third), gear));
        Keyboard = Held(new(6, 5), handDrop, (new Rect(2.33, 4.67, 7.33, twoThirds), gear));
        _keyFlash = Snapped(new(3, 5 + handDrop), (new Rect(2.67, 4.67 + handDrop, twoThirds, twoThirds), note));
        Telescope = Held(new(10, 1), scopeDrop, (new Rect(8.67, 0.67, 3, twoThirds), gear), (new Rect(11.33, 0.33, twoThirds, 4 / 3.0), gear));
        _glint = Snapped(new(11.5f, 0.5f + scopeDrop), (new Rect(11.33, 0.33 + scopeDrop, third, third), note));
        foreach (var prop in new[] { Page, Keyboard, _keyFlash, Telescope, _glint })
        {
            body.Shapes.Add(prop);
        }

        // These don't lean: speed lines behind the body, sparks thrown to each side, the "!" over the left shoulder.
        _speedLines =
        [
            Snapped(new(1, 4.8f), (new Rect(0.33, 4.67, 1.33, third), gear)),
            Snapped(new(1, 5.8f), (new Rect(0.67, 5.67, 1, third), gear)),
        ];
        _sparks =
        [
            Snapped(new(0.67f, 1.33f), (new Rect(0.33, 1, twoThirds, twoThirds), note)),
            Snapped(new(11.33f, 1.33f), (new Rect(11, 1, twoThirds, twoThirds), ResourceColor("MascotNoteAltBrush"))),
        ];
        _alert = Snapped(new(1, 0.33f), (new Rect(0.67, -0.67, twoThirds, 1), amber), (new Rect(0.67, 0.67, twoThirds, twoThirds), amber));
        foreach (var prop in (CompositionContainerShape[])[.. _thoughts, .. _speedLines, .. _sparks, _alert])
        {
            all.Shapes.Add(prop);
        }

        CompositionContainerShape Held(Vector2 pivot, float drop, params (Rect Cells, Color Color)[] rects)
        {
            var edge = 1.0 / CellPx;
            var lowered = rects.Select(r => (new Rect(r.Cells.X, r.Cells.Y + drop, r.Cells.Width, r.Cells.Height), r.Color)).ToList();
            if (outline is { } color)
            {
                // Behind everything and a pixel bigger on each side, for the parts that sit on the body (not the ink on
                // the page).
                var edges = rects.Where(r => r.Color == rects[0].Color)
                    .Select(r => (new Rect(r.Cells.X - edge, r.Cells.Y + drop - edge, r.Cells.Width + (2 * edge), r.Cells.Height + (2 * edge)), color));
                lowered.InsertRange(0, edges);
            }

            return Snapped(pivot + new Vector2(0, drop), [.. lowered]);
        }
    }

    /// <summary>Three thought bubbles pop in one by one, the big one floats up a pixel, then they all pop.</summary>
    private protected void ThoughtBubbles()
    {
        const float t = 2.4f;
        float[] born = [0.35f, 0.65f, 0.95f];
        for (var i = 0; i < _thoughts.Length; i++)
        {
            Loop(_thoughts[i], "Scale", Shown(t, (0, false), (born[i], true), (2.05f, false), (t, false)));
        }

        Loop(_thoughts[2], "Offset", Move(t,
            (0, Vector2.Zero, null), (1.25f, Vector2.Zero, null), (1.6f, new(0, -1), Step), (2.05f, Vector2.Zero, Step), (t, Vector2.Zero, null)));
    }

    /// <summary>The keyboard, with a key lighting up in a new spot on every beat.</summary>
    private protected void Keys(float beat)
    {
        Keyboard.Scale = Vector2.One;
        _keyFlash.Scale = Vector2.One;
        float[] keys = [0, 5, 2, 6]; // cells right of the first key, one per stroke
        var flash = new (float, Vector2, CompositionEasingFunction?)[keys.Length + 1];
        for (var k = 0; k <= keys.Length; k++)
        {
            flash[k] = (k * beat, new(keys[k % keys.Length] * CellPx, 0), k == 0 ? null : Step);
        }

        Loop(_keyFlash, "Offset", Move(keys.Length * beat, flash));
    }

    /// <summary>Two speed lines taking turns streaking back behind it.</summary>
    private protected void SpeedLines(float beat)
    {
        for (var i = 0; i < _speedLines.Length; i++)
        {
            var start = i * 2;
            var offset = new (float, Vector2, CompositionEasingFunction?)[5];
            var shown = new (float, bool)[5];
            for (var k = 0; k <= 4; k++)
            {
                var age = ((k % 4) - start + 4) % 4;
                offset[k] = (k * beat, new(-2 * age, 0), k == 0 ? null : Step);
                shown[k] = (k * beat, age < 3);
            }

            Loop(_speedLines[i], "Offset", Move(4 * beat, offset));
            Loop(_speedLines[i], "Scale", Shown(4 * beat, shown));
        }
    }

    /// <summary>The telescope, with its lens glinting twice per sweep.</summary>
    private protected void Spyglass(float sweep)
    {
        Telescope.Scale = Vector2.One;
        Loop(_glint, "Scale", Shown(sweep, (0, false), (0.6f, true), (0.75f, false), (2, true), (2.15f, false), (sweep, false)));
    }

    /// <summary>
    /// A spark of work tossed up and away to the left, then to the right (1 s, a beat after each flick).
    /// </summary>
    private protected void Sparks()
    {
        const int beats = 8;
        for (var i = 0; i < _sparks.Length; i++)
        {
            var born = 1 + (i * 4);
            var side = i == 0 ? -1 : 1;
            var offset = new (float, Vector2, CompositionEasingFunction?)[beats + 1];
            var shown = new (float, bool)[beats + 1];
            for (var k = 0; k <= beats; k++)
            {
                var age = ((k % beats) - born + beats) % beats;
                var flying = age < 3;
                offset[k] = (k * Beat, flying ? new(side * age, -2 * (age + 1)) : Vector2.Zero, k == 0 ? null : Step);
                shown[k] = (k * Beat, flying);
            }

            Loop(_sparks[i], "Offset", Move(beats * Beat, offset));
            Loop(_sparks[i], "Scale", Shown(beats * Beat, shown));
        }
    }

    /// <summary>Needs you (1.6 s): a quick double bounce under a bobbing "!".</summary>
    private protected void AlertBounce()
    {
        const float t = 1.6f;
        _alert.Scale = Vector2.One;
        Loop(_all!, "Offset", Move(t, _origin,
            (0, Vector2.Zero, null), (0.12f, new(0, -2), QuadOut), (0.24f, Vector2.Zero, CubicIn), (0.34f, new(0, -1), QuadOut),
            (0.44f, Vector2.Zero, CubicIn), (t, Vector2.Zero, null)));
        Loop(_alert, "Offset", Move(t,
            (0, Vector2.Zero, null), (0.4f, new(0, -1), Step), (0.8f, Vector2.Zero, Step), (1.2f, new(0, -1), Step), (t, Vector2.Zero, Step)));
    }

    /// <summary>One hop (1.1 s): after a 0.1 s crouch, rise 0.42 s sine.out, hang, fall 0.2 s power3.in.</summary>
    private protected void Hop()
    {
        const float t = 1.1f;
        var up = new Vector2(0, -HopPixels);
        Once(_all!, "Offset", Move(t, _origin,
            (0, Vector2.Zero, null), (0.1f, Vector2.Zero, null), (0.52f, up, SineOut), (0.7f, up, null),
            (0.9f, Vector2.Zero, CubicIn), (t, Vector2.Zero, null)));
    }

    // ---- Shapes ----

    /// <summary>A group that pivots on <paramref name="pivot"/> (in cells), with one filled rect per entry.</summary>
    private protected CompositionContainerShape Group(Vector2 pivot, params (Rect Cells, Color Color)[] rects)
    {
        var group = Compositor.CreateContainerShape();
        group.CenterPoint = pivot * Cell;
        foreach (var (cells, c) in rects)
        {
            group.Shapes.Add(Sprite(new Vector2((float)cells.X, (float)cells.Y) * Cell, new Vector2((float)cells.Width, (float)cells.Height) * Cell, c));
        }

        return group;
    }

    /// <summary>
    /// A group of rects given in cells, each edge rounded to whole device pixels (at least one pixel).
    /// </summary>
    private CompositionContainerShape Snapped(Vector2 pivot, params (Rect Cells, Color Color)[] rects)
    {
        var group = Group(pivot);
        foreach (var (cells, c) in rects)
        {
            var x = Snap(cells.X);
            var y = Snap(cells.Y);
            var w = MathF.Max(Px, Snap(cells.X + cells.Width) - x);
            var h = MathF.Max(Px, Snap(cells.Y + cells.Height) - y);
            group.Shapes.Add(Sprite(new Vector2(x, y), new Vector2(w, h), c));
        }

        return group;

        float Snap(double v) => MathF.Round((float)v * CellPx) * Px;
    }

    /// <summary>A filled rect in DIPs.</summary>
    private CompositionSpriteShape Sprite(Vector2 offset, Vector2 size, Color color)
    {
        var geometry = Compositor.CreateRectangleGeometry();
        geometry.Offset = offset;
        geometry.Size = size;
        var shape = Compositor.CreateSpriteShape(geometry);
        shape.FillBrush = DotBrushes.For(Compositor).Color(color);
        return shape;
    }

    private void CreateEasings()
    {
        Linear = Compositor.CreateLinearEasingFunction();
        Step = Compositor.CreateStepEasingFunction(1);
        Step.IsFinalStepSingleFrame = true; // without this, the jump comes halfway to the keyframe
        QuadOut = Bezier(0.5f, 1, 0.89f, 1);           // GSAP power2.out
        CubicIn = Bezier(0.32f, 0, 0.67f, 0);          // power3.in
        SineOut = Bezier(0.61f, 1, 0.88f, 1);          // sine.out
        SineInOut = Bezier(0.37f, 0, 0.63f, 1);        // sine.inOut

        CubicBezierEasingFunction Bezier(float x1, float y1, float x2, float y2) =>
            Compositor.CreateCubicBezierEasingFunction(new Vector2(x1, y1), new Vector2(x2, y2));
    }

    // ---- Keyframes ----

    /// <summary>An Offset animation, with values in screen pixels. No easing means linear.</summary>
    private protected Vector2KeyFrameAnimation Move(float total, params (float T, Vector2 V, CompositionEasingFunction? E)[] keys) =>
        Frames(total, keys, Px, Vector2.Zero);

    /// <summary>An Offset animation around <paramref name="origin"/> (DIPs), with values in screen pixels.</summary>
    private Vector2KeyFrameAnimation Move(float total, Vector2 origin, params (float T, Vector2 V, CompositionEasingFunction? E)[] keys) =>
        Frames(total, keys, Px, origin);

    /// <summary>A Scale animation. The values are plain factors.</summary>
    private protected Vector2KeyFrameAnimation Factor(float total, params (float T, Vector2 V, CompositionEasingFunction? E)[] keys) =>
        Frames(total, keys, 1, Vector2.Zero);

    /// <summary>A rotation animation, in degrees.</summary>
    private protected ScalarKeyFrameAnimation Turn(float total, params (float T, float V, CompositionEasingFunction? E)[] keys)
    {
        var a = Compositor.CreateScalarKeyFrameAnimation();
        foreach (var (time, value, ease) in keys)
        {
            a.InsertKeyFrame(Math.Clamp(time / total, 0, 1), value, ease ?? Linear);
        }

        a.Duration = TimeSpan.FromSeconds(total);
        return a;
    }

    /// <summary>The turn in the idle look-around: neutral → left (4.6 s) → right (6.2 s) → neutral by 7.4 s.</summary>
    private protected ScalarKeyFrameAnimation Lean(float total, float left, float right) => Turn(total,
        (0, 0, null), (4.6f, 0, null), (5, left, QuadOut), (5.8f, left, null), (6.2f, right, QuadOut), (7, right, null),
        (7.4f, 0, QuadOut), (total, 0, null));

    /// <summary>Shows (scale 1) or hides (scale 0) a part at each time, switching right on the beat.</summary>
    private protected Vector2KeyFrameAnimation Shown(float total, params (float T, bool On)[] keys) =>
        Factor(total, [.. keys.Select((k, i) => (k.T, k.On ? Vector2.One : Vector2.Zero, i == 0 ? null : Step))]);

    private Vector2KeyFrameAnimation Frames(float total, (float T, Vector2 V, CompositionEasingFunction? E)[] keys, float unit, Vector2 origin)
    {
        var a = Compositor.CreateVector2KeyFrameAnimation();
        foreach (var (time, value, ease) in keys)
        {
            a.InsertKeyFrame(Math.Clamp(time / total, 0, 1), origin + (value * unit), ease ?? Linear);
        }

        a.Duration = TimeSpan.FromSeconds(total);
        return a;
    }

    private protected void Loop(CompositionObject target, string property, KeyFrameAnimation animation)
    {
        animation.IterationBehavior = AnimationIterationBehavior.Forever;
        Run(target, property, animation);
    }

    private protected void Once(CompositionObject target, string property, KeyFrameAnimation animation)
    {
        animation.IterationBehavior = AnimationIterationBehavior.Count;
        animation.IterationCount = 1;
        Run(target, property, animation);
    }

    private void Run(CompositionObject target, string property, KeyFrameAnimation animation)
    {
        target.StartAnimation(property, animation);
        _active.Add((target, property));
    }
}
