using System.Numerics;
using Notch.Core.Mascot;
using Microsoft.UI.Composition;
using Windows.Foundation;

namespace Notch.App.Controls.Mascot;

/// <summary>
/// Claude's pixel mascot on the notch: a body, two arms, two eyes and four legs on an even 12 × 8 cell grid, so every
/// edge is crisp and both sides match. Each part that moves is a <see cref="CompositionContainerShape"/>. Mood changes,
/// props and the idle rest come from <see cref="MascotCharacter"/>.
/// </summary>
public sealed partial class ClaudeMascot : MascotCharacter
{
    // ---- Art, in cells ----

    private const int LegTop = 6, LegHeight = 2;
    private static readonly Rect Body = new(2, 0, 8, 6);
    private static readonly Rect LeftArm = new(0, 2, 2, 2);
    private static readonly Rect RightArm = new(10, 2, 2, 2);
    private static readonly Rect[] Eyes = [new(3, 1, 1, 1), new(8, 1, 1, 1)];
    private static readonly int[] LegColumns = [2, 4, 7, 9];

    // ---- Motion (times in seconds, distances in screen pixels) ----

    /// <summary>The look-around: the body tilts this much about its bottom middle and shifts (±1, −1) pixels.</summary>
    private const float LeanDegrees = 3;

    /// <summary>The look-around: legs tilt about their feet (mirrored when leaning right).</summary>
    private static readonly float[] LeanLegRotation = [-7, -8, -8, -9];

    private CompositionContainerShape _body = null!;
    private CompositionContainerShape _leftArm = null!;
    private CompositionContainerShape _rightArm = null!;
    private CompositionContainerShape _eyes = null!;
    private CompositionContainerShape[] _legs = [];

    private protected override IEnumerable<CompositionContainerShape> Parts => [_body, _leftArm, _rightArm, _eyes, .. _legs];

    private protected override void Build(CompositionContainerShape all)
    {
        var color = ResourceColor("MascotBrush");
        var eye = ResourceColor("MascotEyeBrush");

        // Legs go first so the body covers their tops. Each one pivots on its foot.
        _legs = new CompositionContainerShape[LegColumns.Length];
        for (var i = 0; i < LegColumns.Length; i++)
        {
            var x = LegColumns[i];
            _legs[i] = Group(new Vector2(x + 0.5f, LegTop + LegHeight), (new Rect(x, LegTop, 1, LegHeight), color));
            all.Shapes.Add(_legs[i]);
        }

        // The body leans about its bottom middle, and the arms and eyes come along with it.
        _leftArm = Group(Vector2.Zero, (LeftArm, color));
        _rightArm = Group(Vector2.Zero, (RightArm, color));
        _eyes = Group(new Vector2(Columns / 2f, 1.5f), (Eyes[0], eye), (Eyes[1], eye));
        _body = Group(new Vector2(Columns / 2f, LegTop), (Body, color));
        _body.Shapes.Add(_leftArm);
        _body.Shapes.Add(_rightArm);
        _body.Shapes.Add(_eyes);

        all.Shapes.Add(_body);
        AddProps(all, _body);
    }

    // ---- Moods ----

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

    /// <summary>
    /// A 10 s routine: breathe, blink at 3.2 s, look left then right from 4.6 s (eyes, body and legs on one 0.4 s
    /// power2.out beat), back by 7.4 s, blink at 8.1 s, breathe again.
    /// </summary>
    private void Idle()
    {
        const float t = 10;
        var breath = new Vector2(0, 1);
        var left = new Vector2(-1, -1);
        var right = new Vector2(1, -1);
        Once(_body, "Offset", Move(t,
            (0, Vector2.Zero, null), (1.5f, breath, SineInOut), (3, Vector2.Zero, SineInOut),
            (4.6f, Vector2.Zero, null), (5, left, QuadOut), (5.8f, left, null), (6.2f, right, QuadOut),
            (7, right, null), (7.4f, Vector2.Zero, QuadOut), (8.5f, Vector2.Zero, null),
            (9.2f, breath, SineInOut), (t, Vector2.Zero, SineInOut)));
        Once(_body, "RotationAngleInDegrees", Lean(t, -LeanDegrees, LeanDegrees));
        Once(_eyes, "Offset", Move(t,
            (0, Vector2.Zero, null), (4.6f, Vector2.Zero, null), (5, new(-1, 0), QuadOut), (5.8f, new(-1, 0), null),
            (6.2f, new(1, 0), QuadOut), (7, new(1, 0), null), (7.4f, Vector2.Zero, QuadOut), (t, Vector2.Zero, null)));
        var shut = new Vector2(1, Px / Cell); // one pixel tall
        Once(_eyes, "Scale", Factor(t,
            (0, Vector2.One, null), (3.2f, Vector2.One, null), (3.26f, shut, null), (3.32f, Vector2.One, null),
            (8.1f, Vector2.One, null), (8.16f, shut, null), (8.22f, Vector2.One, null), (t, Vector2.One, null)));

        // The legs stretch as the body turns, so each one stays stuck under the body's tilted bottom edge (tucked in by
        // a device pixel). The high side reaches up further than the low side.
        for (var i = 0; i < _legs.Length; i++)
        {
            var mirror = _legs.Length - 1 - i;
            var (leftTilt, rightTilt) = (LeanLegRotation[i], -LeanLegRotation[mirror]);
            Once(_legs[i], "RotationAngleInDegrees", Lean(t, leftTilt, rightTilt));
            var l = new Vector2(1, LegReach(i, leftTilt, -LeanDegrees, left));
            var r = new Vector2(1, LegReach(i, rightTilt, LeanDegrees, right));
            Once(_legs[i], "Scale", Factor(t,
                (0, Vector2.One, null), (4.6f, Vector2.One, null), (5, l, QuadOut), (5.8f, l, null),
                (6.2f, r, QuadOut), (7, r, null), (7.4f, Vector2.One, QuadOut), (t, Vector2.One, null)));
        }
    }

    /// <summary>
    /// How much to stretch leg <paramref name="i"/> so it stays attached when the body leans (body offset in screen
    /// pixels).
    /// </summary>
    private float LegReach(int i, float legDegrees, float bodyDegrees, Vector2 bodyOffsetPx)
    {
        var pixel = 1f / CellPx; // one device pixel, in cells
        return MascotLegRig.Stretch(
            foot: new Vector2(LegColumns[i] + 0.5f, LegTop + LegHeight),
            legHeight: LegHeight,
            legDegrees: legDegrees,
            bodyPivot: new Vector2(Columns / 2f, LegTop),
            bodyDegrees: bodyDegrees,
            bodyOffset: bodyOffsetPx * pixel,
            overlap: pixel);
    }

    /// <summary>
    /// Steps on the spot in 125 ms beats: pairs of legs take turns lifting a pixel, body and arms bob, eyes look down.
    /// </summary>
    private void Working()
    {
        const float t = 2 * Beat;
        var up = new Vector2(0, -1);
        var down = new Vector2(0, 1);
        for (var i = 0; i < _legs.Length; i++)
        {
            var (a, b) = i % 2 == 0 ? (up, Vector2.Zero) : (Vector2.Zero, up);
            Loop(_legs[i], "Offset", Move(t, (0, a, null), (Beat, b, Step), (t, a, Step)));
        }

        Loop(_body, "Offset", Move(t, (0, Vector2.Zero, null), (Beat, down, Step), (t, Vector2.Zero, Step)));
        Loop(_leftArm, "Offset", Move(t, (0, down, null), (Beat, Vector2.Zero, Step), (t, down, Step)));
        Loop(_rightArm, "Offset", Move(t, (0, Vector2.Zero, null), (Beat, down, Step), (t, Vector2.Zero, Step)));
        _eyes.Offset = down * Px;
    }

    /// <summary>
    /// One hop: crouch 0.1 s power3.in (body and arms down 2), rise 0.42 s sine.out, hang, fall 0.2 s power3.in, then
    /// the arms go a pixel too far for 0.05 s.
    /// </summary>
    private void Celebrate()
    {
        const float t = 1.1f;
        var crouch = new Vector2(0, 2);
        Hop();
        Once(_body, "Offset", Move(t,
            (0, Vector2.Zero, null), (0.1f, crouch, CubicIn), (0.2f, Vector2.Zero, QuadOut), (t, Vector2.Zero, null)));
        foreach (var arm in new[] { _leftArm, _rightArm })
        {
            Once(arm, "Offset", Move(t,
                (0, Vector2.Zero, null), (0.1f, crouch, CubicIn), (0.2f, Vector2.Zero, QuadOut),
                (0.9f, Vector2.Zero, null), (0.95f, new(0, 1), QuadOut), (1, Vector2.Zero, QuadOut), (t, Vector2.Zero, null)));
        }
    }

    // ---- Agent moods ----

    /// <summary>
    /// Thinking, 2.4 s: the eyes drift up-left, hold, drift up-right, hold, and the body tilts along. The right hand
    /// sits by the head and taps a pixel. Three thought bubbles pop in one by one, the big one floats up a pixel, then
    /// they all pop.
    /// </summary>
    private void Ponder()
    {
        const float t = 2.4f;
        var upLeft = new Vector2(-1, -1);
        var upRight = new Vector2(1, -1);
        Loop(_eyes, "Offset", Move(t,
            (0, Vector2.Zero, null), (0.3f, upLeft, QuadOut), (1, upLeft, null), (1.3f, upRight, QuadOut), (2, upRight, null),
            (2.3f, Vector2.Zero, QuadOut), (t, Vector2.Zero, null)));
        Loop(_body, "RotationAngleInDegrees", Turn(t,
            (0, 0, null), (0.3f, -2, QuadOut), (1, -2, null), (1.3f, 2, QuadOut), (2, 2, null), (2.3f, 0, QuadOut), (t, 0, null)));

        var up = new Vector2(0, -CellPx);
        var tap = new Vector2(0, 1 - CellPx);
        var hand = new List<(float, Vector2, CompositionEasingFunction?)> { (0, up, null) };
        for (var k = 1; k <= 8; k++)
        {
            hand.Add((k * 0.3f, k % 2 == 1 ? tap : up, Step));
        }

        Loop(_rightArm, "Offset", Move(t, [.. hand]));

        ThoughtBubbles();
    }

    /// <summary>
    /// Reading, 1.6 s: holds a page in both hands, eyes stepping left → right along a line. At the line break the eyes
    /// snap back, and the page and body dip a pixel.
    /// </summary>
    private void Scan()
    {
        const float t = 1.6f;
        Page.Scale = Vector2.One;
        Loop(_eyes, "Offset", Move(t,
            (0, new(-1, 1), null), (0.35f, new(0, 1), Step), (0.7f, new(1, 1), Step), (1.2f, new(-1, 1), Step), (t, new(-1, 1), Step)));
        var dip = new Vector2(0, 1);
        Loop(Page, "Offset", Move(t, (0, Vector2.Zero, null), (1.2f, dip, Step), (1.35f, Vector2.Zero, Step), (t, Vector2.Zero, Step)));
        Loop(_body, "Offset", Move(t, (0, Vector2.Zero, null), (1.2f, dip, Step), (1.35f, Vector2.Zero, Step), (t, Vector2.Zero, Step)));
        var hold = new Vector2(0, -1);
        foreach (var arm in new[] { _leftArm, _rightArm })
        {
            Loop(arm, "Offset", Move(t, (0, hold, null), (t, hold, null)));
        }
    }

    /// <summary>
    /// Editing, 0.44 s: types on a little keyboard, hands taking turns on 110 ms beats. A key lights up under each
    /// stroke in a new spot, eyes on the keys, bobbing a pixel every other beat.
    /// </summary>
    private void Type()
    {
        const float b = 0.11f;
        const float t = 4 * b;
        var down = new Vector2(0, 1);
        Loop(_leftArm, "Offset", Move(t, (0, down, null), (b, Vector2.Zero, Step), (2 * b, down, Step), (3 * b, Vector2.Zero, Step), (t, down, Step)));
        Loop(_rightArm, "Offset", Move(t, (0, Vector2.Zero, null), (b, down, Step), (2 * b, Vector2.Zero, Step), (3 * b, down, Step), (t, Vector2.Zero, Step)));
        Loop(_body, "Offset", Move(t, (0, down, null), (b, Vector2.Zero, Step), (2 * b, Vector2.Zero, Step), (3 * b, down, Step), (t, down, Step)));
        _eyes.Offset = down * Px;

        Keys(b);
    }

    /// <summary>
    /// Running a command, 0.4 s: jogs on the spot leaning forward. Pairs of legs lift two pixels on 100 ms beats, arms
    /// pump the other way, eyes ahead, and two speed lines take turns streaking back behind it.
    /// </summary>
    private void Jog()
    {
        const float b = 0.1f;
        const float t = 4 * b;
        Loop(_body, "RotationAngleInDegrees", Turn(t, (0, 3, null), (t, 3, null)));
        var lift = new Vector2(0, -2);
        for (var i = 0; i < _legs.Length; i++)
        {
            var (a, z) = i % 2 == 0 ? (lift, Vector2.Zero) : (Vector2.Zero, lift);
            Loop(_legs[i], "Offset", Move(t, (0, a, null), (2 * b, z, Step), (t, a, Step)));
        }

        var bob = new Vector2(0, -1);
        Loop(_body, "Offset", Move(t, (0, Vector2.Zero, null), (b, bob, Step), (2 * b, Vector2.Zero, Step), (3 * b, bob, Step), (t, Vector2.Zero, Step)));
        Loop(_leftArm, "Offset", Move(t, (0, new(1, -1), null), (2 * b, new(-1, 1), Step), (t, new(1, -1), Step)));
        Loop(_rightArm, "Offset", Move(t, (0, new(-1, 1), null), (2 * b, new(1, -1), Step), (t, new(-1, 1), Step)));
        _eyes.Offset = new Vector2(1, 0) * Px;

        SpeedLines(b);
    }

    /// <summary>
    /// Browsing, 2.8 s: holds a telescope to its right eye and sweeps the horizon (body tilting ±2° on a sine). The
    /// lens glints twice per sweep.
    /// </summary>
    private void Lookout()
    {
        const float t = 2.8f;
        var hold = new Vector2(0, -CellPx);
        Loop(_rightArm, "Offset", Move(t, (0, hold, null), (t, hold, null)));
        Loop(_body, "RotationAngleInDegrees", Turn(t, (0, -2, null), (1.4f, 2, SineInOut), (t, -2, SineInOut)));
        _eyes.Offset = new Vector2(1, 0) * Px;
        Spyglass(t);
    }

    /// <summary>
    /// Delegating, 1 s: conducts. The left hand flicks up and out, then the right. The body and eyes follow each hand,
    /// and each flick tosses a spark of work up and away.
    /// </summary>
    private void Conduct()
    {
        const int beats = 8;
        const float t = beats * Beat;
        var body = new (float, Vector2, CompositionEasingFunction?)[beats + 1];
        var left = new (float, Vector2, CompositionEasingFunction?)[beats + 1];
        var right = new (float, Vector2, CompositionEasingFunction?)[beats + 1];
        var eyes = new (float, Vector2, CompositionEasingFunction?)[beats + 1];
        for (var k = 0; k <= beats; k++)
        {
            var beat = k % beats;
            var ease = k == 0 ? null : Step;
            var time = k * Beat;
            left[k] = (time, beat < 2 ? new(-1, -2) : Vector2.Zero, ease);
            right[k] = (time, beat is >= 4 and < 6 ? new(1, -2) : Vector2.Zero, ease);
            body[k] = (time, new(beat < 2 ? -1 : beat is >= 4 and < 6 ? 1 : 0, 0), ease);
            eyes[k] = (time, new(beat < 4 ? -1 : 1, 0), ease);
        }

        Loop(_leftArm, "Offset", Move(t, left));
        Loop(_rightArm, "Offset", Move(t, right));
        Loop(_body, "Offset", Move(t, body));
        Loop(_eyes, "Offset", Move(t, eyes));

        Sparks();
    }

    /// <summary>
    /// Compacting, 1.8 s: squashed flat and wide (eyes squeezed shut), holds it, then springs up past its height and
    /// settles. Squash and stretch about the feet.
    /// </summary>
    private void Squash()
    {
        const float t = 1.8f;
        var flat = new Vector2(1.1f, 0.66f);
        var tall = new Vector2(0.94f, 1.12f);
        Loop(_body, "Scale", Factor(t,
            (0, Vector2.One, null), (0.45f, flat, CubicIn), (0.9f, flat, null), (1.05f, tall, QuadOut), (1.25f, Vector2.One, SineOut),
            (t, Vector2.One, null)));
        var shut = new Vector2(1, Px / Cell);
        Loop(_eyes, "Scale", Factor(t, (0, Vector2.One, null), (0.45f, shut, Step), (0.95f, Vector2.One, Step), (t, Vector2.One, null)));
    }

    /// <summary>
    /// Needs you, 1.6 s: right hand up, waving a pixel each way on 200 ms beats, a quick double bounce, a "!" bobbing
    /// over the left shoulder, a blink.
    /// </summary>
    private void HandUp()
    {
        const float t = 1.6f;
        var c = (float)CellPx;
        var wave = new (float, Vector2, CompositionEasingFunction?)[9];
        for (var k = 0; k <= 8; k++)
        {
            wave[k] = (k * 0.2f, new(k % 2 == 0 ? -1 : 1, -c), k == 0 ? null : Step);
        }

        Loop(_rightArm, "Offset", Move(t, wave));
        AlertBounce();
        var shut = new Vector2(1, Px / Cell);
        Loop(_eyes, "Scale", Factor(t, (0, Vector2.One, null), (1.1f, shut, Step), (1.16f, Vector2.One, Step), (t, Vector2.One, null)));
    }

    /// <summary>
    /// Waiting for your next prompt, 2 s: looks up at you, taps the right foot twice, takes a slow breath, blinks, and
    /// drums the left hand once.
    /// </summary>
    private void Tap()
    {
        const float t = 2;
        var up = new Vector2(0, -1);
        Loop(_legs[^1], "Offset", Move(t,
            (0, Vector2.Zero, null), (0.2f, up, Step), (0.35f, Vector2.Zero, Step), (0.55f, up, Step), (0.7f, Vector2.Zero, Step),
            (t, Vector2.Zero, null)));
        Loop(_eyes, "Offset", Move(t, (0, up, null), (t, up, null)));
        var shut = new Vector2(1, Px / Cell);
        Loop(_eyes, "Scale", Factor(t, (0, Vector2.One, null), (1.3f, shut, Step), (1.36f, Vector2.One, Step), (t, Vector2.One, null)));
        Loop(_body, "Offset", Move(t, (0, Vector2.Zero, null), (1, new(0, 1), SineInOut), (t, Vector2.Zero, SineInOut)));
        Loop(_leftArm, "Offset", Move(t,
            (0, Vector2.Zero, null), (1.5f, new(0, 1), Step), (1.6f, Vector2.Zero, Step), (1.7f, new(0, 1), Step), (1.8f, Vector2.Zero, Step),
            (t, Vector2.Zero, null)));
    }
}
