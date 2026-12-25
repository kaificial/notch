using System.Numerics;
using Notch.App.Controls.Dots;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;

namespace Notch.App.Controls;

/// <summary>
/// An inner card: flat near-black fill, hairline edge, radius 20. If <see cref="IsError"/> is set, a red
/// <see cref="DotField"/> wash spreads from the bottom-left corner under the content.
/// </summary>
public sealed partial class NotchCard : ContentControl
{
    public static readonly DependencyProperty IsErrorProperty = DependencyProperty.Register(
        nameof(IsError), typeof(bool), typeof(NotchCard), new PropertyMetadata(false, (d, _) => ((NotchCard)d).ApplyWash()));

    private DotField? _field;

    public NotchCard()
    {
        Style = (Style)Application.Current.Resources["NotchCardStyle"];
        IsTabStop = false;
    }

    public bool IsError
    {
        get => (bool)GetValue(IsErrorProperty);
        set => SetValue(IsErrorProperty, value);
    }

    /// <summary>
    /// Dot reveal: the wash sweeps in once, left → right, over 240 ms, after <paramref name="delay"/>. The notch calls
    /// this when the card's view comes in. Skipped if animations are off or there's no wash.
    /// </summary>
    public void Reveal(TimeSpan delay)
    {
        if (_field is not { Visibility: Visibility.Visible } field || !DotMotion.Instance.IsLive(XamlRoot))
        {
            return;
        }

        var visual = ElementCompositionPreview.GetElementVisual(field);
        var compositor = visual.Compositor;
        var width = (float)Math.Max(1, field.ActualWidth > 0 ? field.ActualWidth : ActualWidth);
        var clip = compositor.CreateInsetClip(0, 0, width, 0);
        visual.Clip = clip;

        var duration = TimeSpan.FromMilliseconds(DotResources.Double("DotRevealMs"));
        var sweep = compositor.CreateScalarKeyFrameAnimation();
        sweep.InsertKeyFrame(0f, width);
        sweep.InsertKeyFrame(1f, 0f, compositor.CreateCubicBezierEasingFunction(new Vector2(0.16f, 1f), new Vector2(0.3f, 1f)));
        sweep.Duration = duration;
        sweep.DelayTime = delay;
        sweep.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
        clip.StartAnimation(nameof(InsetClip.RightInset), sweep);
    }

    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _field = GetTemplateChild("PART_Wash") as DotField;
        ApplyWash();
    }

    private void ApplyWash()
    {
        if (_field is null)
        {
            return;
        }

        var appearing = IsError && _field.Visibility == Visibility.Collapsed;
        _field.Visibility = IsError ? Visibility.Visible : Visibility.Collapsed;
        if (IsError)
        {
            _field.Foreground = DotResources.TryBrush(this, "RedBrush");
        }

        // If the wash turns on in a card that's already up, fade it in.
        if (appearing && IsLoaded && DotMotion.Instance.IsLive(XamlRoot))
        {
            var visual = ElementCompositionPreview.GetElementVisual(_field);
            var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f);
            fade.Duration = TimeSpan.FromMilliseconds(DotResources.Double("DotRevealMs"));
            visual.StartAnimation(nameof(Visual.Opacity), fade);
        }
    }
}
