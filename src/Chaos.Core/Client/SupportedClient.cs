using System.Security.Cryptography;

namespace Chaos.Client;

/// <summary>The client build Battle City supports.</summary>
public static class SupportedClient
{
    public const string FileName = "online_pc.dat";
    public const string Version = "Ver.060110.00";
    public const long Length = 3_313_664;
    public const string Sha256 = "c57a405e6b890c17fe89551d36e6df64b56d826f101c675b67308c56381cf9c2";

    public const string PublicSha256 = "853f8412a1e09727ed6dc9bcfbe5de7a3e3a8f6a59e29d41078e1497967e833c";

    public static bool IsSupported(string path) =>
        new FileInfo(path).Length == Length && Sha256Of(path) == Sha256;

    public static string Sha256Of(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static string Sha256Of(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(file));
    }
}
