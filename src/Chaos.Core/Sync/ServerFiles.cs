using System.Security.Cryptography;
using System.Text;

namespace Chaos.Sync;

public sealed record ServerFiles(string Link, string Record, string Backups, string Lock)
{
    public static ServerFiles For(Uri api)
    {
        string origin = Origin(api);
        if (origin == Origin(ServerEndpoints.Public.Api))
            return new ServerFiles(LinkToken.FileName, SyncRecord.FileName, DeckSync.BackupsFolder, SyncLock.FileName);
        string tag = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(origin)))[..8];
        return new ServerFiles($"link-{tag}.bin", $"sync-{tag}.json", Path.Combine(DeckSync.BackupsFolder, tag), $"sync-{tag}.lock");
    }

    static string Origin(Uri api) => api.GetLeftPart(UriPartial.Authority).ToLowerInvariant();
}
