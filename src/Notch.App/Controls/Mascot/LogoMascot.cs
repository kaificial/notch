using System.Numerics;
using Notch.Core.Agents;
using Notch.Core.Mascot;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;

namespace Notch.App.Controls.Mascot;

/// <summary>
/// Codex's or Grok's logo as a character in the mascot's spot, drawn from <see cref="VendorLogos"/>. The outline
/// squashes and leans about its base and turns about its middle, and the two details inside move on their own. Grok is
/// a ball: it rolls, rocks and bounces, and its two slots are eyes. Codex is a terminal: it leans and puffs, its
/// chevron pushes, and its cursor blinks and types. Neither has hands or legs, so props just float in front. Takes no
/// space for Claude, who has its own mascot. It's decoration, since the session text names the vendor.
/// </summary>
public sealed partial class LogoMascot : MascotCharacter
{
    public static readonly DependencyProperty VendorProperty = DependencyProperty.Register(
        nameof(Vendor), typeof(AgentVendor), typeof(LogoMascot), new PropertyMetadata(AgentVendor.Claude, (d, _) => ((LogoMascot)d).Relayout()));

    /// <summary>How a terminal cursor blinks: on for this long, then off for just as long.</summary>
    private const float Cursor = 0.53f;

    private static readonly Vector2 Shut = new(1, 0.2f);

    private CompositionContainerShape _body = null!;  // leans and squashes about the middle of its base, and holds the props
    private CompositionContainerShape _ball = null!;  // turns about the middle of the logo
    private CompositionContainerShape _face = null!;  // both details: this is where it's looking
    private CompositionContainerShape _left = null!;  // Grok's left eye, Codex's chevron
    private CompositionContainerShape _right = null!; // Grok's right eye, Codex's cursor

    public AgentVendor Vendor
    {
        get => (AgentVendor)GetValue(VendorProperty);
        set => SetValue(VendorProperty, value);
    }

    private bool IsGrok => Vendor == AgentVendor.Grok;

    /// <summary>
    /// How far the face can shift right. Grok's right eye already sits by the rim, so there the roll does the looking.
    /// </summary>
    private float RightGaze => IsGrok ? 0 : 1;

    private protected override bool HasArt => VendorLogos.For(Vendor) is not null;

    private protected override IEnumerable<CompositionContainerShape> Parts => [_body, _ball, _face, _left, _right];

    private protected override void Build(CompositionContainerShape all)
    {
        var logo = VendorLogos.For(Vendor)!;
        CompositionBrush fill = IsGrok ? Solid("VendorGrokBrush") : Gradient("VendorCodexTopBrush", "VendorCodexBrush", "VendorCodexBottomBrush");
        var detail = Solid(IsGrok ? "VendorGrokFaceBrush" : "VendorCodexFaceBrush");

        _left = Outline(logo.Cells(logo.Left), detail);
        _right = Outline(logo.Cells(logo.Right), detail);
        _face = Group(new Vector2(Columns / 2f, Rows / 2f));
        _face.Shapes.Add(_left);
        _face.Shapes.Add(_right);
        _ball = Outline(logo.Cells(logo.Body), fill);
        _ball.Shapes.Add(_face);
        _body = Group(new Vector2(Columns / 2f, Rows));
        _body.Shapes.Add(_ball);
        all.Shapes.Add(_body);

        // Held low enough that you can still see the face. Grok looks through the telescope with its right eye, Codex
        // with its chevron.
        AddProps(all, _body, handDrop: IsGrok ? 2.2f : 2.6f, scopeDrop: IsGrok ? 0.8f : 3, outline: ResourceColor("MascotEyeBrush"));
    }

    private protected override void Play(MascotMood mood)
    {
        switch (mood)
        {
            case MascotMood.Working:
                Working();
                break;
            case MascotMood.Ponder:
                Ponder();
                break;
            case MascotMood.Scan:
                Scan();
                break;
            case MascotMood.Type:
                Type();
                break;
            case MascotMood.Jog:
                Jog();
                break;
            case MascotMood.Lookout:
                Lookout();
                break;
            case MascotMood.Conduct:
                Conduct();
                break;
            case MascotMood.Squash:
                Squash();
                break;
            case MascotMood.HandUp:
                HandUp();
                break;
            case MascotMood.Tap:
                Tap();
                break;
            case MascotMood.Celebrate:
                Celebrate();
                break;
            default:
                Idle();
                break;
        }
    }

    // ---- Moods (distances in screen pixels) ----

    /// <summary>
    /// A 10 s routine on Claude's timings: breathe, blink at 3.2 s, look left then right from 4.6 s, back by 7.4 s,
    /// blink at 8.1 s, breathe. Grok rolls a little to each side. Codex leans, and its cursor goes out where Grok would
    /// blink.
    /// </summary>
    private void Idle()
    {
        const float t = 10;
        var side = IsGrok ? 2 : 1;
        var breath = new Vector2(1.03f, 0.96f);
        Once(_body, "Scale", Factor(t,
            (0, Vector2.One, null), (1.5f, breath, SineInOut), (3, Vector2.One, SineInOut), (8.5f, Vector2.One, null),
            (9.2f, breath, SineInOut), (t, Vector2.One, SineInOut)));
        Once(_body, "Offset", Move(t,
            (0, Vector2.Zero, null), (4.6f, Vector2.Zero, null), (5, new(-side, 0), QuadOut), (5.8f, new(-side, 0), null),
            (6.2f, new(side, 0), QuadOut), (7, new(side, 0), null), (7.4f, Vector2.Zero, QuadOut), (t, Vector2.Zero, null)));
        Once(_ball, "RotationAngleInDegrees", Lean(t, IsGrok ? -16 : -5, IsGrok ? 16 : 5));
        Once(_face, "Offset", Move(t,
            (0, Vector2.Zero, null), (4.6f, Vector2.Zero, null), (5, new(-1, 0), QuadOut), (5.8f, new(-1, 0), null),
            (6.2f, new(RightGaze, 0), QuadOut), (7, new(RightGaze, 0), null), (7.4f, Vector2.Zero, QuadOut), (t, Vector2.Zero, null)));
        Blink(Once, t, 3.2f, 8.1f);
    }

    /// <summary>
    /// Working. Grok, 1 s: two bounces, rocking one way then the other, squashing when it lands. Codex, 0.8 s: the
    /// chevron pushes ahead, the cursor answers, the cloud bobs.
    /// </summary>
    private void Working()
    {
        if (IsGrok)
        {
            const float t = 1;
            var up = new Vector2(0, -3);
            var land = new Vector2(1.08f, 0.9f);
            Loop(_body, "Offset", Move(t,
                (0, Vector2.Zero, null), (0.2f, up, SineOut), (0.38f, Vector2.Zero, CubicIn), (0.5f, Vector2.Zero, null),
                (0.7f, up, SineOut), (0.88f, Vector2.Zero, CubicIn), (t, Vector2.Zero, null)));
            Loop(_body, "Scale", Factor(t,
                (0, Vector2.One, null), (0.38f, Vector2.One, null), (0.43f, land, QuadOut), (0.5f, Vector2.One, QuadOut),
                (0.88f, Vector2.One, null), (0.93f, land, QuadOut), (t, Vector2.One, QuadOut)));
            Loop(_ball, "RotationAngleInDegrees", Turn(t, (0, -10, null), (0.4f, 10, SineInOut), (0.5f, 10, null), (0.9f, -10, SineInOut), (t, -10, null)));
        }
        else
        {
            const float t = 0.8f;
            Loop(_left, "Offset", Move(t, (0, Vector2.Zero, null), (0.12f, new(2, 0), QuadOut), (0.4f, Vector2.Zero, SineInOut), (t, Vector2.Zero, null)));
            Loop(_right, "Scale", Shown(t, (0, true), (0.4f, false), (0.6f, true), (t, true)));
            Loop(_body, "Offset", Move(t, (0, Vector2.Zero, null), (0.4f, new(0, -1), SineInOut), (t, Vector2.Zero, SineInOut)));
        }
    }

    /// <summary>
    /// Thinking, 2.4 s: looks up-left, holds, up-right, holds, tilting along while thought bubbles pop in.
    /// </summary>
    private void Ponder()
    {
        const float t = 2.4f;
        var tilt = IsGrok ? 12 : 6;
        Loop(_face, "Offset", Move(t,
            (0, Vector2.Zero, null), (0.3f, new(-1, -1), QuadOut), (1, new(-1, -1), null), (1.3f, new(RightGaze, -1), QuadOut), (2, new(RightGaze, -1), null),
            (2.3f, Vector2.Zero, QuadOut), (t, Vector2.Zero, null)));
        Loop(_ball, "RotationAngleInDegrees", Turn(t,
            (0, 0, null), (0.3f, -tilt, QuadOut), (1, -tilt, null), (1.3f, tilt, QuadOut), (2, tilt, null), (2.3f, 0, QuadOut), (t, 0, null)));
        Blink(Loop, t, 1.1f);
        ThoughtBubbles();
    }

    /// <summary>
    /// Reading, 1.6 s: a page out front. Grok's eyes step left to right along a line, and Codex does it with its
    /// cursor. At the line break they snap back and everything dips a pixel.
    /// </summary>
    private void Scan()
    {
        const float t = 1.6f;
        Page.Scale = Vector2.One;
        var (moving, down) = IsGrok ? (_face, 1) : (_right, 0);
        Loop(moving, "Offset", Move(t,
            (0, new(-1, down), null), (0.35f, new(0, down), Step), (0.7f, new(RightGaze, down), Step), (1.2f, new(-1, down), Step), (t, new(-1, down), Step)));
        var dip = new Vector2(0, 1);
        Loop(_body, "Offset", Move(t, (0, Vector2.Zero, null), (1.2f, dip, Step), (1.35f, Vector2.Zero, Step), (t, Vector2.Zero, Step)));
        if (!IsGrok)
        {
            _face.Offset = new Vector2(0, -2) * Px; // stay clear of the page
        }
    }

    /// <summary>
    /// Editing: keys light up on 110 ms beats. Grok rocks over them, eyes down. Codex's cursor types its way along the
    /// line and starts over.
    /// </summary>
    private void Type()
    {
        const float b = 0.11f;
        const float t = 4 * b;
        Keys(b);
        var down = new Vector2(0, 1);
        Loop(_body, "Offset", Move(t, (0, down, null), (b, Vector2.Zero, Step), (2 * b, Vector2.Zero, Step), (3 * b, down, Step), (t, down, Step)));
        if (IsGrok)
        {
            Loop(_ball, "RotationAngleInDegrees", Turn(t, (0, -5, null), (2 * b, 5, Step), (t, -5, Step)));
            _face.Offset = down * Px;
        }
        else
        {
            _face.Offset = new Vector2(0, -1) * Px;
            Loop(_right, "Offset", Move(2 * t,
                (0, new(-1, 0), null), (2 * b, Vector2.Zero, Step), (4 * b, new(1, 0), Step), (6 * b, new(2, 0), Step), (2 * t, new(-1, 0), Step)));
        }
    }

    /// <summary>
    /// Running a command, with speed lines streaking back. Grok rolls: a full turn every 0.8 s with a pixel of bounce.
    /// Codex, 0.4 s: leans forward, chevron firing ahead while the cursor pumps.
    /// </summary>
    private void Jog()
    {
        const float b = 0.1f;
        const float t = 4 * b;
        SpeedLines(b);
        var bob = new Vector2(0, -1);
        Loop(_body, "Offset", Move(t, (0, Vector2.Zero, null), (b, bob, Step), (2 * b, Vector2.Zero, Step), (3 * b, bob, Step), (t, Vector2.Zero, Step)));
        if (IsGrok)
        {
            Loop(_ball, "RotationAngleInDegrees", Turn(0.8f, (0, 0, null), (0.8f, 360, null)));
        }
        else
        {
            Loop(_ball, "RotationAngleInDegrees", Turn(t, (0, 8, null), (t, 8, null)));
            Loop(_left, "Offset", Move(t, (0, new(-1, 0), null), (0.16f, new(3, 0), QuadOut), (t, new(-1, 0), SineInOut)));
            Loop(_right, "Scale", Factor(t, (0, Vector2.One, null), (2 * b, new(0.5f, 1), Step), (t, Vector2.One, Step)));
        }
    }

    /// <summary>
    /// Browsing, 2.8 s: sweeps the horizon with a telescope. Grok squints its left eye. Codex's cursor hides behind the
    /// tube.
    /// </summary>
    private void Lookout()
    {
        const float t = 2.8f;
        Spyglass(t);
        Loop(_body, "RotationAngleInDegrees", Turn(t, (0, -4, null), (1.4f, 4, SineInOut), (t, -4, SineInOut)));
        if (IsGrok)
        {
            _left.Scale = Shut;
        }
        else
        {
            _right.Scale = Vector2.Zero;
            _left.Offset = new Vector2(CellPx * Px, 0);
        }
    }

    /// <summary>
    /// Delegating, 1 s: sways left, then right, looking where it's going and tossing a spark of work off each side.
    /// </summary>
    private void Conduct()
    {
        const float t = 8 * Beat;
        var turn = IsGrok ? 18 : 8;
        var left = new Vector2(-2, 0);
        var right = new Vector2(2, 0);
        Loop(_body, "Offset", Move(t,
            (0, Vector2.Zero, null), (Beat, left, QuadOut), (3 * Beat, left, null), (5 * Beat, right, QuadOut), (7 * Beat, right, null), (t, Vector2.Zero, QuadOut)));
        Loop(_ball, "RotationAngleInDegrees", Turn(t,
            (0, 0, null), (Beat, -turn, QuadOut), (3 * Beat, -turn, null), (5 * Beat, turn, QuadOut), (7 * Beat, turn, null), (t, 0, QuadOut)));
        Loop(_face, "Offset", Move(t, (0, new(-1, 0), null), (4 * Beat, new(RightGaze, 0), Step), (t, new(-1, 0), Step)));
        Sparks();
    }

    /// <summary>
    /// Compacting, 1.8 s: squashed flat and wide with its eyes shut (or cursor out), holds it, then springs up past its
    /// height.
    /// </summary>
    private void Squash()
    {
        const float t = 1.8f;
        var flat = new Vector2(1.18f, 0.58f);
        var tall = new Vector2(0.9f, 1.14f);
        Loop(_body, "Scale", Factor(t,
            (0, Vector2.One, null), (0.45f, flat, CubicIn), (0.9f, flat, null), (1.05f, tall, QuadOut), (1.25f, Vector2.One, SineOut),
            (t, Vector2.One, null)));
        if (IsGrok)
        {
            Loop(_left, "Scale", Eyes());
            Loop(_right, "Scale", Eyes());
        }
        else
        {
            Loop(_right, "Scale", Shown(t, (0, true), (0.45f, false), (0.95f, true), (t, true)));
        }

        Vector2KeyFrameAnimation Eyes() => Factor(t, (0, Vector2.One, null), (0.45f, Shut, Step), (0.95f, Vector2.One, Step), (t, Vector2.One, null));
    }

    /// <summary>Needs you, 1.6 s: a double bounce under a bobbing "!", shaking side to side, then a blink.</summary>
    private void HandUp()
    {
        const float t = 1.6f;
        var shake = IsGrok ? 14 : 8;
        AlertBounce();
        var turns = new (float, float, CompositionEasingFunction?)[10];
        for (var k = 0; k < 8; k++)
        {
            turns[k] = (k * 0.1f, k == 0 ? 0 : k % 2 == 0 ? shake : -shake, SineInOut);
        }

        turns[8] = (0.8f, 0, SineInOut);
        turns[9] = (t, 0, null);
        Loop(_ball, "RotationAngleInDegrees", Turn(t, turns));
        Blink(Loop, t, 1.1f);
    }

    /// <summary>
    /// Waiting for your next prompt: a slow breath. Grok, 2 s, looks up at you, rocks twice and blinks. Codex's cursor
    /// blinks like a terminal's would.
    /// </summary>
    private void Tap()
    {
        var t = IsGrok ? 2 : 4 * Cursor;
        Loop(_body, "Scale", Factor(t, (0, Vector2.One, null), (t / 2, new(1.03f, 0.96f), SineInOut), (t, Vector2.One, SineInOut)));
        if (IsGrok)
        {
            _face.Offset = new Vector2(0, -1) * Px;
            Loop(_ball, "RotationAngleInDegrees", Turn(t,
                (0, 0, null), (0.2f, -8, QuadOut), (0.4f, 0, CubicIn), (0.6f, -8, QuadOut), (0.8f, 0, CubicIn), (t, 0, null)));
            Blink(Loop, t, 1.3f);
        }
        else
        {
            Loop(_right, "Scale", Shown(2 * Cursor, (0, true), (Cursor, false), (2 * Cursor, true)));
        }
    }

    /// <summary>
    /// Done! One hop from a crouch, landing with a squash. Grok does a full somersault on the way, Codex puffs up and
    /// wags.
    /// </summary>
    private void Celebrate()
    {
        const float t = 1.1f;
        Hop();
        var crouch = new Vector2(1.1f, 0.82f);
        var top = IsGrok ? Vector2.One : new Vector2(1.12f, 1.12f);
        Once(_body, "Scale", Factor(t,
            (0, Vector2.One, null), (0.1f, crouch, CubicIn), (0.25f, Vector2.One, QuadOut), (0.5f, top, SineOut), (0.7f, top, null),
            (0.9f, Vector2.One, CubicIn), (0.95f, crouch, QuadOut), (t, Vector2.One, QuadOut)));

        // The somersault ends by jumping from 360° to the same pose at 0°, so nothing has to unwind afterwards.
        Once(_ball, "RotationAngleInDegrees", IsGrok
            ? Turn(t, (0, 0, null), (0.1f, 0, null), (0.88f, 360, SineInOut), (t, 0, Step))
            : Turn(t, (0, 0, null), (0.1f, 0, null), (0.35f, -12, SineInOut), (0.6f, 12, SineInOut), (0.88f, 0, SineInOut), (t, 0, null)));
    }

    /// <summary>
    /// Blinks at each time: Grok squeezes both eyes shut for 90 ms, Codex's cursor goes out for one beat of a
    /// terminal's blink. <paramref name="run"/> is <see cref="MascotCharacter.Loop"/> or
    /// <see cref="MascotCharacter.Once"/>.
    /// </summary>
    private void Blink(Action<CompositionObject, string, KeyFrameAnimation> run, float total, params float[] at)
    {
        var (shut, length) = IsGrok ? (Shut, 0.09f) : (Vector2.Zero, Cursor);
        (float, Vector2, CompositionEasingFunction?)[] keys =
        [
            (0, Vector2.One, null), .. at.SelectMany(a => new[] { (a, shut, (CompositionEasingFunction?)Step), (a + length, Vector2.One, Step) }),
            (total, Vector2.One, null),
        ];
        run(_right, "Scale", Factor(total, keys));
        if (IsGrok)
        {
            run(_left, "Scale", Factor(total, keys));
        }
    }

    // ---- Shapes ----

    /// <summary>A filled logo outline, in a group that pivots on the middle of the outline.</summary>
    private CompositionContainerShape Outline(IReadOnlyList<LogoSegment> segments, CompositionBrush fill)
    {
        using var builder = new CanvasPathBuilder(CanvasDevice.GetSharedDevice());
        foreach (var s in segments)
        {
            switch (s.Kind)
            {
                case 'M':
                    builder.BeginFigure(s.To * Cell);
                    break;
                case 'L':
                    builder.AddLine(s.To * Cell);
                    break;
                case 'C':
                    builder.AddCubicBezier(s.A * Cell, s.B * Cell, s.To * Cell);
                    break;
                default:
                    builder.EndFigure(CanvasFigureLoop.Closed);
                    break;
            }
        }

        using var geometry = CanvasGeometry.CreatePath(builder);
        var bounds = geometry.ComputeBounds();
        var shape = Compositor.CreateSpriteShape(Compositor.CreatePathGeometry(new CompositionPath(geometry)));
        shape.FillBrush = fill;
        var group = Compositor.CreateContainerShape();
        group.CenterPoint = new Vector2((float)(bounds.X + (bounds.Width / 2)), (float)(bounds.Y + (bounds.Height / 2)));
        group.Shapes.Add(shape);
        return group;
    }

    private CompositionColorBrush Solid(string key) => Dots.DotBrushes.For(Compositor).Color(ResourceColor(key));

    /// <summary>The top-to-bottom gradient from the logo file itself.</summary>
    private CompositionLinearGradientBrush Gradient(params string[] keys)
    {
        var brush = Compositor.CreateLinearGradientBrush();
        brush.StartPoint = new Vector2(0.5f, 0);
        brush.EndPoint = new Vector2(0.5f, 1);
        for (var i = 0; i < keys.Length; i++)
        {
            brush.ColorStops.Add(Compositor.CreateColorGradientStop(i / (keys.Length - 1f), ResourceColor(keys[i])));
        }

        return brush;
    }
}
