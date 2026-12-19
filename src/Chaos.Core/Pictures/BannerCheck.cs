using System.Security.Cryptography;

namespace Chaos.Pictures;

/// <summary>Checks that the game will find the gift banner as the server's set has it.</summary>
public static class BannerCheck
{
    // Each of the six files is whole and is the set's own. Anything else, a problem reading included, is no.
    public static bool InPlace(string resultFolder, ArtManifest? applied)
    {
        if (applied is null)
            return false;
        try
        {
            foreach (string path in Banner.Paths)
            {
                var entry = applied.Files.FirstOrDefault(file => file.Path == path);
                if (entry.Path is null || entry.Size != Banner.Size)
                    return false;
                var info = new FileInfo(Path.Combine(resultFolder, Path.GetFileName(path)));
                if (!info.Exists || info.Length != Banner.Size || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return false;
                using var stream = info.OpenRead();
                if (Convert.ToHexStringLower(SHA256.HashData(stream)) != entry.Sha256)
                    return false;
            }
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
