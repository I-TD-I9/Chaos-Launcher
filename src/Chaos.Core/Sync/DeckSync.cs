namespace Chaos.Sync;

public enum SyncOutcome
{
    Done,
    NotLinked,
    Off,
    Ended,
    Outdated,
    Unreachable,
    Busy,
    RateLimited,
    NoFolder,
    Unwritable,
    Running,
    TimedOut,
}

public sealed record SyncReport(SyncOutcome Outcome, int Written = 0, int Sent = 0, int KeptHere = 0, string? Why = null);

public sealed class DeckSync(SyncApi api, string launcherFolder, TimeProvider? clock = null)
{
    public const string BackupsFolder = "DeckBackups";

    public static readonly bool WritesNewFolders = true;

    static readonly HashSet<string> FileRefusals =
        ["deck_name_invalid", "ydc_malformed", "ydc_header", "ydc_too_big", "ydc_unknown_card"];

    readonly TimeProvider clock = clock ?? TimeProvider.System;

    public async Task<SyncReport> RunAsync(string? commonDir, CancellationToken cancel = default)
    {
        if (LinkToken.Read(launcherFolder) is not { } token)
            return new SyncReport(SyncOutcome.NotLinked);
        if (commonDir is null)
            return new SyncReport(SyncOutcome.NoFolder);
        var record = SyncRecord.Load(launcherFolder);
        if (record.NotBefore is { } notBefore && clock.GetUtcNow() < notBefore)
            return new SyncReport(SyncOutcome.RateLimited);
        var state = await api.StateAsync(token, cancel);
        if (!state.Ok)
        {
            if (Wait(record, state.Failure, state.RetryAfter))
                Save(record);
            return Failed(state.Failure, state.Why);
        }

        record.NotBefore = null;
        record.Label = state.Value!.Label;
        string profiles = ProfileFolder.ProfilesOf(commonDir);
        var tally = new Tally();
        var outcome = SyncOutcome.Done;
        string? why = null;
        try
        {
            foreach (var key in record.Characters.Keys.ToList())
                if (!state.Value.Characters.Any(character => Key(character.Id) == key))
                    record.Characters.Remove(key);
            foreach (var character in state.Value.Characters)
            {
                if (!character.FolderOk || ProfileFolder.CharacterFolder(profiles, character.NameHex) is not { } folder)
                {
                    record.Forget(character.Id);
                    continue;
                }
                var (failure, reason, retryAfter) = await CharacterAsync(token, character, folder, record, tally, cancel);
                if (failure is SyncFailure.None or SyncFailure.NoCharacter)
                    continue;
                Wait(record, failure, retryAfter);
                (outcome, why) = (Failed(failure, reason).Outcome, reason);
                if (failure != SyncFailure.Refused)
                    break;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (outcome, why) = (SyncOutcome.Unwritable, e.Message);
        }
        finally
        {
            Save(record);
        }
        return new SyncReport(outcome, tally.Written, tally.Sent, tally.KeptHere, why);
    }

    bool Wait(SyncRecord record, SyncFailure failure, int? retryAfter)
    {
        if (failure != SyncFailure.RateLimited || retryAfter is not > 0)
            return false;
        record.NotBefore = clock.GetUtcNow() + TimeSpan.FromSeconds(retryAfter.Value);
        return true;
    }

    SyncReport Failed(SyncFailure failure, string? why)
    {
        if (failure == SyncFailure.Ended)
            LinkToken.Forget(launcherFolder);
        return new SyncReport(failure switch
        {
            SyncFailure.Off => SyncOutcome.Off,
            SyncFailure.Ended => SyncOutcome.Ended,
            SyncFailure.Outdated => SyncOutcome.Outdated,
            SyncFailure.RateLimited => SyncOutcome.RateLimited,
            SyncFailure.Busy => SyncOutcome.Busy,
            _ => SyncOutcome.Unreachable,
        }, Why: why);
    }

    void Save(SyncRecord record)
    {
        try
        {
            record.Save(launcherFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static string Key(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    sealed class Tally
    {
        public int Written;
        public int Sent;
        public int KeptHere;
    }

    sealed record LocalDeck(string Name, string Path, byte[] Bytes, string Hash);

    async Task<(SyncFailure, string?, int?)> CharacterAsync(string token, SyncCharacter character, string folder, SyncRecord record,
                                                      Tally tally, CancellationToken cancel)
    {
        string folderName = Path.GetFileName(folder);
        var rec = record.Of(character.Id);
        if (rec is null || rec.Folder != folderName)
        {
            ProfileFolder.Backup(folder, Path.Combine(launcherFolder, BackupsFolder, Key(character.Id)), clock.GetUtcNow());
            rec = record.Start(character.Id, folderName);
        }

        bool folderThere = Directory.Exists(folder);
        if (!folderThere && !WritesNewFolders)
            return (SyncFailure.None, null, null);
        if (!folderThere)
        {
            rec.Decks.Clear();
            rec.Refused.Clear();
        }
        var files = ProfileFolder.DeckFiles(folder);
        var local = Read(files);
        tally.KeptHere += files.Count - local.Count;
        string? config = folderThere ? ProfileFolder.ReadActive(folder) : null;

        var changes = new List<PushChange>();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var deck in local.Values)
        {
            if (!ProfileFolder.Syncs(deck.Name))
            {
                tally.KeptHere++;
                continue;
            }
            var kept = rec.Decks.GetValueOrDefault(deck.Name);
            if (kept?.Hash == deck.Hash)
                continue;
            if (rec.Refused.GetValueOrDefault(deck.Name) == deck.Hash)
            {
                tally.KeptHere++;
                continue;
            }
            hashes[deck.Name] = deck.Hash;
            changes.Add(PushChange.Save(deck.Name, kept?.Version, deck.Bytes));
        }
        foreach (var (name, kept) in rec.Decks)
            if (!files.ContainsKey(name))
                changes.Add(PushChange.Delete(name, kept.Version));
        string? activeAsked = null;
        if (rec.ActiveSeen && ProfileFolder.Syncs(config) && !Same(config, rec.BaseActive)
            && rec.RefusedActive != Refusal(config!, rec.BaseActive))
        {
            activeAsked = config;
            changes.Add(PushChange.Active(config!, rec.BaseActive));
        }

        var safe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var heldDeletes = new HashSet<string>(changes.Where(c => c.Op == "delete").Select(c => c.Name!), StringComparer.OrdinalIgnoreCase);
        bool activeHeld = activeAsked is not null
                          || (config is not null && (!ProfileFolder.Syncs(config)
                                                     || rec.RefusedActive == Refusal(config, rec.BaseActive)));
        bool pushing = !(record.PushNotBefore is { } notBefore && clock.GetUtcNow() < notBefore);
        if (!pushing)
            tally.KeptHere += changes.Count;
        var batches = new LinkedList<List<PushChange>>(pushing ? SyncApi.Batches(character.Id, changes) : []);
        while (batches.First is { } first)
        {
            var batch = first.Value;
            batches.RemoveFirst();
            var push = await api.PushAsync(token, character.Id, batch, cancel);
            if (push.Failure == SyncFailure.TooLarge && batch.Count > 1)
            {
                batches.AddFirst(batch[(batch.Count / 2)..]);
                batches.AddFirst(batch[..(batch.Count / 2)]);
                continue;
            }
            if (!push.Ok)
                return (push.Failure == SyncFailure.TooLarge ? SyncFailure.Refused : push.Failure, push.Why, push.RetryAfter);
            tally.Sent += batch.Count;
            bool limited = false;
            int? retryAfter = null;
            foreach (var result in push.Value!.Results)
            {
                string name = result.Name ?? "";
                switch (result.Op, result.Outcome)
                {
                    case ("save", "saved" or "same") when result.Deck is { } deck && hashes.TryGetValue(name, out var sent):
                        rec.Decks.Remove(name);
                        rec.Decks[deck.Name] = new DeckRecord { Version = deck.Version, Hash = sent };
                        rec.Refused.Remove(name);
                        break;
                    case ("save", "kept_both" or "kept_server"):
                        safe.Add(name);
                        rec.Refused.Remove(name);
                        break;
                    case ("save", "refused"):
                        if (result.Error is { } error && FileRefusals.Contains(error) && hashes.TryGetValue(name, out var refused))
                            rec.Refused[name] = refused;
                        limited |= result.Error == "rate_limited";
                        retryAfter = Math.Max(retryAfter ?? 0, result.RetryAfter ?? 0);
                        tally.KeptHere++;
                        break;
                    case ("delete", "deleted" or "gone" or "conflict"):
                        rec.Decks.Remove(name);
                        heldDeletes.Remove(name);
                        break;
                    case ("delete", "refused"):
                        limited |= result.Error == "rate_limited";
                        retryAfter = Math.Max(retryAfter ?? 0, result.RetryAfter ?? 0);
                        break;
                    case ("active", "set" or "conflict"):
                        rec.BaseActive = result.Active;
                        rec.RefusedActive = null;
                        activeHeld = false;
                        break;
                    case ("active", "refused"):
                        if (result.Error == "rate_limited")
                            (limited, retryAfter) = (true, Math.Max(retryAfter ?? 0, result.RetryAfter ?? 0));
                        else
                            rec.RefusedActive = Refusal(activeAsked!, rec.BaseActive);
                        break;
                }
            }
            Save(record);
            if (limited)
            {
                if (retryAfter > 0)
                    record.PushNotBefore = clock.GetUtcNow() + TimeSpan.FromSeconds(retryAfter.Value);
                return (SyncFailure.RateLimited, null, null);
            }
        }

        if (changes.Count == 0 && !Differs(character, rec, local))
            return (SyncFailure.None, null, null);
        var pull = await api.PullAsync(token, character.Id, null, cancel);
        if (!pull.Ok)
            return (pull.Failure, pull.Why, pull.RetryAfter);

        files = ProfileFolder.DeckFiles(folder);
        local = Read(files);
        var onServer = new HashSet<string>(pull.Value!.Decks.Select(deck => deck.Name), StringComparer.OrdinalIgnoreCase);
        var hashOnServer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var deck in pull.Value.Decks)
        {
            if (deck.Ydc is not { } file || YdcFile.HashOf(file) is not { } hash)
                continue;
            hashOnServer[deck.Name] = hash;
            if (local.TryGetValue(deck.Name, out var here))
            {
                var kept = rec.Decks.GetValueOrDefault(deck.Name);
                if (here.Hash != hash)
                {
                    if (kept?.Hash != here.Hash && !safe.Contains(deck.Name))
                        continue;
                    cancel.ThrowIfCancellationRequested();
                    LauncherFiles.Replace(here.Path, file);
                    tally.Written++;
                }
            }
            else
            {
                if (heldDeletes.Contains(deck.Name) || files.ContainsKey(deck.Name))
                    continue;
                cancel.ThrowIfCancellationRequested();
                Directory.CreateDirectory(folder);
                LauncherFiles.Replace(ProfileFolder.DeckPath(folder, deck.Name), file);
                tally.Written++;
            }
            rec.Decks.Remove(deck.Name);
            rec.Decks[deck.Name] = new DeckRecord { Version = deck.Version, Hash = hash };
        }
        foreach (var (name, kept) in rec.Decks.ToList())
        {
            if (onServer.Contains(name))
                continue;
            if (local.TryGetValue(name, out var here))
            {
                if (here.Hash != kept.Hash)
                    continue;
                cancel.ThrowIfCancellationRequested();
                File.Delete(here.Path);
                tally.Written++;
            }
            rec.Decks.Remove(name);
        }

        string? active = pull.Value.Active;
        rec.ActiveSeen = true;
        rec.BaseActive = active;
        if (active is not null && !activeHeld && !Same(config, active)
            && pull.Value.Decks.FirstOrDefault(deck => Same(deck.Name, active)) is { Playable: true } chosen
            && hashOnServer.TryGetValue(chosen.Name, out var chosenHash)
            && Read(ProfileFolder.DeckFiles(folder)).TryGetValue(chosen.Name, out var onDisk) && onDisk.Hash == chosenHash)
        {
            cancel.ThrowIfCancellationRequested();
            ProfileFolder.WriteActive(folder, Path.GetFileNameWithoutExtension(onDisk.Path));
            tally.Written++;
        }
        return (SyncFailure.None, null, null);
    }

    static Dictionary<string, LocalDeck> Read(Dictionary<string, string> files)
    {
        var decks = new Dictionary<string, LocalDeck>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in files)
        {
            byte[] bytes = File.ReadAllBytes(path);
            if (YdcFile.HashOf(bytes) is { } hash)
                decks[name] = new LocalDeck(name, path, bytes, hash);
        }
        return decks;
    }

    static bool Differs(SyncCharacter character, CharacterRecord rec, Dictionary<string, LocalDeck> local) =>
        !rec.ActiveSeen || !Same(character.Active, rec.BaseActive)
        || character.Decks.Any(deck => rec.Decks.GetValueOrDefault(deck.Name)?.Version != deck.Version || !local.ContainsKey(deck.Name))
        || rec.Decks.Keys.Any(name => !character.Decks.Any(deck => Same(deck.Name, name)));

    static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static string Refusal(string name, string? baseActive) => name + "|" + baseActive;
}
