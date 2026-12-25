using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Notch.App.ViewModels;

namespace Notch.App.Views.Agents;

/// <summary>One session's detail inside <see cref="AgentManagerView"/>, which sets <see cref="ViewModel"/>.</summary>
public sealed partial class AgentDetailView : UserControl
{
    public AgentDetailView()
    {
        InitializeComponent();
    }

    public AgentManagerViewModel? ViewModel
    {
        get;
        set
        {
            field = value;
            Bindings.Update();
        }
    }

    public static Thickness Indent(bool isSubagent) => isSubagent ? (Thickness)Application.Current.Resources["AgentSubagentMargin"] : default;

    public void FocusBack(FocusState how) => BackButton.Focus(how);
}
