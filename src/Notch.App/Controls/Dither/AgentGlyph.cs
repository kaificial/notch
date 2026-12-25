using System.Numerics;
using Notch.App.Controls.Dots;
using Notch.Core.Agents;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.Graphics.DirectX;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.UI;

namespace Notch.App.Controls.Dither;

/// <summary>
/// The little dither animation beside an agent's state text. <see cref="AgentGlyphs"/> gives the frames for
/// <see cref="Phase"/>. We paint them once, side by side, into one composition surface (filled rects only, each cell a
/// whole number of device pixels), then a step keyframe slides that sheet under a one-frame clip. So no C# runs per
/// frame. If it's hidden, unloaded or "Animation effects" is off, you get one still frame (the last one for Done /
/// Failed). Idle has no glyph and takes no space. It's just decoration, since the state text already says it.
/// </summary>
public sealed partial class AgentGlyph : DotElement
{
    public static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        nameof(Phase), typeof(AgentPhase), typeof(AgentGlyph), new PropertyMetadata(AgentPhase.Idle, OnLayoutChanged));

    public static readonly DependencyProperty VendorProperty = DependencyProperty.Register(
        nameof(Vendor), typeof(AgentVendor), typeof(AgentGlyph), new PropertyMetadata(AgentVendor.Claude, OnLayoutChanged));

    private SpriteVisual? _sheet;
    private GlyphAnimation? _animation;
    private float _frameWidth;
    private bool _running;

    public AgentGlyph()
    {
        Root.Clip = Compositor.CreateInsetClip(); // only one frame of the sheet shows, the rest is clipped off
    }

    public AgentPhase Phase
    {
        get => (AgentPhase)GetValue(PhaseProperty);
        set => SetValue(PhaseProperty, value);
    }

    /// <summary>Whose session it is. The glyph is drawn in that agent's colour.</summary>
    public AgentVendor Vendor
    {
        get => (AgentVendor)GetValue(VendorProperty);
        set => SetValue(VendorProperty, value);
    }

    private float PixelScale => (float)(XamlRoot?.RasterizationScale ?? 1);

    private int CellPx => Math.Max(1, (int)MathF.Round((float)Notch.Core.Dots.Dither.CellDip * PixelScale));

    protected override Size MeasureOverride(Size availableSize) =>
        AgentGlyphs.For(Phase) is null
            ? new Size(0, 0)
            : new Size(AgentGlyphs.Cols * CellPx / PixelScale, AgentGlyphs.Rows * CellPx / PixelScale);

    protected override void Rebuild()
    {
        Root.Children.RemoveAll();
        _sheet = null;
        _running = false;
        _animation = AgentGlyphs.For(Phase);
        if (_animation is not { } a)
        {
            return;
        }

        var cellPx = CellPx;
        var frameWidthPx = a.Cols * cellPx;
        var heightPx = a.Rows * cellPx;
        var color = ResourceColor(Vendor switch
        {
            AgentVendor.Codex => "VendorCodexBrush",
            AgentVendor.Grok => "VendorGrokBrush",
            _ => "MascotBrush",
        });

        var graphics = DitherGraphics.For(Compositor);
        var surface = graphics.CreateDrawingSurface(
            new Size(frameWidthPx * a.FrameCount, heightPx), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
        using (var ds = CanvasComposition.CreateDrawingSession(surface))
        {
            ds.Clear(Color.FromArgb(0, 0, 0, 0));
            for (var f = 0; f < a.FrameCount; f++)
            {
                var cells = a.Frames[f];
                for (var y = 0; y < a.Rows; y++)
                {
                    for (var x = 0; x < a.Cols; x++)
                    {
                        var alpha = cells[(y * a.Cols) + x];
                        if (alpha > 0)
                        {
                            var c = Color.FromArgb((byte)MathF.Round(color.A * alpha), color.R, color.G, color.B);
                            ds.FillRectangle((f * frameWidthPx) + (x * cellPx), y * cellPx, cellPx, cellPx, c);
                        }
                    }
                }
            }
        }

        _frameWidth = frameWidthPx / PixelScale;
        _sheet = Compositor.CreateSpriteVisual();
        _sheet.Brush = Compositor.CreateSurfaceBrush(surface);
        _sheet.Size = new Vector2(_frameWidth * a.FrameCount, heightPx / PixelScale);
        _sheet.Offset = new Vector3(-StillFrame(a) * _frameWidth, 0, 0);
        Root.Children.InsertAtTop(_sheet);
    }

    protected override void ApplyMotion()
    {
        if (_sheet is null || _animation is not { } a)
        {
            return;
        }

        var live = IsLive && a.FrameCount > 1;
        if (live == _running)
        {
            return;
        }

        _running = live;
        if (!live)
        {
            _sheet.StopAnimation("Offset.X");
            _sheet.Offset = new Vector3(-StillFrame(a) * _frameWidth, 0, 0);
            return;
        }

        // Frame i shows from i/n to (i+1)/n. Each key jumps (step easing) to the next frame when it's time.
        var step = Compositor.CreateStepEasingFunction(1);
        step.IsFinalStepSingleFrame = true;
        var anim = Compositor.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(0, 0);
        for (var i = 1; i < a.FrameCount; i++)
        {
            anim.InsertKeyFrame(i / (float)a.FrameCount, -i * _frameWidth, step);
        }

        anim.InsertKeyFrame(1, -(a.FrameCount - 1) * _frameWidth, step);
        anim.Duration = TimeSpan.FromMilliseconds(a.FrameMs * a.FrameCount);
        if (a.Loops)
        {
            anim.IterationBehavior = AnimationIterationBehavior.Forever;
        }
        else
        {
            anim.IterationBehavior = AnimationIterationBehavior.Count;
            anim.IterationCount = 1; // a one-shot stays on its last frame
        }

        _sheet.StartAnimation("Offset.X", anim);
    }

    /// <summary>
    /// What to show when we're not animating: the end state for one-shots, or a frame that looks right for loops.
    /// </summary>
    private static int StillFrame(GlyphAnimation a) => a.Loops ? a.FrameCount / 3 : a.FrameCount - 1;

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var glyph = (AgentGlyph)d;
        glyph.InvalidateMeasure();
        glyph.Invalidate();
    }
}
