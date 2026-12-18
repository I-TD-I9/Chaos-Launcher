using System.Text;
using System.Text.RegularExpressions;
using Chaos.Game;

namespace Chaos.Sync;

public enum PathRefusal
{
    None,
    NotHex,
    NotAnsi,
    FolderName,
    DeviceName,
    TooLong,
    Link,
    FileName,
    ShortNameAlias,
}

public readonly record struct GuardedPath(string? Path, PathRefusal Refusal)
{
    public bool Ok => Path is not null;
}

public static partial class PathGuard
{
    public const int PathMost = 248;

    const string LongestFile = "abcdefgh.ydc.new";

    public static GuardedPath Folder(string profiles, string nameHex) => Folder(profiles, nameHex, AnsiPath.CodePage());

    internal static GuardedPath Folder(string profiles, string nameHex, Encoding ansi)
    {
        byte[] bytes;
        string name;
        try
        {
            bytes = Convert.FromHexString(nameHex);
        }
        catch (FormatException)
        {
            return Refused(PathRefusal.NotHex);
        }
        if (bytes.Length == 0)
            return Refused(PathRefusal.NotHex);
        try
        {
            name = ansi.GetString(bytes);
            if (!ansi.GetBytes(name).AsSpan().SequenceEqual(bytes))
                return Refused(PathRefusal.NotAnsi);
        }
        catch (Exception e) when (e is DecoderFallbackException or EncoderFallbackException)
        {
            return Refused(PathRefusal.NotAnsi);
        }
        if (name.Trim() != name || name.EndsWith('.') || name is "." or ".." || name.Contains('~')
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return Refused(PathRefusal.FolderName);
        if (IsDevice(name))
            return Refused(PathRefusal.DeviceName);
        string folder = Path.Combine(profiles, name);
        if (Path.TrimEndingDirectorySeparator(folder).Length + 1 + LongestFile.Length > PathMost)
            return Refused(PathRefusal.TooLong);
        if (IsLink(profiles) || IsLink(folder) || File.Exists(folder))
            return Refused(PathRefusal.Link);
        return new GuardedPath(folder, PathRefusal.None);
    }

    public static GuardedPath DeckFile(string folder, string name) => DeckFile(folder, name, AnsiPath.ShortName);

    internal static GuardedPath DeckFile(string folder, string name, Func<string, string?> shortName) =>
        ProfileFolder.Syncs(name)
            ? Inside(folder, name + ProfileFolder.Extension, name.Contains('~') ? shortName : null)
            : Refused(PathRefusal.FileName);

    public static GuardedPath ConfigFile(string folder) => Inside(folder, ProfileFolder.Config, null);

    public static bool IsDevice(string name) => DeviceName().IsMatch(name);

    public static bool IsLink(string path)
    {
        try
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            return info.LinkTarget is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static bool Under(string path, string folder)
    {
        string inside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string outside = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return inside.Equals(outside, StringComparison.OrdinalIgnoreCase)
               || inside.StartsWith(outside + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    public static HashSet<string> Twins(IEnumerable<string> names) =>
        new(names.GroupBy(name => name, StringComparer.OrdinalIgnoreCase).Where(group => group.Count() > 1).Select(group => group.Key),
            StringComparer.OrdinalIgnoreCase);

    static GuardedPath Inside(string folder, string file, Func<string, string?>? shortName)
    {
        string path = Path.Combine(folder, file);
        string full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(full), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)),
                           StringComparison.OrdinalIgnoreCase)
            || !string.Equals(Path.GetFileName(full), file, StringComparison.OrdinalIgnoreCase))
            return Refused(PathRefusal.FileName);
        if (IsLink(folder) || IsLink(full) || Directory.Exists(full))
            return Refused(PathRefusal.Link);
        if (shortName is not null && Directory.Exists(folder))
            foreach (string other in Directory.EnumerateFiles(folder))
                if (!string.Equals(Path.GetFileName(other), file, StringComparison.OrdinalIgnoreCase)
                    && shortName(other) is { } alias
                    && string.Equals(Path.GetFileName(alias), file, StringComparison.OrdinalIgnoreCase))
                    return Refused(PathRefusal.ShortNameAlias);
        return new GuardedPath(path, PathRefusal.None);
    }

    static GuardedPath Refused(PathRefusal refusal) => new(null, refusal);

    [GeneratedRegex(@"^(?:con|prn|aux|nul|(?:com|lpt)[0-9¹²³]) *(?:\..*)?$",
                    RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DeviceName();
}
