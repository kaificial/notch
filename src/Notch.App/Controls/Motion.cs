using System.Numerics;
using Notch.App.Controls.Dots;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;

namespace Notch.App.Controls;

/// <summary>
/// The motion the expanded views share: our usual ease-out curve, and springs that run off tokens. Every caller checks
/// <see cref="Enabled"/> and goes straight to the end state when "Animation effects" is off. UI thread only.
/// </summary>
internal static class Motion
{
    /// <summary>The system "Animation effects" setting.</summary>
    public static bool Enabled => DotMotion.Instance.AnimationsEnabled;

    public static TimeSpan Ms(string token) => TimeSpan.FromMilliseconds(Math.Max(1, DotResources.Double(token)));

    /// <summary>Expo-style ease-out (0.16, 1, 0.3, 1): starts fast, settles slow and gentle.</summary>
    public static CubicBezierEasingFunction EaseOut(Compositor c) =>
        c.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f));

    /// <summary>Soft ease-out (0.33, 1, 0.68, 1) for the small stuff (hover, letting go of a press).</summary>
    public static CubicBezierEasingFunction EaseSoft(Compositor c) =>
        c.CreateCubicBezierEasingFunction(new Vector2(0.33f, 1f), new Vector2(0.68f, 1f));

    /// <summary>
    /// A spring from the damping/period tokens. Our period tokens are undamped oscillation periods, but Composition's
    /// Period acts like 1/ω₀ (see NotchHost.Spring), so we convert with T / 2π.
    /// </summary>
    public static SpringVector2NaturalMotionAnimation SpringVector2(Compositor c, string dampingToken, string periodToken, Vector2 final)
    {
        var spring = c.CreateSpringVector2Animation();
        spring.DampingRatio = (float)DotResources.Double(dampingToken);
        spring.Period = TimeSpan.FromMilliseconds(DotResources.Double(periodToken) / (2 * Math.PI));
        spring.FinalValue = final;
        return spring;
    }
}

/// <summary>
/// Makes buttons feel pressed (set <c>controls:PressMotion.IsEnabled="True"</c> in a style). The button shrinks to
/// <c>PressScale</c> while you hold it and springs back when you let go. It only scales, on the compositor, about the
/// centre, and does nothing with animations off. Hover is the overlay fade in the template.
/// </summary>
public static class PressMotion
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(PressMotion), new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly PointerEventHandler Pressed = (s, _) => Press((UIElement)s, down: true);
    private static readonly PointerEventHandler Released = (s, _) => Press((UIElement)s, down: false);

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }

        // handledEventsToo, because Button marks presses as handled before they get to us.
        if ((bool)e.NewValue)
        {
            element.AddHandler(UIElement.PointerPressedEvent, Pressed, true);
            element.AddHandler(UIElement.PointerReleasedEvent, Released, true);
            element.AddHandler(UIElement.PointerCanceledEvent, Released, true);
            element.AddHandler(UIElement.PointerCaptureLostEvent, Released, true);
            element.AddHandler(UIElement.PointerExitedEvent, Released, true);
        }
        else
        {
            element.RemoveHandler(UIElement.PointerPressedEvent, Pressed);
            element.RemoveHandler(UIElement.PointerReleasedEvent, Released);
            element.RemoveHandler(UIElement.PointerCanceledEvent, Released);
            element.RemoveHandler(UIElement.PointerCaptureLostEvent, Released);
            element.RemoveHandler(UIElement.PointerExitedEvent, Released);
        }
    }

    private static void Press(UIElement element, bool down)
    {
        if (!Motion.Enabled || element is FrameworkElement { ActualWidth: <= 0 })
        {
            return;
        }

        if (down && element is Control { IsEnabled: false })
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(element);
        var fe = (FrameworkElement)element;
        visual.CenterPoint = new Vector3((float)(fe.ActualWidth / 2), (float)(fe.ActualHeight / 2), 0);
        var c = visual.Compositor;
        var target = down ? (float)DotResources.Double("PressScale") : 1f;
        var anim = c.CreateVector3KeyFrameAnimation();
        anim.InsertKeyFrame(1f, new Vector3(target, target, 1), down ? Motion.EaseSoft(c) : Motion.EaseOut(c));
        anim.Duration = Motion.Ms(down ? "PressDownMs" : "PressUpMs");
        visual.StartAnimation(nameof(Visual.Scale), anim);
    }
}
