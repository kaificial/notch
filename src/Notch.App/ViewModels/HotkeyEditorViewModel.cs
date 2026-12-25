using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Notch.App.Hosting;
using Notch.Core.Settings;

namespace Notch.App.ViewModels;

/// <summary>
/// One hotkey on the General page. Edits wait until you press a button, so we never register the half-finished
/// combinations along the way. UI thread only.
/// </summary>
public sealed partial class HotkeyEditorViewModel : ObservableObject, IDisposable
{
    private readonly HotkeyService _hotkeys;
    private readonly NotchHotkey _hotkey;
    private readonly HotkeyGesture _default;
    private readonly string _purpose;
    private readonly Action<string> _save;

    /// <param name="saved">The gesture in settings.</param>
    /// <param name="defaultGesture">What Reset goes back to.</param>
    /// <param name="save">Writes a gesture to settings once it's registered.</param>
    public HotkeyEditorViewModel(
        HotkeyService hotkeys, NotchHotkey hotkey, string title, string purpose, string saved, string defaultGesture, Action<string> save)
    {
        _hotkeys = hotkeys;
        _hotkey = hotkey;
        _purpose = purpose;
        _save = save;
        _default = HotkeyGesture.Parse(defaultGesture);
        Title = title;
        Edit(HotkeyGesture.TryParse(saved, out var gesture) ? gesture : _default);
        UpdateStatus();
        _hotkeys.StatusChanged += OnStatusChanged;
    }

    public string Title { get; }

    public string Description => $"Now {Current}. {_purpose}";

    public string SaveLabel => $"Save hotkey: {Title}";

    public string ResetLabel => $"Reset hotkey to {_default}: {Title}";

    [ObservableProperty]
    public partial bool Win { get; set; }

    [ObservableProperty]
    public partial bool Ctrl { get; set; }

    [ObservableProperty]
    public partial bool Alt { get; set; }

    [ObservableProperty]
    public partial bool Shift { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeySelection))]
    public partial string Key { get; set; } = string.Empty;

    /// <summary><see cref="Key"/> as an object, because that's what ComboBox.SelectedItem wants.</summary>
    public object? KeySelection
    {
        get => Key;
        set
        {
            if (value is string key)
            {
                Key = key;
            }
        }
    }

#pragma warning disable CA1822 // x:Bind needs an instance member
    public IReadOnlyList<string> Keys => HotkeyGesture.SupportedKeys;
#pragma warning restore CA1822

    /// <summary>The gesture in use, e.g. "Win+Alt+N".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    public partial string Current { get; private set; } = string.Empty;

    [ObservableProperty]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    public partial bool MessageIsError { get; private set; }

    public void Dispose() => _hotkeys.StatusChanged -= OnStatusChanged;

    [RelayCommand]
    private void Apply()
    {
        var modifiers = (Win ? HotkeyModifiers.Win : 0) | (Ctrl ? HotkeyModifiers.Ctrl : 0)
            | (Alt ? HotkeyModifiers.Alt : 0) | (Shift ? HotkeyModifiers.Shift : 0);
        if (!HotkeyGesture.TryParse(new HotkeyGesture(modifiers, Key).ToString(), out var gesture))
        {
            Say("Choose Win, Ctrl or Alt (Shift alone isn't enough) and a key.", isError: true);
            return;
        }

        if (!_hotkeys.TryApply(_hotkey, gesture))
        {
            Say($"{gesture} is already in use by Notch, another app or Windows. Pick another combination.", isError: true);
            return;
        }

        _save(gesture.ToString());
        Edit(gesture);
        Say($"Hotkey set to {gesture}.", isError: false);
    }

    [RelayCommand]
    private void Reset()
    {
        Edit(_default);
        Apply();
    }

    private void OnStatusChanged(object? sender, EventArgs e) => UpdateStatus();

    /// <summary>Status based on what's actually registered. Doesn't touch the edit you haven't saved yet.</summary>
    private void UpdateStatus()
    {
        if (_hotkeys.Registered(_hotkey) is { } registered)
        {
            Current = registered.ToString();
        }

        if (_hotkeys.Unavailable(_hotkey) is { } taken)
        {
            Say($"{taken} is used by another app, so Notch can't use it. Pick another combination.", isError: true);
        }
    }

    private void Edit(HotkeyGesture gesture)
    {
        Current = gesture.ToString();
        Win = gesture.Modifiers.HasFlag(HotkeyModifiers.Win);
        Ctrl = gesture.Modifiers.HasFlag(HotkeyModifiers.Ctrl);
        Alt = gesture.Modifiers.HasFlag(HotkeyModifiers.Alt);
        Shift = gesture.Modifiers.HasFlag(HotkeyModifiers.Shift);
        Key = gesture.Key;
    }

    private void Say(string message, bool isError)
    {
        Message = message;
        MessageIsError = isError;
    }
}
