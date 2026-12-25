using System.Globalization;
using System.Text;

namespace Notch.Agents.Install;

/// <summary>
/// <c>%LOCALAPPDATA%\Notch\hook.json</c>: the port the hook shim posts to, and the process listening there. Codex asks
/// for trust again whenever a hook's command changes, so the port lives here and not on the command line. We write it
/// while Notch is listening and delete it when it stops. The process id is there in case Notch crashed. No secrets in
/// here: the shim reads the token from <c>NOTCH_HOOK_TOKEN</c>.
/// </summary>
public sealed class ShimConfig(string path)
{
    public static string DefaultPath { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Notch", "hook.json");

    public string Path { get; } = path;

    public void Write(int port)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
        var temp = Path + ".tmp";
        File.WriteAllText(temp, string.Create(CultureInfo.InvariantCulture, $"{{ \"port\": {port}, \"pid\": {Environment.ProcessId} }}\n"), new UTF8Encoding(false));
        File.Move(temp, Path, overwrite: true);
    }

    public void Delete()
    {
        if (File.Exists(Path))
        {
            File.Delete(Path);
        }
    }
}
