using System.Text;
using System.Text.RegularExpressions;
using Chaos.Game;

namespace Chaos.Sync;

public static partial class ProfileFolder
{
    public const string Profiles = "profiles";
    public const string Config = "config.txt";
    public const string Extension = ".ydc";

    public const int NameMost = 8;

    public static string ProfilesOf(string commonDir) => Path.Combine(commonDir, Profiles);

    public static string? CharacterFolder(string profiles, string nameHex) => CharacterFolder(profiles, nameHex, AnsiPath.CodePage());

    internal static string? CharacterFolder(string profiles, string nameHex, Encoding ansi)
    {
        byte[] bytes;
        string name;
        try
        {
            bytes = Convert.FromHexString(nameHex);
            name = ansi.GetString(bytes);
            if (!ansi.GetBytes(name).AsSpan().SequenceEqual(bytes))
                return null;
        }
        catch (Exception e) when (e is FormatException or DecoderFallbackException or EncoderFallbackException)
        {
            return null;
        }
        if (name.Length == 0 || name.Trim() != name || name.EndsWith('.') || name is "." or ".."
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return null;
        return Path.Combine(profiles, name);
    }

    public static bool Syncs(string? name) =>
        name is { Length: > 0 and <= NameMost }
        && name.All(c => c is >= ' ' and <= '~' and not (' ' or '"' or '*' or '/' or ':' or '<' or '>' or '?' or '\\' or '|'))
        && !name.EndsWith('.') && !DeviceName().IsMatch(name);

    [GeneratedRegex(@"^(?:con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\..*)?$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DeviceName();

    public static Dictionary<string, string> DeckFiles(string folder)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(folder))
            return files;
        foreach (string path in Directory.EnumerateFiles(folder))
            if (string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase))
                files[Path.GetFileNameWithoutExtension(path)] = path;
        return files;
    }

    public static string DeckPath(string folder, string name) => Path.Combine(folder, name + Extension);

    public static string? ReadActive(string folder)
    {
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(Path.Combine(folder, Config));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        int end = bytes.AsSpan().IndexOf("\r\n"u8);
        string name = Encoding.Latin1.GetString(bytes, 0, end < 0 ? bytes.Length : end);
        return name.Length == 0 ? null : name;
    }

    public static void WriteActive(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        LauncherFiles.Replace(Path.Combine(folder, Config), Encoding.ASCII.GetBytes(name + "\r\n"));
    }

    public static string? Backup(string folder, string backups, DateTimeOffset now, int keep = 5)
    {
        if (!Directory.Exists(folder))
            return null;
        string[] files = Directory.GetFiles(folder);
        if (files.Length == 0)
            return null;
        string target = Path.Combine(backups, now.UtcDateTime.ToString("yyyyMMdd-HHmmss"));
        for (int n = 2; Directory.Exists(target); n++)
            target = Path.Combine(backups, now.UtcDateTime.ToString("yyyyMMdd-HHmmss") + "-" + n);
        Directory.CreateDirectory(target);
        foreach (string file in files)
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (string old in Directory.GetDirectories(backups).Order(StringComparer.Ordinal).SkipLast(keep))
            Directory.Delete(old, recursive: true);
        return target;
    }
}
