using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;

namespace Notch.App.Controls.Dither;

/// <summary>The one Win2D graphics device all the dithered controls draw with. UI thread only.</summary>
internal static class DitherGraphics
{
    private static CompositionGraphicsDevice? _device;

    public static CompositionGraphicsDevice For(Compositor compositor) =>
        _device ??= CanvasComposition.CreateCompositionGraphicsDevice(compositor, CanvasDevice.GetSharedDevice());
}
