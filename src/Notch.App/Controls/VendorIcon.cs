using Notch.Core.Agents;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Notch.App.Controls;

/// <summary>
/// A vendor's vector icon for the settings and first-run windows. Picks <c>VendorIcon{Vendor}Template</c> from
/// Themes/VendorIcons.xaml. Size it with the <c>VendorIconSize</c> tokens. It's decoration (hidden from UI Automation),
/// because the heading or text beside it names the agent.
/// </summary>
public sealed partial class VendorIcon : ContentControl
{
    public static readonly DependencyProperty VendorProperty = DependencyProperty.Register(
        nameof(Vendor), typeof(AgentVendor), typeof(VendorIcon), new PropertyMetadata(AgentVendor.Claude, (d, _) => ((VendorIcon)d).Pick()));

    public VendorIcon()
    {
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAccessibilityView(this, AccessibilityView.Raw);
        Pick();
    }

    public AgentVendor Vendor
    {
        get => (AgentVendor)GetValue(VendorProperty);
        set => SetValue(VendorProperty, value);
    }

    private void Pick()
    {
        ContentTemplate = Application.Current.Resources.TryGetValue($"VendorIcon{Vendor}Template", out var t) ? t as DataTemplate : null;
        Content = Vendor; // the template needs some content to render, anything but null will do
    }
}
