namespace Notch.App.Controls;

/// <summary>
/// A view that lives inside the pill. The host tells it when it's on screen, so it can start or stop its animations.
/// </summary>
public interface INotchContentView
{
    /// <summary>True while this is what the pill is showing and the notch is visible.</summary>
    void SetShown(bool shown);
}
