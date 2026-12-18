namespace Chaos.Sync;

public enum FileStep
{
    None,
    Overwrite,
    Create,
}

public sealed record Outcome(FileStep File = FileStep.None, string? Expected = null, SyncNote? Note = null, bool Limited = false,
                             int? RetryAfter = null, bool Forgotten = false);

public static class Outcomes
{
    public const string ActiveKey = "|active";

    static readonly HashSet<string> Permanent =
        ["deck_name_invalid", "ydc_malformed", "ydc_header", "ydc_too_big", "ydc_unknown_card"];

    public static string Refusal(string name, string? baseActive) => name + "|" + baseActive;

    public static Outcome Save(CharacterRecord rec, string name, string sent, DateTimeOffset? mtime, PushResult result)
    {
        switch (result.Outcome)
        {
            case "saved" or "same" when result.Deck is { } deck:
                rec.Decks.Remove(name);
                rec.Decks[deck.Name] = new DeckRecord { Version = deck.Version, Hash = sent, Mtime = mtime };
                Clear(rec, name);
                return new Outcome();
            case "kept_server" or "kept_both":
                Clear(rec, name);
                SetSent(rec, name, null);
                return new Outcome(FileStep.Overwrite, sent,
                                   result is { Outcome: "kept_both", Copy: { } copy } ? new SyncNote(SyncNoteKind.KeptBoth, name, Text: copy.Name) : null);
            case "refused":
                SetSent(rec, name, null);
                if (result.Error == "rate_limited")
                    return new Outcome(Limited: true, RetryAfter: result.RetryAfter);
                if (result.Error == "no_character")
                    return new Outcome(Forgotten: true);
                if (result.Error is { } error && Permanent.Contains(error))
                    rec.Refused[name] = sent;
                else
                    rec.Held[name] = sent;
                return new Outcome(Note: new SyncNote(SyncNoteKind.Refused, name, Text: result.Message));
            default:
                return new Outcome();
        }
    }

    public static Outcome Delete(CharacterRecord rec, string name, PushResult result)
    {
        switch (result.Outcome)
        {
            case "deleted" or "gone":
                rec.Decks.Remove(name);
                return new Outcome();
            case "conflict":
                rec.Decks.Remove(name);
                return new Outcome(FileStep.Create);
            case "refused" when result.Error == "no_character":
                return new Outcome(Forgotten: true);
            case "refused" when result.Error == "rate_limited":
                return new Outcome(Limited: true, RetryAfter: result.RetryAfter);
            case "refused":
                return new Outcome(Note: new SyncNote(SyncNoteKind.Refused, name, Text: result.Message));
            default:
                return new Outcome();
        }
    }

    public static Outcome Active(CharacterRecord rec, string name, string? configRead, PushResult result)
    {
        switch (result.Outcome)
        {
            case "set" or "conflict":
                (rec.BaseActive, rec.RefusedActive, rec.ConfigSeen) = (result.Active, null, configRead);
                rec.Held.Remove(ActiveKey);
                return new Outcome();
            case "refused" when result.Error == "rate_limited":
                return new Outcome(Limited: true, RetryAfter: result.RetryAfter);
            case "refused" when result.Error == "no_character":
                return new Outcome(Forgotten: true);
            case "refused":
                if (result.Error == "deck_not_found")
                {
                    rec.Held[ActiveKey] = Refusal(name, rec.BaseActive);
                    return new Outcome();
                }
                rec.RefusedActive = Refusal(name, rec.BaseActive);
                rec.ConfigSeen = configRead;
                return new Outcome();
            default:
                return new Outcome();
        }
    }

    public static void SetSent(CharacterRecord rec, string name, string? hash)
    {
        if (hash is not null)
        {
            if (rec.Decks.TryGetValue(name, out var kept))
                kept.Sent = hash;
            else
                rec.Decks[name] = new DeckRecord { Sent = hash };
        }
        else if (rec.Decks.TryGetValue(name, out var kept))
        {
            kept.Sent = null;
            if (kept.Version.Length == 0)
                rec.Decks.Remove(name);
        }
    }

    static void Clear(CharacterRecord rec, string name)
    {
        rec.Refused.Remove(name);
        rec.Held.Remove(name);
    }
}
