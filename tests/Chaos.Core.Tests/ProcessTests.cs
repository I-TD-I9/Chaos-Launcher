using Chaos.Game;

namespace Chaos.Tests;

public sealed class ProcessTests
{
    const int Mine = 2;

    static readonly string[] Folders = [@"C:\Users\x\AppData\Local\ChaosLauncher", @"C:\Games\Yu-Gi-Oh Online"];

    static bool Running(params ProcessFact[] found) => GameProcess.IsRunning(found, Mine, Folders);

    [Fact]
    public void NoProcessIsNotRunning() => Assert.False(Running());

    [Fact]
    public void OtherSessionNotCounted() =>
        Assert.False(Running(new ProcessFact(5, @"C:\Games\Yu-Gi-Oh Online\online_pc.exe")));

    [Fact]
    public void OtherPathNotCounted() =>
        Assert.False(Running(new ProcessFact(Mine, @"D:\Elsewhere\online_pc.exe")));

    [Fact]
    public void SameSessionUnreadablePathCounts() => Assert.True(Running(new ProcessFact(Mine, null)));

    [Fact]
    public void TheLaunchersCopyCounts() =>
        Assert.True(Running(new ProcessFact(Mine, @"C:\Users\x\AppData\Local\ChaosLauncher\online_pc.exe")));

    [Fact]
    public void ACopyInTheGameFolderCounts() =>
        Assert.True(Running(new ProcessFact(Mine, @"c:\games\yu-gi-oh online\ONLINE_PC.DAT")));

    [Fact]
    public void AFolderThatOnlyStartsTheSameIsNotInside() =>
        Assert.False(Running(new ProcessFact(Mine, @"C:\Games\Yu-Gi-Oh Online 2\online_pc.exe")));

    [Fact]
    public void OneMatchAmongOthersIsEnough() =>
        Assert.True(Running(new ProcessFact(9, null), new ProcessFact(Mine, @"D:\x\online_pc.exe"),
                            new ProcessFact(Mine, @"C:\Games\Yu-Gi-Oh Online\Data\online_pc.exe")));

    [Fact]
    public void WithNoFoldersOnlyAnUnreadablePathCounts()
    {
        Assert.False(GameProcess.IsRunning([new ProcessFact(Mine, @"C:\Games\online_pc.exe")], Mine, []));
        Assert.True(GameProcess.IsRunning([new ProcessFact(Mine, null)], Mine, []));
    }
}
