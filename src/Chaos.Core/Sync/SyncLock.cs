namespace Chaos.Sync;

public enum LockState
{
    Taken,
    Busy,
    Unusable,
    RootUnusable,
}

public sealed class SyncLock : IDisposable
{
    public const string FileName = "sync.lock";

    public const string RootFileName = ".deck-sync.lock";

    readonly List<FileStream> held;

    SyncLock(List<FileStream> held) => this.held = held;

    public static LockState Take(string launcherFolder, string fileName, string root, out SyncLock? taken)
    {
        taken = null;
        var streams = new List<FileStream>();
        var paths = new List<string> { Path.Combine(launcherFolder, fileName) };
        if (!PathGuard.Under(root, launcherFolder))
            paths.Add(Path.Combine(root, RootFileName));
        foreach (string path in paths)
        {
            var state = Open(path, out var stream);
            if (state != LockState.Taken)
            {
                foreach (var open in streams)
                    open.Dispose();
                return state == LockState.Unusable && streams.Count > 0 ? LockState.RootUnusable : state;
            }
            streams.Add(stream!);
        }
        taken = new SyncLock(streams);
        return LockState.Taken;
    }

    public void Dispose()
    {
        foreach (var stream in held)
            stream.Dispose();
        held.Clear();
    }

    static LockState Open(string path, out FileStream? stream)
    {
        stream = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1);
            return LockState.Taken;
        }
        catch (IOException e) when (e.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021))
        {
            return LockState.Busy;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return LockState.Unusable;
        }
    }
}
