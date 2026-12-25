namespace Notch.Core.Settings;

/// <summary>
/// Where the settings text lives. It's behind an interface so we can test <see cref="SettingsService"/> without a disk.
/// </summary>
public interface ISettingsStorage
{
    /// <summary>The stored text, or null if nothing's been saved yet.</summary>
    Task<string?> ReadAsync(CancellationToken ct);

    /// <summary>Swaps out the stored text atomically (a crash mid-write never leaves you with half a file).</summary>
    Task WriteAsync(string text, CancellationToken ct);

    /// <summary>
    /// Keeps a file we can't read so someone can look into it (settings.json → settings.json.bad), and the next save
    /// doesn't wipe it out.
    /// </summary>
    Task QuarantineAsync(CancellationToken ct);
}

/// <summary>
/// <see cref="ISettingsStorage"/> on a JSON file, <c>%LOCALAPPDATA%\Notch\settings.json</c> by default.
/// </summary>
public sealed class FileSettingsStorage(string path) : ISettingsStorage
{
    public static string DefaultPath { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notch", "settings.json");

    public string Path { get; } = path;

    public async Task<string?> ReadAsync(CancellationToken ct)
    {
        try
        {
            return await File.ReadAllTextAsync(Path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    public async Task WriteAsync(string text, CancellationToken ct)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp";
        await File.WriteAllTextAsync(temp, text, ct).ConfigureAwait(false);
        File.Move(temp, Path, overwrite: true);
    }

    public Task QuarantineAsync(CancellationToken ct)
    {
        if (File.Exists(Path))
        {
            File.Move(Path, Path + ".bad", overwrite: true);
        }

        return Task.CompletedTask;
    }
}
