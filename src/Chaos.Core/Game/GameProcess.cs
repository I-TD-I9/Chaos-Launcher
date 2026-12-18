using System.ComponentModel;
using System.Diagnostics;
using Chaos.Sync;

namespace Chaos.Game;

public readonly record struct ProcessFact(int Session, string? Path);

public static class GameProcess
{
    static readonly string[] Names = ["online_pc", "online_pc.dat"];

    public static bool IsRunning(string? gameFolder = null)
    {
        using var own = Process.GetCurrentProcess();
        return IsRunning(Found(), own.SessionId, Folders(gameFolder));
    }

    public static bool IsRunning(IEnumerable<ProcessFact> found, int session, IEnumerable<string> folders)
    {
        var inside = folders.ToList();
        return found.Any(process => process.Session == session && (process.Path is null || inside.Any(folder => PathGuard.Under(process.Path, folder))));
    }

    public static IReadOnlyList<string> Folders(string? gameFolder)
    {
        var folders = new List<string>();
        foreach (string? folder in new[] { LauncherSettings.Folder, gameFolder })
        {
            if (folder is not { Length: > 0 })
                continue;
            folders.Add(folder);
            if (AnsiPath.ShortName(folder) is { } name)
                folders.Add(name);
        }
        return folders;
    }

    static List<ProcessFact> Found()
    {
        var facts = new List<ProcessFact>();
        foreach (string name in Names)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.HasExited)
                            continue;
                        facts.Add(new ProcessFact(process.SessionId, Path(process)));
                    }
                    catch (Exception e) when (e is InvalidOperationException or Win32Exception)
                    {
                    }
                }
            }
        }
        return facts;
    }

    static string? Path(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            return null;
        }
    }
}
