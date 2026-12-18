using System.ComponentModel;

namespace Chaos.Sync;

public enum LinkOutcome
{
    Linked,
    Denied,
    Expired,
    TooManyLinks,
    Off,
    Outdated,
    Busy,
    Unreachable,
}

public sealed class LinkFlow(SyncApi api, string launcherFolder, TimeProvider? clock = null)
{
    public const int PageMost = 300;

    public static readonly TimeSpan PollGrace = TimeSpan.FromSeconds(3);

    readonly TimeProvider clock = clock ?? TimeProvider.System;

    public static string? Label() => null;

    public async Task<LinkOutcome> RunAsync(Action<LinkGrant> show, CancellationToken cancel = default)
    {
        var start = await api.StartAsync(Label(), cancel);
        if (!start.Ok)
            return Refused(start.Failure);
        var grant = start.Value!;
        show(grant);
        var expires = clock.GetUtcNow() + TimeSpan.FromSeconds(Math.Clamp(grant.ExpiresIn, SyncApi.ExpiresLeast, SyncApi.ExpiresMost));
        int interval = Clamp(grant.Interval);
        using var pollStop = new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock);
        using var arm = cancel.Register(() => pollStop.CancelAfter(PollGrace));
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), clock, cancel);
            if (clock.GetUtcNow() >= expires)
                return LinkOutcome.Expired;
            var poll = await api.PollAsync(grant.DeviceCode, interval, pollStop.Token);
            if (!poll.Ok)
            {
                if (poll.Failure is SyncFailure.Unreachable or SyncFailure.RateLimited or SyncFailure.Busy)
                {
                    interval = Clamp(Math.Max(interval, poll.RetryAfter ?? 0));
                    continue;
                }
                return Refused(poll.Failure);
            }
            var answer = poll.Value!;
            switch (answer.State)
            {
                case PollState.Pending:
                case PollState.SlowDown:
                    interval = Clamp(answer.Interval);
                    break;
                case PollState.Linked:
                    await KeepAsync(answer, cancel);
                    return LinkOutcome.Linked;
                case PollState.Denied:
                    return LinkOutcome.Denied;
                case PollState.TooManyLinks:
                    return LinkOutcome.TooManyLinks;
                default:
                    return LinkOutcome.Expired;
            }
        }
    }

    public async Task<SyncFailure> UnlinkAsync(CancellationToken cancel = default)
    {
        if (LinkToken.Read(launcherFolder, api.Files.Link) is not { } token)
            return SyncFailure.None;
        var failure = await api.UnlinkAsync(token, cancel);
        if (failure is SyncFailure.None or SyncFailure.Ended)
        {
            LinkToken.Forget(launcherFolder, api.Files.Link);
            return SyncFailure.None;
        }
        return failure;
    }

    async Task KeepAsync(LinkPoll answer, CancellationToken cancel)
    {
        string token = answer.Token!;
        if (cancel.IsCancellationRequested)
        {
            await api.UnlinkAsync(token);
            cancel.ThrowIfCancellationRequested();
        }
        try
        {
            LinkToken.Write(launcherFolder, token, api.Files.Link);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            await api.UnlinkAsync(token);
            throw;
        }
        try
        {
            var record = SyncRecord.Load(launcherFolder, api.Files.Record);
            record.Label = answer.Label;
            record.EndedWhy = null;
            record.EndedAt = null;
            record.Save(launcherFolder, api.Files.Record);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public static Uri PageFor(Uri? verify, Uri api)
    {
        if (verify is { IsAbsoluteUri: true } page && page.AbsoluteUri.Length < PageMost && page.UserInfo.Length == 0)
        {
            if (page.Scheme == Uri.UriSchemeHttps && page.IsDefaultPort
                && string.Equals(page.Host, ServerEndpoints.AccountPage.Host, StringComparison.OrdinalIgnoreCase))
                return page;
            if (api.IsLoopback && page.IsLoopback && (page.Scheme == Uri.UriSchemeHttps || page.Scheme == Uri.UriSchemeHttp))
                return page;
        }
        return ServerEndpoints.AccountPage;
    }

    static int Clamp(int interval) => Math.Clamp(interval, SyncApi.IntervalLeast, SyncApi.IntervalMost);

    static LinkOutcome Refused(SyncFailure failure) => failure switch
    {
        SyncFailure.Off => LinkOutcome.Off,
        SyncFailure.Outdated => LinkOutcome.Outdated,
        SyncFailure.Busy or SyncFailure.RateLimited => LinkOutcome.Busy,
        _ => LinkOutcome.Unreachable,
    };
}
