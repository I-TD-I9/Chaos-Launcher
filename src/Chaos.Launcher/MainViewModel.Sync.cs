using System.IO;
using Chaos.Game;
using Chaos.Sync;

namespace Chaos.Launcher;

public sealed partial class MainViewModel
{
    bool? syncOffered;
    bool syncFailed;
    IReadOnlyList<string>? syncNames;
    int syncing;
    string? syncText;
    readonly CancellationTokenSource closed = new();
    readonly HashSet<string> told = [];

    public SyncRow Row => SyncRow.From(new SyncRowState(syncOffered, settings.SyncDecks, syncing > 0, syncFailed, syncNames,
                                                        starting || running));

    public bool? SyncOffered
    {
        get => syncOffered;
        private set
        {
            if (Set(ref syncOffered, value))
                Raise(nameof(Row));
        }
    }

    public string? SyncText
    {
        get => syncText;
        private set => Set(ref syncText, value);
    }

    // Whether this Play asks the server for anything.
    bool SyncOn => settings.SyncDecks && syncOffered != false;

    void LoadSync()
    {
        syncNames = login.HasToken ? SyncRecord.Load(LauncherSettings.Folder, sync.Files.Record).Names : null;
        syncText = Joined(deckSync.KeptLines());
    }

    static string? Joined(IReadOnlyList<string> lines) => lines.Count == 0 ? null : string.Join("\n", lines);

    public async Task ToggleSyncAsync()
    {
        if (settings.SyncDecks)
        {
            settings.SyncDecks = false;
            SaveSettings();
            Raise(nameof(Row));
            await TurnOffAsync();
            return;
        }
        settings.SyncDecks = true;
        SaveSettings();
        Raise(nameof(Row));
        await SyncAtStartAsync();
    }

    // The secret goes only when the server took the switch. Otherwise the next start tries again.
    async Task TurnOffAsync()
    {
        if (settings.SyncDecks || !await Task.Run(() => login.HasToken))
            return;
        if (await login.TurnOffAsync() == SyncFailure.None)
        {
            syncNames = null;
            Raise(nameof(Row));
        }
    }

    async Task SyncAtStartAsync()
    {
        if (!SyncOn || !await Task.Run(() => login.HasToken))
            return;
        string? saves = null;
        try
        {
            saves = await Task.Run(() => ClientKey.Folder(ClientKey.SaveFolder, game?.Path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        saves ??= ClientKey.Existing(ReadCommonDir());
        bool gameRunning = running || await Task.Run(() => SelfUpdate.IsGameRunning(game?.Path));
        await SyncDecksAsync(() => decks.AtStartAsync(saves, gameRunning));
    }

    async Task SyncDecksAsync(Func<Task<SyncReport>> run, bool play = false, bool unwritten = false)
    {
        SyncReport report;
        syncing++;
        Raise(nameof(Row));
        try
        {
            report = await run();
        }
        catch (Exception)
        {
            report = new SyncReport(SyncOutcome.Unwritable);
        }
        finally
        {
            syncing--;
        }
        await ShowAsync(report, play, unwritten);
    }

    // The ticket for the game, or null. A closed window ends it with a cancel.
    async Task<string?> BeforeStartAsync(string? folder, bool gameOpen, bool unwritten, bool banner)
    {
        PlayStart began;
        syncing++;
        SyncText = Messages.Syncing;
        Raise(nameof(Row));
        try
        {
            began = await decks.BeforeStartAsync(folder, pass: !gameOpen, ticket: true, banner, closed.Token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            began = new PlayStart(new SyncReport(SyncOutcome.Unwritable), null);
        }
        finally
        {
            syncing--;
        }
        if (began.Pass is { } pass)
        {
            await ShowAsync(pass, play: true, unwritten);
        }
        else
        {
            SyncText = null;
            Raise(nameof(Row));
        }
        if (began.Ticket?.Failure == SyncFailure.Outdated)
            Outdated = true;
        return began.Ticket?.Ticket;
    }

    async Task ShowAsync(SyncReport report, bool play, bool unwritten)
    {
        if (report.Outcome == SyncOutcome.Outdated)
            Outdated = true;
        if (report.Outcome == SyncOutcome.Off)
            SyncOffered = false;
        if (report.Outcome == SyncOutcome.Done)
            syncFailed = false;
        else if (SyncRow.Failure(report.Outcome))
            syncFailed = true;
        syncNames = await Task.Run(() => login.HasToken ? SyncRecord.Load(LauncherSettings.Folder, sync.Files.Record).Names : null);
        Raise(nameof(Row));
        var lines = Messages.Play(report, play, unwritten, told);
        // What a pass says stays until Play is pressed, the one at Play too.
        lines = await Task.Run(() => deckSync.KeepLines(lines, report.Outcome == SyncOutcome.Done));
        SyncText = Joined(lines);
    }

    // Seen: Play was pressed.
    async Task ClearLinesAsync()
    {
        SyncText = null;
        await Task.Run(() => deckSync.Edit(record => record.Lines = null));
    }

    public void WindowClosing() => closed.Cancel();

    static string? ReadCommonDir()
    {
        try
        {
            return ClientKey.ReadCommonDir();
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}
