namespace Chaos.Sync;

public enum SyncOutcome
{
    Done,
    NotLinked,
    Off,
    Ended,
    Outdated,
    Locked,
    Unreachable,
    Busy,
    RateLimited,
    NoFolder,
    Unwritable,
    Running,
    TimedOut,
    Cancelled,
}

public enum SyncNoteKind
{
    Skipped,
    BackupFailed,
    LeftOut,
    NotUpdated,
    Damaged,
    KeptBoth,
    Refused,
    Removed,
    Arrived,
}

public sealed record SyncNote(SyncNoteKind Kind, string? Name = null, int Count = 0, string? Text = null);

public sealed record SyncReport(SyncOutcome Outcome, int Written = 0, int Sent = 0, int KeptHere = 0, string? Why = null)
{
    public IReadOnlyList<SyncNote> Notes { get; init; } = [];
}

public sealed class DeckSync(SyncApi api, string launcherFolder, TimeProvider? clock = null, Func<bool>? gameRunning = null)
{
    public const string BackupsFolder = "DeckBackups";

    public static readonly bool WritesNewFolders = true;

    // A little under the server's 30 days.
    static readonly TimeSpan DeletedKept = TimeSpan.FromDays(28);

    static readonly TimeSpan CreatedSlack = TimeSpan.FromSeconds(2);

    static readonly TimeSpan DaylightShift = TimeSpan.FromHours(1);

    readonly TimeProvider clock = clock ?? TimeProvider.System;
    readonly Func<bool> gameRunning = gameRunning ?? (() => false);

    // The deck files each recorded folder held when the game started.
    Dictionary<string, HashSet<string>>? present;

    public async Task<SyncReport> RunAsync(string? commonDir, CancellationToken cancel = default, bool play = true)
    {
        if (LinkToken.Read(launcherFolder, api.Files.Link) is not { } token)
            return new SyncReport(SyncOutcome.NotLinked);
        if (commonDir is null)
            return new SyncReport(SyncOutcome.NoFolder);
        if (!RootUsable(commonDir))
            return new SyncReport(SyncOutcome.NoFolder);
        string root = Path.GetFullPath(commonDir);
        switch (SyncLock.Take(launcherFolder, api.Files.Lock, root, out var taken))
        {
            case LockState.Busy:
                return new SyncReport(SyncOutcome.Locked);
            case LockState.RootUnusable:
                return new SyncReport(SyncOutcome.NoFolder);
            case LockState.Unusable:
                return new SyncReport(SyncOutcome.Unwritable);
        }
        using var held = taken;
        var record = SyncRecord.Load(launcherFolder, clock.GetUtcNow(), api.Files.Record);
        string profiles = ProfileFolder.ProfilesOf(commonDir);
        ProfileFill.RemoveLeftovers(root);
        if (ClearVanished(record, profiles, root))
            Save(record);
        if (record.NotBefore is { } notBefore && clock.GetUtcNow() < notBefore)
            return new SyncReport(SyncOutcome.RateLimited);
        if (record.Names is null && await LoginAsync(token, record, cancel) is { } notYet)
            return notYet;
        var state = await api.StateAsync(token, cancel);
        if (!state.Ok)
        {
            if (Wait(record, state.Failure, state.RetryAfter))
                Save(record);
            return Failed(record, state.Failure, state.Why);
        }
        record.NotBefore = null;
        var listing = state.Value!;
        record.Names = NamesOf(listing);
        bool rootChanged = record.Root is { } known && !string.Equals(known, root, StringComparison.OrdinalIgnoreCase);
        record.Root ??= root;
        var tally = new Tally();
        try
        {
            var listed = listing.Characters.Select(character => Key(character.Id)).ToHashSet();
            var away = Away(record);
            var now = clock.GetUtcNow();
            foreach (var character in listing.Characters)
                if (record.Of(character.Id) is { } mine)
                {
                    mine.Synced ??= mine.Seen;
                    mine.LongGone = mine.Synced is { } synced && now - synced > DeletedKept;
                    mine.Seen = now;
                }
            record.Passed = now;
            var plans = Plans(listing, profiles, record, root, listed, away, tally);
            foreach (var plan in plans)
                if (Stop(record, tally, await CharacterAsync(token, plan, record, tally, play, cancel)))
                    break;
        }
        catch (OperationCanceledException)
        {
            Save(record);
            throw;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            (tally.Outcome, tally.Why) = (SyncOutcome.Unwritable, e.Message);
        }
        return Finish(record, tally, root, rootChanged);
    }

    // Without a good pass behind it, asks first and goes on only when the server knows this PC.
    async Task<SyncReport?> LoginAsync(string token, SyncRecord record, CancellationToken cancel)
    {
        var login = await api.LoginAsync(token, cancel);
        if (!login.Ok)
        {
            if (Wait(record, login.Failure, login.RetryAfter))
                Save(record);
            return Failed(record, login.Failure, login.Why);
        }
        if (login.Value!.Word == LoginWord.Linked)
        {
            (record.NotBefore, record.PushNotBefore) = (null, null);
            return null;
        }
        return new SyncReport(SyncOutcome.NotLinked);
    }

    internal static List<string> NamesOf(SyncState state) =>
        [.. state.Characters.Select(character => SyncApi.Plain(character.Name)).OfType<string>().Take(SyncApi.CharactersMost)];

    // Changes the record alone, between passes.
    public bool Edit(Action<SyncRecord> change)
    {
        if (SyncLock.Take(launcherFolder, api.Files.Lock, launcherFolder, out var taken) != LockState.Taken)
            return false;
        using var held = taken;
        try
        {
            var record = SyncRecord.Load(launcherFolder, clock.GetUtcNow(), api.Files.Record);
            change(record);
            record.Save(launcherFolder, api.Files.Record);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public IReadOnlyList<string> KeptLines() => SyncRecord.Load(launcherFolder, api.Files.Record).Lines ?? [];

    // Puts a pass's lines over the ones not seen yet and keeps them until Play is pressed.
    public IReadOnlyList<string> KeepLines(IReadOnlyList<string> fresh, bool done = false)
    {
        var all = Messages.Merge(fresh, KeptLines(), done);
        Edit(record => record.Lines = all.Count == 0 ? null : [.. all]);
        return all;
    }

    SyncReport Finish(SyncRecord record, Tally tally, string root, bool rootChanged)
    {
        if (rootChanged && tally.Unresolved == 0 && tally.Outcome == SyncOutcome.Done)
            record.Root = root;
        Trim(record);
        Save(record);
        if (tally.LeftOut > 0)
            tally.Notes.Add(new SyncNote(SyncNoteKind.LeftOut, Count: tally.LeftOut));
        if (tally.NotUpdated > 0)
            tally.Notes.Add(new SyncNote(SyncNoteKind.NotUpdated, Count: tally.NotUpdated));
        if (tally.Removed > 0)
            tally.Notes.Add(new SyncNote(SyncNoteKind.Removed, Count: tally.Removed));
        return new SyncReport(tally.Outcome, tally.Written, tally.Sent, tally.KeptHere, tally.Why) { Notes = tally.Notes };
    }

    bool Stop(SyncRecord record, Tally tally, (SyncFailure Failure, string? Reason, int? RetryAfter) result)
    {
        if (result.Failure is SyncFailure.None or SyncFailure.NoCharacter)
            return false;
        Wait(record, result.Failure, result.RetryAfter);
        (tally.Outcome, tally.Why) = (Failed(record, result.Failure, result.Reason).Outcome, result.Reason);
        tally.Unresolved++;
        return result.Failure != SyncFailure.Refused;
    }

    // The records the last good pass did not list. Nothing is known of them before the first pass of this kind.
    static HashSet<string> Away(SyncRecord record) =>
        record.Passed is { } last
            ? record.Characters.Where(pair => !(pair.Value.Seen >= last)).Select(pair => pair.Key).ToHashSet()
            : [];

    // The oldest records of characters that are not listed go first.
    static void Trim(SyncRecord record)
    {
        var order = record.Characters.Where(pair => pair.Value.Seen != record.Passed)
                          .OrderBy(pair => pair.Value.Seen ?? DateTimeOffset.MinValue).Select(pair => pair.Key).ToList();
        foreach (string key in order)
        {
            if (record.Characters.Count <= SyncRecord.CharactersMost)
                break;
            record.Characters.Remove(key);
        }
    }

    List<Plan> Plans(SyncState state, string profiles, SyncRecord record, string root, HashSet<string> listed, HashSet<string> away,
                     Tally tally)
    {
        var folders = state.Characters
                           .Select(character => character.Odd || !character.FolderOk ? null
                                                : ProfileFolder.CharacterFolder(profiles, character.NameHex))
                           .ToList();
        var twins = PathGuard.Twins(folders.OfType<string>().Select(Path.GetFileName)!);
        var plans = new List<Plan>();
        for (int at = 0; at < folders.Count; at++)
        {
            var character = state.Characters[at];
            if (character.Odd)
            {
                tally.Unresolved++;
                continue;
            }
            if (folders[at] is not { } folder || twins.Contains(Path.GetFileName(folder)))
            {
                tally.Notes.Add(new SyncNote(SyncNoteKind.Skipped, character.Name ?? character.NameHex));
                tally.Unresolved++;
                continue;
            }
            string name = Path.GetFileName(folder);
            bool bound = false;
            string key = Key(character.Id);
            // A record that sat out the last pass may belong to somebody else now.
            if (away.Contains(key) && record.Of(character.Id) is { } old
                && !string.Equals(old.NameHex, character.NameHex, StringComparison.OrdinalIgnoreCase))
                record.Forget(character.Id);
            foreach (var other in record.Characters.ToList())
                if (other.Key != key && !listed.Contains(other.Key) && Same(other.Value.Folder, name))
                    record.Characters.Remove(other.Key);
            if (record.Of(character.Id) is { IsBound: true } rec && !Moved(rec, record, root))
            {
                var step = rec.Folder == name ? RenameStep.None : Follow(state, profiles, record, character, rec, name, folder, listed);
                if (step == RenameStep.Wait)
                {
                    tally.Unresolved++;
                    continue;
                }
                bound = step != RenameStep.FirstSync && !Wiped(rec, folder);
            }
            plans.Add(new Plan(character, folder, name, bound, root, away.Contains(key)));
        }
        return plans;
    }

    static bool Moved(CharacterRecord rec, SyncRecord record, string root) =>
        (rec.Root ?? record.Root) is { } was && !Same(was, root);

    internal static DateTimeOffset? CreatedOf(string folder) =>
        Directory.Exists(folder) ? new DateTimeOffset(Directory.GetCreationTimeUtc(folder), TimeSpan.Zero) : null;

    // FAT32 keeps a creation time in local time, so it moves by an hour when daylight saving changes.
    static bool SameCreation(TimeSpan apart) => apart <= CreatedSlack || (apart - DaylightShift).Duration() <= CreatedSlack;

    static bool Wiped(CharacterRecord rec, string folder)
    {
        if (rec.Created is { } was)
            return CreatedOf(folder) is { } now && !SameCreation((now - was).Duration());
        var files = ProfileFolder.DeckFiles(folder);
        bool missing = false, changed = false;
        foreach (var (name, deck) in rec.Decks.Where(pair => pair.Value.Version.Length > 0))
        {
            if (!files.TryGetValue(name, out string? path))
                missing = true;
            else if (LauncherFiles.ReadShared(path) is not { } bytes || YdcFile.HashOf(bytes) is not { } hash || hash == deck.Hash || hash == deck.Ack)
                return false;
            else
                changed = true;
        }
        return missing && changed;
    }

    static bool ClearVanished(SyncRecord record, string profiles, string root)
    {
        bool cleared = false;
        foreach (var rec in record.Characters.Values)
        {
            if (rec.Decks.Count == 0 || Moved(rec, record, root) || rec.Folder.Length == 0 || Path.GetFileName(rec.Folder) != rec.Folder
                || Directory.Exists(Path.Combine(profiles, rec.Folder)))
                continue;
            Wipe(rec);
            cleared = true;
        }
        return cleared;
    }

    static void Wipe(CharacterRecord rec)
    {
        rec.Created = null;
        rec.Decks.Clear();
        rec.Refused.Clear();
        rec.Held.Clear();
        rec.ConfigSeen = null;
    }

    RenameStep Follow(SyncState state, string profiles, SyncRecord record, SyncCharacter character, CharacterRecord rec, string name,
                      string folder, HashSet<string> listed)
    {
        if (rec.NameHex is not { } hex || PathGuard.Folder(profiles, hex).Path is not { } old || Path.GetFileName(old) != rec.Folder)
            return RenameStep.FirstSync;
        bool taken = state.Characters.Any(other => other.Id != character.Id && !other.Odd && other.FolderOk
                                                   && ProfileFolder.CharacterFolder(profiles, other.NameHex) is { } theirs
                                                   && Same(Path.GetFileName(theirs), rec.Folder))
                     || record.Characters.Any(pair => pair.Key != Key(character.Id) && listed.Contains(pair.Key)
                                                      && Same(pair.Value.Folder, rec.Folder));
        var step = Rename.Decide(rec.Folder, name, Directory.Exists(old), Directory.Exists(folder), gameRunning(), taken);
        if (step == RenameStep.Move)
        {
            try
            {
                ProfileFolder.Backup(old, Path.Combine(launcherFolder, api.Files.Backups, Key(character.Id)), clock.GetUtcNow());
                Directory.Move(old, folder);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return RenameStep.FirstSync;
            }
        }
        if (step is RenameStep.CaseOnly or RenameStep.Move)
            (rec.Folder, rec.NameHex) = (name, character.NameHex);
        return step;
    }

    static bool RootUsable(string commonDir)
    {
        try
        {
            Directory.CreateDirectory(commonDir);
            return !PathGuard.IsLink(commonDir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    bool Wait(SyncRecord record, SyncFailure failure, int? retryAfter)
    {
        if (failure != SyncFailure.RateLimited || retryAfter is not > 0)
            return false;
        record.NotBefore = clock.GetUtcNow() + Delay(retryAfter.Value);
        return true;
    }

    static TimeSpan Delay(int seconds) => TimeSpan.FromSeconds(Math.Min(seconds, SyncRecord.WaitMost.TotalSeconds));

    public void GameStarted(string? commonDir)
    {
        present = null;
        if (commonDir is null)
            return;
        try
        {
            string root = Path.GetFullPath(commonDir);
            string profiles = ProfileFolder.ProfilesOf(commonDir);
            var record = SyncRecord.Load(launcherFolder, api.Files.Record);
            var names = new Dictionary<string, HashSet<string>>();
            foreach (var (key, rec) in record.Characters)
            {
                if (rec.Folder.Length == 0 || Path.GetFileName(rec.Folder) != rec.Folder || Moved(rec, record, root))
                    continue;
                names[key] = new HashSet<string>(ProfileFolder.DeckFiles(Path.Combine(profiles, rec.Folder)).Keys,
                                                 StringComparer.OrdinalIgnoreCase);
            }
            present = names;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
    }

    SyncReport Failed(SyncRecord record, SyncFailure failure, string? why)
    {
        if (failure == SyncFailure.Ended)
        {
            LinkToken.Forget(launcherFolder, api.Files.Link);
            (record.Names, record.NotBefore, record.PushNotBefore) = (null, null, null);
            Save(record);
        }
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
            record.Save(launcherFolder, api.Files.Record);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    static string Key(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

    sealed class Tally
    {
        public SyncOutcome Outcome = SyncOutcome.Done;
        public string? Why;
        public int Written;
        public int Sent;
        public int KeptHere;
        public int LeftOut;
        public int NotUpdated;
        public HashSet<long> LongHeld { get; } = [];
        public int Removed;
        public int Unresolved;
        public List<SyncNote> Notes { get; } = [];
    }

    sealed class Plan(SyncCharacter character, string folder, string name, bool bound, string root, bool away)
    {
        public string Root { get; } = root;
        public SyncCharacter Character { get; } = character;
        public string Folder { get; } = folder;
        public string Name { get; } = name;
        public bool Bound { get; } = bound;
        public bool Away { get; } = away;
    }

    sealed record LocalDeck(string Name, string Path, byte[] Bytes, string Hash, DateTimeOffset Mtime);

    sealed class Pushed
    {
        public Dictionary<string, string> Overwrites { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Creates { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool ActiveSent;
        public bool ActiveHeld;
        public bool Limited;
        public int? RetryAfter;
        public bool Forgotten;
    }

    async Task<(SyncFailure, string?, int?)> CharacterAsync(string token, Plan plan, SyncRecord record, Tally tally, bool play,
                                                            CancellationToken cancel)
    {
        var owed = record.Of(plan.Character.Id) is { } before
            ? before.Decks.Where(pair => !plan.Character.Decks.Any(deck => Same(deck.Name, pair.Key))
                                         && ErasedOn(plan.Character, pair.Value, before.LongGone) == Erased.Yes).Select(pair => pair.Key).ToList()
            : [];
        var result = await PassAsync(token, plan, record, tally, play, cancel);
        if (record.Of(plan.Character.Id) is { Created: null } rec)
            rec.Created = CreatedOf(plan.Folder);
        // A deck erased on the server stays owed until its file is gone, whatever kept it, so the day count keeps running.
        if (record.Of(plan.Character.Id) is { } left && owed.Any(left.Decks.ContainsKey))
            tally.LongHeld.Add(plan.Character.Id);
        if (result.Item1 == SyncFailure.None && !tally.LongHeld.Contains(plan.Character.Id) && record.Of(plan.Character.Id) is { } done)
            done.Synced = clock.GetUtcNow();
        return result;
    }

    async Task<(SyncFailure, string?, int?)> PassAsync(string token, Plan plan, SyncRecord record, Tally tally, bool play,
                                                       CancellationToken cancel)
    {
        var character = plan.Character;
        string folder = plan.Folder;
        string backups = Path.Combine(launcherFolder, api.Files.Backups, Key(character.Id));
        FileGate.Prune(backups, clock.GetUtcNow());
        var gate = new FileGate(folder, backups, new RecentCheck(gameRunning, clock).Ask, clock);
        var rec = record.Of(character.Id)!;
        if (!plan.Bound)
        {
            ProfileFolder.Backup(folder, backups, clock.GetUtcNow());
            rec = record.Start(character.Id, plan.Name, character.NameHex, plan.Root);
            rec.Seen = record.Passed;
        }
        else
        {
            rec.Root ??= plan.Root;
            if (rec.Bound is null)
            {
                rec.ConfigSeen ??= rec.BaseActive;
                rec.Bound = true;
            }
        }
        gate.RemoveStrays();

        bool folderThere = Directory.Exists(folder);
        if (!folderThere && !WritesNewFolders)
            return (SyncFailure.None, null, null);
        if (!folderThere)
            Wipe(rec);
        var files = ProfileFolder.DeckFiles(folder);
        var damaged = new List<string>();
        var local = Read(files, damaged);
        foreach (string name in damaged)
        {
            tally.KeptHere++;
            if (ProfileFolder.Syncs(name))
                tally.Notes.Add(new SyncNote(SyncNoteKind.Damaged, name));
            else
                tally.LeftOut++;
        }
        string? config = folderThere ? ProfileFolder.ReadActive(folder) : null;
        Forget(rec.Refused, local);
        Forget(rec.Held, local);

        if (await SettleAsync(token, character, rec, local, cancel) is { } unsettled)
            return unsettled;
        // A character that sat out the last pass loses only decks that were there when the game started.
        var there = plan.Away ? present?.GetValueOrDefault(Key(character.Id)) ?? [] : null;
        var deckPlan = DeckPlan.Make(Facts(character, rec, files, local, damaged, files.Count > 0, there), play);

        var changes = new List<PushChange>();
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var deck in local.Values.Where(deck => !ProfileFolder.Syncs(deck.Name)))
        {
            tally.KeptHere++;
            tally.LeftOut++;
        }
        foreach (var action in deckPlan.Actions)
        {
            if (action.Step == DeckStep.Save)
            {
                var deck = local[action.Name];
                hashes[action.Name] = deck.Hash;
                changes.Add(PushChange.Save(action.Name, action.Base, deck.Bytes));
            }
            else if (action.Step == DeckStep.Counted)
            {
                tally.KeptHere++;
            }
        }
        string? refusedActive = rec.RefusedActive ?? (play ? null : rec.Held.GetValueOrDefault(Outcomes.ActiveKey));
        string? activeAsked = DeckPlan.ActiveChange(rec.ActiveSeen, config, rec.ConfigSeen, rec.BaseActive, refusedActive);
        if (activeAsked is not null)
            changes.Add(PushChange.Active(activeAsked, rec.BaseActive));
        foreach (var action in deckPlan.Actions)
            if (action.Step == DeckStep.Delete)
                changes.Add(PushChange.Delete(action.Name, action.Base!));

        var done = new Pushed
        {
            ActiveHeld = activeAsked is not null
                         || config is not null && (!ProfileFolder.Syncs(config) || refusedActive == Outcomes.Refusal(config, rec.BaseActive)),
        };
        bool pushing = !(record.PushNotBefore is { } notBefore && clock.GetUtcNow() < notBefore);
        if (pushing && changes.Any(change => change.Op == "delete"))
            await BackUpDeletesAsync(token, character.Id, gate, changes, tally, cancel);
        if (!pushing)
            tally.KeptHere += changes.Count;
        var batches = new LinkedList<List<PushChange>>(pushing ? SyncApi.Batches(character.Id, changes) : []);
        while (batches.First is { } first)
        {
            var batch = first.Value;
            batches.RemoveFirst();
            foreach (var change in batch)
                if (change.Op == "save")
                    Outcomes.SetSent(rec, change.Name!, hashes[change.Name!]);
            Save(record);
            var push = await api.PushAsync(token, character.Id, batch, cancel);
            if (push.Failure == SyncFailure.TooLarge && batch.Count > 1)
            {
                batches.AddFirst(batch[(batch.Count / 2)..]);
                batches.AddFirst(batch[..(batch.Count / 2)]);
                continue;
            }
            if (!push.Ok)
                return (push.Failure == SyncFailure.TooLarge ? SyncFailure.Refused : push.Failure, push.Why, push.RetryAfter);
            var results = push.Value!.Results;
            if (results.Count != batch.Count || batch.Where((change, at) => results[at].Op != change.Op).Any())
                return (SyncFailure.Unreachable, null, null);
            tally.Sent += batch.Count;
            for (int at = 0; at < batch.Count; at++)
                Apply(rec, batch[at], results[at], hashes, local, config, done, tally);
            Save(record);
            if (done.Forgotten)
            {
                record.Forget(character.Id);
                return (SyncFailure.None, null, null);
            }
            if (done.Limited)
            {
                if (done.RetryAfter > 0)
                    record.PushNotBefore = clock.GetUtcNow() + Delay(done.RetryAfter.Value);
                return (SyncFailure.RateLimited, null, null);
            }
        }

        var steps = deckPlan.Actions.Where(action => action.Step is DeckStep.Create or DeckStep.Overwrite or DeckStep.Remove or DeckStep.Drop)
                            .ToList();
        if (steps.Count == 0 && done.Overwrites.Count == 0 && done.Creates.Count == 0 && !done.ActiveSent
            && rec.ActiveSeen && Same(character.Active, rec.BaseActive)
            && (character.Active is null || done.ActiveHeld || Same(character.Active, config)))
            return (SyncFailure.None, null, null);
        var pull = await api.PullAsync(token, character.Id, null, cancel);
        if (!pull.Ok)
            return (pull.Failure, pull.Why, pull.RetryAfter);

        files = ProfileFolder.DeckFiles(folder);
        local = Read(files);
        var served = pull.Value!.Decks.ToDictionary(deck => deck.Name, StringComparer.OrdinalIgnoreCase);
        var hashOnServer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var deck in pull.Value.Decks)
            if (deck.Ydc is { } file && YdcFile.HashOf(file) is { } hash)
                hashOnServer[deck.Name] = hash;

        foreach (var action in steps)
        {
            switch (action.Step)
            {
                case DeckStep.Create:
                    Fetch(gate, rec, tally, folder, served, files, local, action.Name, null, cancel);
                    break;
                case DeckStep.Overwrite:
                    Fetch(gate, rec, tally, folder, served, files, local, action.Name, action.Expected, cancel);
                    break;
                case DeckStep.Remove when !served.ContainsKey(action.Name):
                    cancel.ThrowIfCancellationRequested();
                    if (Counted(gate.Delete(action.Name, action.Expected!), action.Name, tally))
                    {
                        rec.Decks.Remove(action.Name);
                        tally.Removed++;
                    }
                    else if (rec.LongGone)
                        tally.LongHeld.Add(character.Id);
                    break;
                case DeckStep.Drop when !served.ContainsKey(action.Name):
                    rec.Decks.Remove(action.Name);
                    break;
            }
        }
        foreach (var (name, expected) in done.Overwrites)
            Fetch(gate, rec, tally, folder, served, files, local, name, expected, cancel);
        foreach (string name in done.Creates)
            Fetch(gate, rec, tally, folder, served, files, local, name, null, cancel);

        string? active = pull.Value.Active;
        bool firstSeen = !rec.ActiveSeen;
        rec.ActiveSeen = true;
        rec.BaseActive = active;
        // A pick kept on the first sync is not seen yet, so the next pass sends it up.
        bool kept = firstSeen && config is not null && local.ContainsKey(config) && !Same(config, active);
        if (firstSeen)
            rec.ConfigSeen = active is not null && !kept ? config : null;
        if (active is not null && !done.ActiveHeld && !Same(config, active)
            && !kept
            && pull.Value.Decks.FirstOrDefault(deck => Same(deck.Name, active)) is { Playable: true } chosen
            && hashOnServer.TryGetValue(chosen.Name, out var chosenHash)
            && Read(ProfileFolder.DeckFiles(folder)).TryGetValue(chosen.Name, out var onDisk) && onDisk.Hash == chosenHash)
        {
            cancel.ThrowIfCancellationRequested();
            var written = gate.SetActive(Path.GetFileNameWithoutExtension(onDisk.Path), config);
            // A refusal here is about config.txt, not a deck, so it has no deck line.
            if (written.Refusal != GateRefusal.None)
                tally.KeptHere++;
            else if (Counted(written, onDisk.Name, tally))
                rec.ConfigSeen = written.ReadBack ?? Path.GetFileNameWithoutExtension(onDisk.Path);
        }
        return (SyncFailure.None, null, null);
    }

    async Task BackUpDeletesAsync(string token, long id, FileGate gate, List<PushChange> changes, Tally tally, CancellationToken cancel)
    {
        var names = changes.Where(change => change.Op == "delete").Select(change => change.Name!).ToList();
        var pull = await api.PullAsync(token, id, names, cancel);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var deck in pull.Ok ? pull.Value!.Decks : [])
        {
            if (!names.Contains(deck.Name, StringComparer.OrdinalIgnoreCase))
                continue;
            if (deck.Ydc is { } file && gate.BackUp(deck.Name, file))
                kept.Add(deck.Name);
            else
                tally.Notes.Add(new SyncNote(SyncNoteKind.BackupFailed, deck.Name));
        }
        changes.RemoveAll(change => change.Op == "delete" && !kept.Contains(change.Name!));
    }

    static void Apply(CharacterRecord rec, PushChange change, PushResult result, Dictionary<string, string> hashes,
                      Dictionary<string, LocalDeck> local, string? config, Pushed done, Tally tally)
    {
        string name = change.Name!;
        var outcome = change.Op switch
        {
            "save" => Outcomes.Save(rec, name, hashes[name], local[name].Mtime, result),
            "delete" => Outcomes.Delete(rec, name, result),
            _ => Outcomes.Active(rec, name, config, result),
        };
        if (outcome.Note is { } note)
            tally.Notes.Add(note);
        if (change.Op == "save" && result.Outcome == "refused")
            tally.KeptHere++;
        if (outcome.File == FileStep.Overwrite)
            done.Overwrites[name] = outcome.Expected!;
        else if (outcome.File == FileStep.Create)
            done.Creates.Add(name);
        if (change.Op == "active")
        {
            done.ActiveSent = true;
            if (result.Outcome is "set" or "conflict")
                done.ActiveHeld = false;
        }
        if (result.Copy is { } copy && !rec.Decks.ContainsKey(copy.Name))
            done.Creates.Add(copy.Name);
        done.Limited |= outcome.Limited;
        done.RetryAfter = Math.Max(done.RetryAfter ?? 0, outcome.RetryAfter ?? 0);
        done.Forgotten |= outcome.Forgotten;
    }

    void Fetch(FileGate gate, CharacterRecord rec, Tally tally, string folder, Dictionary<string, PulledDeck> served,
               Dictionary<string, string> files, Dictionary<string, LocalDeck> local, string name, string? expected,
               CancellationToken cancel)
    {
        if (!served.TryGetValue(name, out var deck) || deck.Ydc is not { } file || YdcFile.HashOf(file) is not { } hash)
            return;
        if (expected is null)
        {
            if (files.ContainsKey(name))
                return;
            cancel.ThrowIfCancellationRequested();
            var created = gate.Create(deck.Name, file);
            if (!Counted(created, deck.Name, tally))
                return;
            hash = created.ReadBack ?? hash;
        }
        else if (local.TryGetValue(name, out var here))
        {
            if (here.Hash != hash)
            {
                if (here.Hash != expected)
                    return;
                cancel.ThrowIfCancellationRequested();
                var written = gate.Overwrite(deck.Name, file, expected);
                if (!Counted(written, deck.Name, tally))
                    return;
                hash = written.ReadBack ?? hash;
            }
        }
        else
        {
            return;
        }
        rec.Decks.Remove(name);
        rec.Decks[deck.Name] = new DeckRecord { Version = deck.Version, Hash = hash, Mtime = WrittenAt(folder, deck.Name) };
    }

    async Task<(SyncFailure, string?, int?)?> SettleAsync(string token, SyncCharacter character, CharacterRecord rec,
                                                          Dictionary<string, LocalDeck> local, CancellationToken cancel)
    {
        var pending = rec.Decks.Where(pair => pair.Value.Sent is not null).Select(pair => pair.Key).ToList();
        if (pending.Count == 0)
            return null;
        var asked = pending.Where(name => character.Decks.FirstOrDefault(deck => Same(deck.Name, name)) is { } theirs
                                          && theirs.Version != rec.Decks[name].Version)
                           .ToList();
        SyncPull? pulled = null;
        if (asked.Count > 0)
        {
            var reply = await api.PullAsync(token, character.Id, asked, cancel);
            if (!reply.Ok)
                return (reply.Failure, reply.Why, reply.RetryAfter);
            pulled = reply.Value;
        }
        foreach (string name in pending)
        {
            var kept = rec.Decks[name];
            var theirs = pulled?.Decks.FirstOrDefault(deck => Same(deck.Name, name));
            if (theirs?.Ydc is { } file && YdcFile.HashOf(file) == kept.Sent)
            {
                kept.Version = theirs.Version;
                kept.Hash = kept.Sent!;
                if (local.TryGetValue(name, out var here) && here.Hash == kept.Sent)
                    kept.Mtime = here.Mtime;
                kept.Sent = null;
            }
            else
            {
                Outcomes.SetSent(rec, name, null);
            }
        }
        return null;
    }

    static void Forget(Dictionary<string, string> hashes, Dictionary<string, LocalDeck> local)
    {
        foreach (var (name, hash) in hashes.ToList())
            if (name != Outcomes.ActiveKey && (!local.TryGetValue(name, out var here) || here.Hash != hash))
                hashes.Remove(name);
    }

    static List<DeckFacts> Facts(SyncCharacter character, CharacterRecord rec, Dictionary<string, string> files,
                                 Dictionary<string, LocalDeck> local, List<string>? damaged, bool folderHasDecks, HashSet<string>? there)
    {
        var unreadable = new HashSet<string>(damaged ?? files.Keys.Where(name => !local.ContainsKey(name)), StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        names.UnionWith(local.Keys.Where(ProfileFolder.Syncs));
        names.UnionWith(unreadable.Where(ProfileFolder.Syncs));
        names.UnionWith(rec.Decks.Keys);
        names.UnionWith(character.Decks.Select(deck => deck.Name));
        var facts = new List<DeckFacts>();
        foreach (string name in names)
        {
            local.TryGetValue(name, out var here);
            var kept = rec.Decks.GetValueOrDefault(name) is { Version.Length: > 0 } known ? known : null;
            string? server = character.Decks.FirstOrDefault(deck => Same(deck.Name, name))?.Version;
            facts.Add(new DeckFacts(name, here?.Hash, here?.Mtime, unreadable.Contains(name), kept,
                                    rec.Refused.GetValueOrDefault(name), rec.Held.GetValueOrDefault(name), server,
                                    ErasedOn(character, kept, rec.LongGone), folderHasDecks && (there is null || there.Contains(name))));
        }
        return facts;
    }

    // After a long time away the list has forgotten what was deleted, so a missing deck counts as deleted.
    static Erased ErasedOn(SyncCharacter character, DeckRecord? kept, bool longGone) =>
        character.Deleted is not { } born || kept is null || DeckPlan.Born(kept.Version) is not { } at ? Erased.Unknown
        : born.Contains(at) || longGone ? Erased.Yes : Erased.No;

    static bool Counted(GateResult result, string name, Tally tally)
    {
        switch (result.Refusal)
        {
            case GateRefusal.None:
                tally.Written++;
                return true;
            case GateRefusal.BackupFailed:
                tally.Notes.Add(new SyncNote(SyncNoteKind.BackupFailed, name));
                tally.KeptHere++;
                break;
            case GateRefusal.ReadOnly or GateRefusal.Locked:
                tally.KeptHere++;
                tally.NotUpdated++;
                break;
        }
        return false;
    }

    static Dictionary<string, LocalDeck> Read(Dictionary<string, string> files, List<string>? damaged = null)
    {
        var decks = new Dictionary<string, LocalDeck>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, path) in files)
        {
            if (LauncherFiles.ReadShared(path) is { } bytes && YdcFile.HashOf(bytes) is { } hash)
                decks[name] = new LocalDeck(name, path, bytes, hash, File.GetLastWriteTimeUtc(path));
            else
                damaged?.Add(name);
        }
        return decks;
    }

    static DateTimeOffset? WrittenAt(string folder, string name) =>
        ProfileFolder.DeckFiles(folder).TryGetValue(name, out string? path) ? File.GetLastWriteTimeUtc(path) : null;

    static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
