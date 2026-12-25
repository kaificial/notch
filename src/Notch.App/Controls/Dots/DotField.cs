using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Microsoft.Graphics.DirectX;
using Windows.UI;

namespace Notch.App.Controls.Dots;

/// <summary>
/// A wash made of dots that hints at the state: a tiled dot pattern in <c>Foreground</c> at ~50 %, fading out from the
/// bottom-left corner (gone by ~62 %). It's one surface drawn with Win2D (the fade is baked into each dot's alpha),
/// redrawn only when the size, theme or DPI changes. No effect graph, no animation, nothing per frame.
/// </summary>
public sealed partial class DotField : DotElement
{
    private CompositionGraphicsDevice? _graphics;
    private CompositionDrawingSurface? _tile;

    public DotField()
    {
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        IsHitTestVisible = false;
    }

    protected override Size MeasureOverride(Size availableSize) => new(0, 0);

    protected override void Rebuild()
    {
        Root.Children.RemoveAll();
        if (ActualWidth <= 0 || ActualHeight <= 0 || XamlRoot is null)
        {
            return;
        }

        var color = WithOpacity(ColorOf(Foreground, "AccentBrush"), Token("DotFieldOpacity"));
        if (color.A == 0)
        {
            return;
        }

        // Draw the whole field (dots + fade) once, into a surface that matches the pixels. We tried a
        // CompositionMaskBrush over a BorderEffect/Transform2DEffect brush, and it threw "There was a configuration
        // error in the graph" (COMException 0x80004005) the first time the wash showed up. So no effect graph or mask
        // brush here.
        var scale = XamlRoot.RasterizationScale;
        var pitch = Token("DotFieldPitch");
        var pitchPx = Math.Max(2, (int)Math.Round(pitch * scale));
        var radiusPx = (float)(Token("DotFieldDotRadius") * pitchPx / pitch);
        var widthPx = Math.Max(1, (int)Math.Ceiling(ActualWidth * scale));
        var heightPx = Math.Max(1, (int)Math.Ceiling(ActualHeight * scale));
        var falloff = (float)Math.Clamp(Token("DotFieldFalloff"), 0.05, 1);

        DrawField(widthPx, heightPx, pitchPx, radiusPx, color, falloff);

        var brush = Compositor.CreateSurfaceBrush(_tile);
        brush.Stretch = CompositionStretch.Fill;
        Root.Children.InsertAtTop(Sprite(brush, new Vector2((float)ActualWidth, (float)ActualHeight)));
    }

    protected override void ApplyMotion()
    {
        // Doesn't move.
    }

    private void DrawField(int widthPx, int heightPx, int pitchPx, float radiusPx, Color color, float falloff)
    {
        _graphics ??= CanvasComposition.CreateCompositionGraphicsDevice(Compositor, CanvasDevice.GetSharedDevice());
        _tile = _graphics.CreateDrawingSurface(new Size(widthPx, heightPx), DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
        using var ds = CanvasComposition.CreateDrawingSession(_tile);
        ds.Clear(Colors.Transparent);

        var half = pitchPx / 2f;
        for (var y = half; y < heightPx + radiusPx; y += pitchPx)
        {
            for (var x = half; x < widthPx + radiusPx; x += pitchPx)
            {
                var alpha = Mask(x, y);
                if (alpha > 0.004f)
                {
                    ds.FillCircle(x, y, radiusPx, Color.FromArgb((byte)Math.Round(color.A * alpha), color.R, color.G, color.B));
                }
            }
        }

        // Elliptical fade (radii = full size): solid at the corner, 0 at `falloff`.
        float Mask(float x, float y)
        {
            var dx = x / widthPx;
            var dy = (y - heightPx) / heightPx;
            var d = MathF.Sqrt((dx * dx) + (dy * dy));
            return Math.Clamp(1 - (d / falloff), 0, 1);
        }
    }

    private SpriteVisual Sprite(CompositionBrush brush, Vector2 size)
    {
        var sprite = Compositor.CreateSpriteVisual();
        sprite.Size = size;
        sprite.Brush = brush;
        return sprite;
    }
}
