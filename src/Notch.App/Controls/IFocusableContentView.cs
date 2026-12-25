namespace Notch.App.Controls;

/// <summary>
/// A pill view with an obvious place to start on the keyboard (a card's main button). Only used when a hotkey opened
/// the notch and it took focus. Otherwise it never steals focus.
/// </summary>
public interface IFocusableContentView
{
    void FocusDefault();
}
