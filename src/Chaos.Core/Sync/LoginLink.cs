using System.ComponentModel;
using System.Security.Cryptography;

namespace Chaos.Sync;

public sealed record TicketResult(string? Ticket, SyncFailure Failure = SyncFailure.None);

// The launcher's secret and the ticket the game carries to its login.
public sealed class LoginLink(SyncApi api, string launcherFolder, DeckSync decks, TimeProvider? clock = null)
{
    public static readonly TimeSpan TicketLimit = TimeSpan.FromSeconds(3);

    public const int TokenBytes = 32;

    readonly TimeProvider clock = clock ?? TimeProvider.System;

    public bool HasToken => LinkToken.Read(launcherFolder, api.Files.Link) is not null;

    // None when the pass just found the server out of reach.
    public Task<TicketResult> ForPlayAsync(SyncReport? pass, bool banner = false, CancellationToken cancel = default) =>
        pass is { Outcome: SyncOutcome.Unreachable or SyncOutcome.TimedOut or SyncOutcome.Outdated or SyncOutcome.Off }
            ? Task.FromResult(new TicketResult(null, pass.Outcome == SyncOutcome.Outdated ? SyncFailure.Outdated : SyncFailure.None))
            : TicketAsync(banner, cancel);

    public async Task<TicketResult> TicketAsync(bool banner = false, CancellationToken cancel = default)
    {
        using var timeout = new CancellationTokenSource(TicketLimit, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
        try
        {
            string? token = LinkToken.Read(launcherFolder, api.Files.Link) ?? Make();
            for (int attempt = 0; token is not null; attempt++)
            {
                var reply = await api.TicketAsync(token, banner, limit.Token);
                if (reply.Ok)
                    return new TicketResult(reply.Value!.Text);
                if (reply.Failure != SyncFailure.Ended)
                    return new TicketResult(null, reply.Failure);
                Drop();
                if (attempt == 1)
                    return new TicketResult(null, SyncFailure.Ended);
                token = Make();
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
        }
        return new TicketResult(null, SyncFailure.Unreachable);
    }

    public async Task<SyncFailure> TurnOffAsync(CancellationToken cancel = default)
    {
        if (LinkToken.Read(launcherFolder, api.Files.Link) is not { } token)
            return SyncFailure.None;
        var failure = await api.UnlinkAsync(token, cancel);
        if (failure is not (SyncFailure.None or SyncFailure.Ended))
            return failure;
        Drop();
        return SyncFailure.None;
    }

    // A new T, kept only when the record is clear of the old one and it reads back.
    string? Make()
    {
        string token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(TokenBytes)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (!decks.Edit(Forgotten))
            return null;
        try
        {
            LinkToken.Write(launcherFolder, token, api.Files.Link);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return null;
        }
        if (LinkToken.Read(launcherFolder, api.Files.Link) != token)
        {
            LinkToken.Forget(launcherFolder, api.Files.Link);
            return null;
        }
        return token;
    }

    void Drop()
    {
        LinkToken.Forget(launcherFolder, api.Files.Link);
        decks.Edit(Forgotten);
    }

    static void Forgotten(SyncRecord record) => (record.Names, record.NotBefore, record.PushNotBefore) = (null, null, null);
}
