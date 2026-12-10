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
    readonly TimeProvider clock = clock ?? TimeProvider.System;

    public static string? Label() => null;

    public async Task<LinkOutcome> RunAsync(Action<LinkGrant> show, CancellationToken cancel = default)
    {
        var start = await api.StartAsync(Label(), cancel);
        if (!start.Ok)
            return Refused(start.Failure);
        var grant = start.Value!;
        show(grant);
        var expires = clock.GetUtcNow() + TimeSpan.FromSeconds(grant.ExpiresIn);
        int interval = grant.Interval;
        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), clock, cancel);
            if (clock.GetUtcNow() >= expires)
                return LinkOutcome.Expired;
            var poll = await api.PollAsync(grant.DeviceCode, interval, cancel);
            if (!poll.Ok)
            {
                if (poll.Failure is SyncFailure.Unreachable or SyncFailure.RateLimited or SyncFailure.Busy)
                {
                    interval = Math.Max(interval, poll.RetryAfter ?? 0);
                    continue;
                }
                return Refused(poll.Failure);
            }
            var answer = poll.Value!;
            switch (answer.State)
            {
                case PollState.Pending:
                case PollState.SlowDown:
                    interval = answer.Interval;
                    break;
                case PollState.Linked:
                    LinkToken.Write(launcherFolder, answer.Token!);
                    var record = SyncRecord.Load(launcherFolder);
                    record.Label = answer.Label;
                    record.Save(launcherFolder);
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
        if (LinkToken.Read(launcherFolder) is not { } token)
            return SyncFailure.None;
        var failure = await api.UnlinkAsync(token, cancel);
        if (failure is SyncFailure.None or SyncFailure.Ended)
        {
            LinkToken.Forget(launcherFolder);
            return SyncFailure.None;
        }
        return failure;
    }

    static LinkOutcome Refused(SyncFailure failure) => failure switch
    {
        SyncFailure.Off => LinkOutcome.Off,
        SyncFailure.Outdated => LinkOutcome.Outdated,
        SyncFailure.Busy or SyncFailure.RateLimited => LinkOutcome.Busy,
        _ => LinkOutcome.Unreachable,
    };
}
