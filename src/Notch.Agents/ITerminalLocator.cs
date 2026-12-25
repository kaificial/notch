namespace Notch.Agents;

/// <summary>Finds and shows the terminal a session runs in. The App does this with Win32.</summary>
public interface ITerminalLocator
{
    /// <summary>
    /// The window that belongs to process <paramref name="processId"/>, or to its closest ancestor that has one. 0 if
    /// there isn't any.
    /// </summary>
    nint FindWindow(int processId);

    /// <summary>
    /// Brings <paramref name="window"/> to the front. If that's no good, tries a terminal or editor window with the
    /// session or its folder in the title. If that fails too, opens a new terminal in <paramref name="folder"/>.
    /// </summary>
    void Show(nint window, string? title, string label, string folder);
}
