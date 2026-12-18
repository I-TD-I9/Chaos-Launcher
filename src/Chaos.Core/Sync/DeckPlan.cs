namespace Chaos.Sync;

public enum DeckStep
{
    Create,
    Overwrite,
    Remove,
    Drop,
    Save,
    Delete,
    Counted,
}

// What the server says about a deck that is no longer on it.
public enum Erased
{
    Unknown,
    Yes,
    No,
}

public sealed record DeckAction(string Name, DeckStep Step, string? Base = null, string? Expected = null);

public sealed record DeckFacts(string Name, string? LocalHash, DateTimeOffset? LocalMtime, bool Unreadable, DeckRecord? Record,
                               string? Refused, string? Held, string? Server, Erased Erased = Erased.Unknown, bool MayDelete = true);

public sealed record DeckPlan(IReadOnlyList<DeckAction> Actions)
{
    public static DeckPlan Make(IEnumerable<DeckFacts> facts, bool play)
    {
        var actions = new List<DeckAction>();
        foreach (var deck in facts.OrderBy(deck => deck.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (deck.Unreadable)
                continue;
            var record = deck.Record;
            if (deck.LocalHash is { } here)
            {
                bool same = record is not null && (here == record.Hash || here == record.Ack);
                if (!same)
                {
                    if (deck.Refused == here || !play && deck.Held == here)
                        actions.Add(new DeckAction(deck.Name, DeckStep.Counted));
                    else
                        actions.Add(Save(deck, record));
                }
                else if (deck.Server is null)
                {
                    if (deck.Erased == Erased.Yes)
                        actions.Add(new DeckAction(deck.Name, DeckStep.Remove, Expected: here));
                    else if (deck.Erased == Erased.No)
                        actions.Add(new DeckAction(deck.Name, DeckStep.Save));
                }
                else if (deck.Server == record!.Version)
                    continue;
                else if (Behind(deck.Server, record.Version))
                    actions.Add(new DeckAction(deck.Name, DeckStep.Save));
                else
                    actions.Add(new DeckAction(deck.Name, DeckStep.Overwrite, Expected: here));
            }
            else if (record is null)
            {
                if (deck.Server is not null)
                    actions.Add(new DeckAction(deck.Name, DeckStep.Create));
            }
            else if (deck.Server is null)
                actions.Add(new DeckAction(deck.Name, DeckStep.Drop));
            else if (deck.Server == record.Version && deck.MayDelete)
                actions.Add(new DeckAction(deck.Name, DeckStep.Delete, record.Version));
            else
                actions.Add(new DeckAction(deck.Name, DeckStep.Create));
        }
        return new DeckPlan(actions);
    }

    public static bool Behind(string server, string recorded) =>
        Parse(server) is { } theirs && Parse(recorded) is { } mine && theirs.CompareTo(mine) < 0;

    public static long? Born(string version) => Parse(version)?.Born;

    public static string? ActiveChange(bool activeSeen, string? config, string? configSeen, string? baseActive, string? refusedActive) =>
        activeSeen && ProfileFolder.Syncs(config) && !string.Equals(config, configSeen, StringComparison.OrdinalIgnoreCase)
        && refusedActive != Outcomes.Refusal(config!, baseActive)
            ? config
            : null;

    static DeckAction Save(DeckFacts deck, DeckRecord? record)
    {
        bool stale = record is null || deck.LocalMtime < record.Mtime
                     || deck.Server is not null && Behind(deck.Server, record.Version);
        return new DeckAction(deck.Name, DeckStep.Save, stale ? null : record!.Version);
    }

    static (long Born, long Rev)? Parse(string version)
    {
        int dot = version.IndexOf('.');
        return dot > 0 && long.TryParse(version.AsSpan(0, dot), out long born) && long.TryParse(version.AsSpan(dot + 1), out long rev)
            ? (born, rev)
            : null;
    }
}
