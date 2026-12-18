using System.Diagnostics;

namespace Chaos.Tests;

static class Junction
{
    public static bool Make(string link, string target, string kind = "/J")
    {
        using var cmd = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink {kind} \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        cmd.StandardOutput.ReadToEnd();
        cmd.StandardError.ReadToEnd();
        cmd.WaitForExit();
        return cmd.ExitCode == 0;
    }
}
