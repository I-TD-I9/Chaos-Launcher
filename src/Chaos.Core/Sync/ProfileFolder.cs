using System.Text;

namespace Chaos.Sync;

public static class ProfileFolder
{
    public const string Profiles = "profiles";
    public const string Config = "config.txt";
    public const string Extension = ".ydc";

    public const int NameMost = 8;

    public static string ProfilesOf(string commonDir) => Path.Combine(commonDir, Profiles);

    public static string? CharacterFolder(string profiles, string nameHex) => PathGuard.Folder(profiles, nameHex).Path;

    internal static string? CharacterFolder(string profiles, string nameHex, Encoding ansi) =>
        PathGuard.Folder(profiles, nameHex, ansi).Path;

    public static bool Syncs(string? name) =>
        name is { Length: > 0 and <= NameMost }
        && name.All(c => c is >= ' ' and <= '~' and not (' ' or '"' or '*' or '/' or ':' or '<' or '>' or '?' or '\\' or '|'))
        && !name.EndsWith('.') && !PathGuard.IsDevice(name);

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

    public static string? ReadActive(string folder) =>
        LauncherFiles.ReadShared(Path.Combine(folder, Config)) is { } bytes ? ActiveOf(bytes) : null;

    public static string? ActiveOf(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOfAny((byte)'\r', (byte)'\n');
        string name = Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]);
        return name.Length == 0 ? null : name;
    }

    public static byte[] ConfigBytes(string name) => Encoding.ASCII.GetBytes(name + "\r\n");

    public static string? Backup(string folder, string backups, DateTimeOffset now)
    {
        if (!Directory.Exists(folder))
            return null;
        string[] files = Directory.GetFiles(folder);
        if (files.Length == 0)
            return null;
        string target = FileGate.Stamp(backups, now);
        foreach (string file in files)
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        return target;
    }
}
