namespace Chaos.Sync;

public enum RenameStep
{
    None,
    CaseOnly,
    Move,
    Wait,
    FirstSync,
}

public static class Rename
{
    public static RenameStep Decide(string oldFolder, string newFolder, bool oldExists, bool newExists, bool gameRunning, bool oldTaken)
    {
        if (oldFolder == newFolder)
            return RenameStep.None;
        if (string.Equals(oldFolder, newFolder, StringComparison.OrdinalIgnoreCase))
            return RenameStep.CaseOnly;
        if (gameRunning)
            return RenameStep.Wait;
        return oldExists && !newExists && !oldTaken ? RenameStep.Move : RenameStep.FirstSync;
    }
}
