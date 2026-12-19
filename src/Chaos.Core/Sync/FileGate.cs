using System.Globalization;

namespace Chaos.Sync;

public enum GateRefusal
{
    None,
    Running,
    Mismatch,
    Exists,
    ReadOnly,
    Locked,
    BackupFailed,
    ReadBack,
    NotAllowed,
}

public readonly record struct GateResult(GateRefusal Refusal, string? ReadBack = null)
{
    public bool Done => Refusal == GateRefusal.None;
}

public sealed class FileGate(string folder, string backups, Func<bool> gameRunning, TimeProvider? clock = null,
                             TimeSpan? retryDelay = null, Func<string, byte[]?>? readBack = null,
                             Action<TimeSpan>? pause = null)
{
    public const int Retries = 5;

    public const int KeepNewest = 5;

    public static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(200);

    public static readonly TimeSpan KeepFor = TimeSpan.FromDays(30);

    const string StampFormat = "yyyyMMdd-HHmmss";

    const int StampLength = 15;

    readonly TimeProvider clock = clock ?? TimeProvider.System;
    readonly TimeSpan retryDelay = retryDelay ?? RetryDelay;
    readonly Func<string, byte[]?> readBack = readBack ?? LauncherFiles.ReadShared;
    // Between tries; a test steps in here instead of waiting.
    readonly Action<TimeSpan> pause = pause ?? Thread.Sleep;
    string? stamp;

    public GateResult Create(string name, byte[] bytes)
    {
        if (PathGuard.DeckFile(folder, name).Path is not { } path)
            return Refuse(GateRefusal.NotAllowed);
        if (YdcFile.HashOf(bytes) is not { } hash)
            return Refuse(GateRefusal.NotAllowed);
        if (gameRunning())
            return Refuse(GateRefusal.Running);
        try
        {
            if (File.Exists(path))
                return Refuse(GateRefusal.Exists);
            Directory.CreateDirectory(folder);
            return Place(path, bytes, hash, HashIn, overwrite: false,
                         () => gameRunning() ? GateRefusal.Running : GateRefusal.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refuse(File.Exists(path) ? GateRefusal.Exists : GateRefusal.Locked);
        }
    }

    public bool BackUp(string name, byte[] bytes) =>
        PathGuard.DeckFile(folder, name).Path is not null && Backup(name + ProfileFolder.Extension, bytes);

    public GateResult Overwrite(string name, byte[] bytes, string expected) => Change(name, bytes, expected);

    public GateResult Delete(string name, string expected) => Change(name, null, expected);

    public GateResult SetActive(string name, string? expected)
    {
        if (gameRunning())
            return Refuse(GateRefusal.Running);
        if (!ProfileFolder.Syncs(name) || PathGuard.ConfigFile(folder).Path is not { } path)
            return Refuse(GateRefusal.NotAllowed);
        try
        {
            byte[]? old = null;
            if (File.Exists(path))
            {
                if (IsReadOnly(path))
                    return Refuse(GateRefusal.ReadOnly);
                if ((old = LauncherFiles.ReadShared(path)) is null)
                    return Refuse(GateRefusal.Locked);
            }
            if (ActiveIn(old) != expected)
                return Refuse(GateRefusal.Mismatch);
            byte[] bytes = ProfileFolder.ConfigBytes(name);
            if (old is not null && old.AsSpan().SequenceEqual(bytes))
                return new GateResult(GateRefusal.None, name);
            if (old is not null && !Backup(ProfileFolder.Config, old))
                return Refuse(GateRefusal.BackupFailed);
            Directory.CreateDirectory(folder);
            return Place(path, bytes, name, ActiveIn, overwrite: true, Unchanged(path, expected, ActiveIn));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refuse(GateRefusal.Locked);
        }
    }

    public void RemoveStrays()
    {
        if (gameRunning() || !Directory.Exists(folder))
            return;
        foreach (string path in Directory.EnumerateFiles(folder))
            if (IsStray(Path.GetFileName(path)))
                LauncherFiles.TryDelete(path);
    }

    public static string Stamp(string backups, DateTimeOffset now)
    {
        string name = now.UtcDateTime.ToString(StampFormat, CultureInfo.InvariantCulture);
        string target = Path.Combine(backups, name);
        for (int n = 2; Directory.Exists(target); n++)
            target = Path.Combine(backups, name + "-" + n.ToString(CultureInfo.InvariantCulture));
        Directory.CreateDirectory(target);
        return target;
    }

    public static void Prune(string backups, DateTimeOffset now)
    {
        if (!Directory.Exists(backups))
            return;
        var stamps = new List<(string Old, DateTime At)>();
        foreach (string path in Directory.GetDirectories(backups).Order(StringComparer.Ordinal))
            if (StampTime(Path.GetFileName(path)) is { } at)
                stamps.Add((path, at));
        if (stamps.Any(stamp => stamp.At > now.UtcDateTime))
            return;
        foreach (var (old, at) in stamps.SkipLast(KeepNewest))
        {
            if (now.UtcDateTime - at <= KeepFor)
                continue;
            try
            {
                Directory.Delete(old, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    static DateTime? StampTime(string name) =>
        name.Length >= StampLength && (name.Length == StampLength || name[StampLength] == '-')
        && DateTime.TryParseExact(name[..StampLength], StampFormat, CultureInfo.InvariantCulture,
                                  DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var at)
            ? at
            : null;

    static bool IsStray(string file) =>
        file.Equals(ProfileFolder.Config + ".new", StringComparison.OrdinalIgnoreCase)
        || file.EndsWith(ProfileFolder.Extension + ".new", StringComparison.OrdinalIgnoreCase)
           && ProfileFolder.Syncs(file[..^(ProfileFolder.Extension.Length + ".new".Length)]);

    static GateResult Refuse(GateRefusal refusal) => new(refusal);

    static bool IsReadOnly(string path) => (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;

    static string? HashIn(byte[]? bytes) => bytes is null ? null : YdcFile.HashOf(bytes);

    static string? ActiveIn(byte[]? bytes) => bytes is null ? null : ProfileFolder.ActiveOf(bytes);

    GateResult Change(string name, byte[]? bytes, string expected)
    {
        if (gameRunning())
            return Refuse(GateRefusal.Running);
        if (PathGuard.DeckFile(folder, name).Path is not { } guarded || bytes is not null && YdcFile.HashOf(bytes) is null)
            return Refuse(GateRefusal.NotAllowed);
        try
        {
            string path = ProfileFolder.DeckFiles(folder).GetValueOrDefault(name) ?? guarded;
            if (!File.Exists(path))
                return Refuse(GateRefusal.Mismatch);
            if (IsReadOnly(path))
                return Refuse(GateRefusal.ReadOnly);
            if (LauncherFiles.ReadShared(path) is not { } old)
                return Refuse(GateRefusal.Locked);
            if (YdcFile.HashOf(old) != expected)
                return Refuse(GateRefusal.Mismatch);
            if (bytes is not null && old.AsSpan().SequenceEqual(bytes))
                return new GateResult(GateRefusal.None, expected);
            if (!Backup(Path.GetFileName(path), old))
                return Refuse(GateRefusal.BackupFailed);
            var unchanged = Unchanged(path, expected, HashIn);
            if (bytes is not null)
                return Place(path, bytes, YdcFile.HashOf(bytes)!, HashIn, overwrite: true, unchanged);
            if (Attempt(unchanged, () => File.Delete(path)) is var refusal && refusal != GateRefusal.None)
                return Refuse(refusal);
            return File.Exists(path) ? Refuse(GateRefusal.Locked) : new GateResult(GateRefusal.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Refuse(GateRefusal.Locked);
        }
    }

    Func<GateRefusal> Unchanged(string path, string? expected, Func<byte[]?, string?> identify) => () =>
    {
        if (gameRunning())
            return GateRefusal.Running;
        byte[]? now = File.Exists(path) ? LauncherFiles.ReadShared(path) ?? throw new IOException() : null;
        if (gameRunning())
            return GateRefusal.Running;
        return identify(now) == expected ? GateRefusal.None : GateRefusal.Mismatch;
    };

    GateResult Place(string path, byte[] bytes, string identity, Func<byte[]?, string?> identify, bool overwrite,
                     Func<GateRefusal> look)
    {
        string partial = path + ".new";
        try
        {
            LauncherFiles.WriteFlushed(partial, bytes);
            if (Attempt(look, () => File.Move(partial, path, overwrite)) is var refusal && refusal != GateRefusal.None)
            {
                LauncherFiles.TryDelete(partial);
                return Refuse(refusal);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LauncherFiles.TryDelete(partial);
            if (!overwrite && File.Exists(path))
                return Refuse(GateRefusal.Exists);
            throw;
        }
        string? seen = readBack(path) is { } written ? identify(written) : null;
        return seen == identity ? new GateResult(GateRefusal.None, seen) : Refuse(GateRefusal.ReadBack);
    }

    GateRefusal Attempt(Func<GateRefusal> look, Action action)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (look() is var refusal && refusal != GateRefusal.None)
                    return refusal;
                action();
                return GateRefusal.None;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == Retries)
                    throw;
                pause(retryDelay);
            }
        }
    }

    bool Backup(string file, byte[] old)
    {
        try
        {
            if (PathGuard.IsLink(backups))
                return false;
            stamp ??= Stamp(backups, clock.GetUtcNow());
            string target = Path.Combine(stamp, file);
            for (int n = 2; File.Exists(target); n++)
                target = Path.Combine(stamp, Path.GetFileNameWithoutExtension(file) + "-" + n.ToString(CultureInfo.InvariantCulture)
                                              + Path.GetExtension(file));
            LauncherFiles.WriteFlushed(target, old);
            return readBack(target) is { } copy && copy.AsSpan().SequenceEqual(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
