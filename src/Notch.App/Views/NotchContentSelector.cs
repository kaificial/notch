using Notch.App.ViewModels;
using Notch.App.Views.Agents;
using Notch.Core.Activities;
using Notch.Core.Agents;
using Notch.Core.Manager;
using Notch.Agents;
using Microsoft.UI.Xaml;

namespace Notch.App.Views;

/// <summary>
/// What the pill shows: a view and its size in DIPs. A null <see cref="Height"/> means "measure the view".
/// </summary>
/// <param name="MaxHeight">The most a measured height can be. Null = the shared <c>ExpandedMaxHeight</c> token.</param>
public sealed record ContentChoice(FrameworkElement? View, double Width, double? Height, double? MaxHeight = null);

/// <summary>
/// Picks the view for (primary activity, notch state). We make each view the first time it's needed and reuse it, so
/// switching states doesn't parse XAML all over again. Anything else gets a null view and the fallback size.
/// </summary>
public sealed class NotchContentSelector
{
    private readonly AgentSessionViewModel _session;
    private readonly AgentManagerViewModel _agents;
    private AgentCompactView? _compact;
    private AgentExpandedView? _card;
    private AgentManagerView? _manager;

    public NotchContentSelector(AgentSessionViewModel session, AgentManagerViewModel agents)
    {
        _session = session;
        session.LayoutChanged += (_, e) => LayoutChanged?.Invoke(this, e);
        agents.LayoutChanged += (_, e) => LayoutChanged?.Invoke(this, e);
        _agents = agents;
    }

    /// <summary>What's showing might need a different size now (e.g. the subagent rows changed).</summary>
    public event EventHandler? LayoutChanged;

    public ContentChoice Select(Activity? primary, NotchState state, Func<NotchState, (double Width, double Height)> fallbackSize)
    {
        if (primary?.State is AgentRosterState && state == NotchState.Expanded)
        {
            return new(_manager ??= new AgentManagerView(_agents), Token("AgentManagerWidth"), null, Token("AgentManagerMaxHeight"));
        }

        if (primary?.State is AgentSessionState)
        {
            // Expanded: the permission or question card, measured to fit what's in it.
            return state switch
            {
                NotchState.Expanded => new(
                    _card ??= new AgentExpandedView(_session),
                    Token("ClaudeCodeExpandedWidth"),
                    null,
                    Token("ClaudeCodeExpandedMaxHeight")),
                _ => new(_compact ??= new AgentCompactView(_session), 0, Token("CompactHeight")), // the notch gives it its width
            };
        }

        var (w, h) = fallbackSize(state);
        return new(null, w, h);
    }

    private static double Token(string key) => (double)Application.Current.Resources[key];
}
