namespace Chaos.Sync;

public enum FillOutcome
{
    Done,
    NotLinked,
    Waiting,
    Unreachable,
    Refused,
    Locked,
    Unwritable,
    Stopped,
}

// Placed: characters whose folder was made. Later: characters left for the exit pass.
public sealed record FillReport(FillOutcome Outcome, int Placed = 0, int Later = 0);

// While the game runs, brings a character's decks to a PC that has none, as a whole new folder.
public sealed class ProfileFill(SyncApi api, string launcherFolder, TimeProvider? clock = null)
{
    public const string BuildFolder = ".deck-sync.new";

    public const int FailuresMost = 3;

    public const int LockTries = 5;

    public static readonly TimeSpan Quick = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan QuickFor = TimeSpan.FromMinutes(3);

    public static readonly TimeSpan Slow = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan GiveUp = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan LockWait = TimeSpan.FromSeconds(1);

    readonly TimeProvider clock = clock ?? TimeProvider.System;

    // For tests: the folder being built, and the folder about to be made.
    internal Action<string>? BeforeBuild { get; set; }

    internal Action<string>? BeforeMove { get; set; }

    public static void RemoveLeftovers(string root)
    {
        string stage = Path.Combine(root, BuildFolder);
        try
        {
            if (PathGuard.IsLink(stage))
                Directory.Delete(stage);
            else if (Directory.Exists(stage))
                Directory.Delete(stage, recursive: true);
            else
                LauncherFiles.TryDelete(stage);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public async Task<FillReport> RunAsync(string commonDir, CancellationToken cancel = default)
    {
        if (LinkToken.Read(launcherFolder, api.Files.Link) is not { } token)
            return new FillReport(FillOutcome.NotLinked);
        try
        {
            if (await WaitForLinkAsync(token, cancel) is { } answer)
                return answer;
            return await PlaceAsync(token, commonDir, cancel);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return new FillReport(FillOutcome.Stopped);
        }
    }

    // Asks every 2 seconds, then every 5, for as long as the login is still to come.
    async Task<FillReport?> WaitForLinkAsync(string token, CancellationToken cancel)
    {
        var began = clock.GetUtcNow();
        int failed = 0;
        while (true)
        {
            var reply = await api.LoginAsync(token, cancel);
            if (reply.Ok)
            {
                failed = 0;
                switch (reply.Value!.Word)
                {
                    case LoginWord.Linked:
                        return null;
                    case LoginWord.Waiting:
                        break;
                    default:
                        return new FillReport(FillOutcome.NotLinked);
                }
            }
            else if (reply.Failure is SyncFailure.RateLimited or SyncFailure.Outdated or SyncFailure.Off or SyncFailure.Ended)
            {
                return new FillReport(FillOutcome.Refused);
            }
            else if (++failed >= FailuresMost)
            {
                return new FillReport(FillOutcome.Unreachable);
            }
            var elapsed = clock.GetUtcNow() - began;
            var wait = elapsed < QuickFor ? Quick : Slow;
            if (elapsed + wait >= GiveUp)
                return new FillReport(FillOutcome.Waiting);
            await Task.Delay(wait, clock, cancel);
        }
    }

    async Task<FillReport> PlaceAsync(string token, string commonDir, CancellationToken cancel)
    {
        string root = Path.GetFullPath(commonDir);
        SyncLock? taken;
        for (int tries = 0; ; tries++)
        {
            var lockState = SyncLock.Take(launcherFolder, api.Files.Lock, root, out taken);
            if (lockState == LockState.Taken)
                break;
            if (lockState != LockState.Busy || tries == LockTries)
                return new FillReport(lockState == LockState.Busy ? FillOutcome.Locked : FillOutcome.Unwritable);
            await Task.Delay(LockWait, clock, cancel);
        }
        using var held = taken;
        RemoveLeftovers(root);
        var state = await api.StateAsync(token, cancel);
        if (!state.Ok)
            return new FillReport(state.Failure is SyncFailure.Unreachable or SyncFailure.Busy ? FillOutcome.Unreachable : FillOutcome.Refused);
        var record = SyncRecord.Load(launcherFolder, clock.GetUtcNow(), api.Files.Record);
        (record.Names, record.NotBefore, record.PushNotBefore) = (DeckSync.NamesOf(state.Value!), null, null);
        int placed = 0, later = 0;
        var outcome = FillOutcome.Done;
        try
        {
            string profiles = ProfileFolder.ProfilesOf(commonDir);
            var folders = state.Value!.Characters
                               .Select(character => character.Odd || !character.FolderOk ? null
                                                    : ProfileFolder.CharacterFolder(profiles, character.NameHex))
                               .ToList();
            var twins = PathGuard.Twins(folders.OfType<string>().Select(Path.GetFileName)!);
            for (int at = 0; at < folders.Count; at++)
            {
                var character = state.Value.Characters[at];
                if (character.Odd || character.Decks.Count == 0 || folders[at] is not { } folder
                    || twins.Contains(Path.GetFileName(folder)))
                    continue;
                string name = Path.GetFileName(folder);
                var known = record.Of(character.Id) is { IsBound: true } rec ? rec : null;
                // A renamed character is the pass's to follow.
                if (known is not null && !Same(known.Folder, name))
                    continue;
                if (Directory.Exists(folder))
                {
                    if (known is null)
                        later++;
                    continue;
                }
                var pull = await api.PullAsync(token, character.Id, null, cancel);
                if (!pull.Ok)
                {
                    outcome = pull.Failure is SyncFailure.Unreachable or SyncFailure.Busy ? FillOutcome.Unreachable : FillOutcome.Refused;
                    break;
                }
                switch (Place(root, profiles, record, character, name, folder, pull.Value!, cancel))
                {
                    case true:
                        placed++;
                        break;
                    case false:
                        later++;
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            outcome = FillOutcome.Stopped;
        }
        finally
        {
            RemoveLeftovers(root);
            try
            {
                record.Save(launcherFolder, api.Files.Record);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                outcome = FillOutcome.Unwritable;
            }
        }
        return new FillReport(outcome, placed, later);
    }

    // True: the folder was made. False: left for later. Null: nothing there to place.
    bool? Place(string root, string profiles, SyncRecord record, SyncCharacter character, string name, string folder, SyncPull pull,
                CancellationToken cancel)
    {
        string stage = Path.Combine(root, BuildFolder);
        string build = Path.Combine(stage, name);
        try
        {
            Directory.CreateDirectory(build);
            BeforeBuild?.Invoke(build);
            if (Build(build, pull) is not { } made)
                return Drop(stage, false);
            if (made.Decks.Count == 0)
                return Drop(stage, null);
            // The last look, then one move.
            cancel.ThrowIfCancellationRequested();
            if (Directory.Exists(folder) || File.Exists(folder))
                return Drop(stage, false);
            Directory.CreateDirectory(profiles);
            BeforeMove?.Invoke(folder);
            Directory.Move(build, folder);
            Remember(root, record, character, name, folder, pull, made);
            Drop(stage, true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Drop(stage, false);
        }
        catch (OperationCanceledException)
        {
            Drop(stage, false);
            throw;
        }
    }

    static bool? Drop(string stage, bool? result)
    {
        try
        {
            if (Directory.Exists(stage))
                Directory.Delete(stage, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return result;
    }

    sealed record Built(List<(string Name, string Version, string Hash)> Decks, string? Active);

    // Every deck, then config.txt, each written and read back. Null when one can't be.
    Built? Build(string build, SyncPull pull)
    {
        var gate = new FileGate(build, Path.Combine(Path.GetDirectoryName(build)!, ".none"), () => false, clock);
        var decks = new List<(string Name, string Version, string Hash)>();
        foreach (var deck in pull.Decks)
        {
            if (deck.Ydc is not { } file || YdcFile.HashOf(file) is not { })
                continue;
            var written = gate.Create(deck.Name, file);
            if (!written.Done || written.ReadBack is not { } hash)
                return null;
            decks.Add((deck.Name, deck.Version, hash));
        }
        string? active = null;
        if (pull.Active is { } wanted && pull.Decks.FirstOrDefault(deck => Same(deck.Name, wanted)) is { Playable: true } chosen
            && decks.Any(deck => deck.Name == chosen.Name))
        {
            var set = gate.SetActive(chosen.Name, null);
            if (!set.Done)
                return null;
            active = set.ReadBack ?? chosen.Name;
        }
        else if (PathGuard.ConfigFile(build).Path is { } config)
        {
            LauncherFiles.WriteFlushed(config, []);
        }
        else
        {
            return null;
        }
        return new Built(decks, active);
    }

    static void Remember(string root, SyncRecord record, SyncCharacter character, string name, string folder, SyncPull pull, Built made)
    {
        string key = character.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        foreach (var other in record.Characters.ToList())
            if (other.Key != key && Same(other.Value.Folder, name))
                record.Characters.Remove(other.Key);
        var rec = record.Start(character.Id, name, character.NameHex, root);
        rec.Seen = record.Passed ?? DateTimeOffset.UtcNow;
        rec.Created = DeckSync.CreatedOf(folder);
        var files = ProfileFolder.DeckFiles(folder);
        foreach (var (deckName, version, hash) in made.Decks)
            rec.Decks[deckName] = new DeckRecord
            {
                Version = version,
                Hash = hash,
                Mtime = files.TryGetValue(deckName, out string? path) ? File.GetLastWriteTimeUtc(path) : null,
            };
        rec.ActiveSeen = true;
        rec.BaseActive = pull.Active;
        rec.ConfigSeen = made.Active;
    }

    static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
