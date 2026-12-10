using System.Net;
using System.Text.Json;

namespace Chaos;

public sealed record LauncherSyncInfo(int CodeLength, int LinksMost);

/// <summary>The parts of GET /api/info the launcher uses.</summary>
public sealed record ServerInfo(Version? OldestLauncher, LauncherSyncInfo? Sync = null)
{
    public bool TooOld(Version launcher) => OldestLauncher is { } oldest && launcher < oldest;

    public static async Task<ServerInfo?> FetchAsync(HttpClient http, Uri api, CancellationToken cancel = default)
    {
        try
        {
            using var response = await http.GetAsync(new Uri(api, "api/info"), cancel);
            if (response.StatusCode != HttpStatusCode.OK)
                return null;
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
            return Parse(json.RootElement);
        }
        catch (Exception e) when ((e is HttpRequestException or TaskCanceledException or JsonException)
                                  && !cancel.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static ServerInfo? Parse(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True
            ? new ServerInfo(MinVersion(root), SyncBlock(root))
            : null;

    static LauncherSyncInfo? SyncBlock(JsonElement root) =>
        root.TryGetProperty("launcher_sync", out var sync) && sync.ValueKind == JsonValueKind.Object
        && sync.TryGetProperty("enabled", out var enabled) && enabled.ValueKind == JsonValueKind.True
            ? new LauncherSyncInfo(Whole(sync, "code_length") ?? 8, Whole(sync, "links_most") ?? 5)
            : null;

    static int? Whole(JsonElement item, string name) =>
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n > 0
            ? n
            : null;

    // No valid minimum means any launcher is allowed.
    static Version? MinVersion(JsonElement root)
    {
        if (!root.TryGetProperty("launcher", out var launcher) || launcher.ValueKind != JsonValueKind.Object
            || !launcher.TryGetProperty("min", out var min) || min.ValueKind != JsonValueKind.String
            || !Version.TryParse(min.GetString(), out var version))
            return null;
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }
}
