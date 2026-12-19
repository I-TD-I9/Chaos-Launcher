using System.Net;
using System.Security.Cryptography;

namespace Chaos.Pictures;

/// <summary>Result of a picture update.</summary>
public enum PicturesOutcome
{
    None,
    UpToDate,
    Unfinished,
    Unreachable,
    Refused,
    Unwritable,
}

/// <summary>Picture update progress.</summary>
public readonly record struct PicturesProgress(int Done, int Total);

/// <summary>Brings a folder in line with a manifest from the server.</summary>
public abstract class PictureUpdater
{
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(90);

    const int MaxParallel = 4;

    const int Retries = 2;

    // 6000 entries is under 1 MB.
    const int MaxManifestSize = 2 * 1024 * 1024;

    // HttpClient.Timeout only covers the headers.
    static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    readonly HttpClient http;
    readonly Uri api;
    readonly TimeProvider clock;

    private protected PictureUpdater(HttpClient http, Uri api, TimeProvider? clock)
    {
        this.http = http;
        this.api = api;
        this.clock = clock ?? TimeProvider.System;
    }

    // The manifest the folder was brought in line with, or null if the last update didn't get there.
    public ArtManifest? Applied { get; private set; }

    // The outcome to tell the player about when two updates ran.
    public static PicturesOutcome Worse(PicturesOutcome first, PicturesOutcome second) => Rank(second) > Rank(first) ? second : first;

    static int Rank(PicturesOutcome outcome) => outcome switch
    {
        PicturesOutcome.Unwritable => 5,
        PicturesOutcome.Unfinished => 4,
        PicturesOutcome.Unreachable => 3,
        PicturesOutcome.Refused => 2,
        PicturesOutcome.UpToDate => 1,
        _ => 0,
    };

    // Where the manifest is, relative to the API.
    private protected abstract string ManifestPath { get; }

    private protected abstract ArtKind Kind { get; }

    private protected abstract string Staging(string folder);

    // Takes out links in the part of the folder this set uses.
    private protected abstract void RemoveLinks(string folder);

    // Lets a kind of picture refuse a downloaded file.
    private protected virtual bool Accepts(ArtFile file, string path) => true;

    private protected abstract void Place(string folder, string staging, ArtManifest manifest, List<ArtFile> missing);

    private protected abstract PicturesOutcome Clear(string folder);

    public async Task<PicturesOutcome> UpdateAsync(string folder, IProgress<PicturesProgress>? progress = null,
                                                   CancellationToken cancel = default)
    {
        Applied = null;
        using var deadline = new CancellationTokenSource(TimeLimit, clock);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(cancel, deadline.Token);
        HttpStatusCode status;
        byte[]? body;
        try
        {
            (status, body) = await ManifestAsync(time.Token);
        }
        catch (Exception e) when (IsNetworkError(e, cancel))
        {
            return PicturesOutcome.Unreachable;
        }
        try
        {
            // 404: the server has none.
            if (status == HttpStatusCode.NotFound)
                return await Task.Run(() => Clear(folder));
            if (status != HttpStatusCode.OK)
                return PicturesOutcome.Unreachable;
            if (body is null || ArtManifest.Read(body, Kind).Manifest is not { } manifest)
                return PicturesOutcome.Refused;

            progress?.Report(new PicturesProgress(0, 0));
            string staging = Staging(folder);
            List<ArtFile> missing;
            try
            {
                missing = await Task.Run(() => FindMissing(folder, staging, manifest), time.Token);
                var fetched = await FetchAllAsync([.. missing.DistinctBy(file => file.StoredName)], staging, progress, time.Token);
                if (fetched != PicturesOutcome.UpToDate)
                    return fetched;
            }
            catch (Exception) when (deadline.IsCancellationRequested && !cancel.IsCancellationRequested)
            {
                return PicturesOutcome.Unfinished;
            }
            // Can't be cancelled once started.
            await Task.Run(() => Place(folder, staging, manifest, missing));
            Applied = manifest;
            return PicturesOutcome.UpToDate;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return PicturesOutcome.Unwritable;
        }
    }

    async Task<(HttpStatusCode Status, byte[]? Body)> ManifestAsync(CancellationToken cancel)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
        using var response = await http.GetAsync(new Uri(api, ManifestPath), HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (response.StatusCode != HttpStatusCode.OK)
            return (response.StatusCode, null);
        // Read as bytes, ignoring the charset.
        await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
        using var body = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer, limit.Token)) > 0)
        {
            if (body.Length + read > MaxManifestSize)
                return (HttpStatusCode.OK, null);
            body.Write(buffer, 0, read);
        }
        return (HttpStatusCode.OK, body.ToArray());
    }

    List<ArtFile> FindMissing(string folder, string staging, ArtManifest manifest)
    {
        RemoveLinks(folder);
        RemoveLinksUnder(staging);
        return [.. manifest.Files.Where(file => !Matches(Local(folder, file), file))];
    }

    async Task<PicturesOutcome> FetchAllAsync(List<ArtFile> files, string staging, IProgress<PicturesProgress>? progress,
                                              CancellationToken cancel)
    {
        if (files.Count == 0)
            return PicturesOutcome.UpToDate;
        Directory.CreateDirectory(staging);
        progress?.Report(new PicturesProgress(0, files.Count));
        int done = 0;
        var outcome = PicturesOutcome.UpToDate;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = MaxParallel, CancellationToken = stop.Token },
                async (file, token) =>
                {
                    string staged = Path.Combine(staging, file.StoredName);
                    var fetched = Matches(staged, file) ? PicturesOutcome.UpToDate : await FetchAsync(file, staged, token);
                    if (fetched != PicturesOutcome.UpToDate)
                    {
                        outcome = fetched;
                        await stop.CancelAsync();
                        return;
                    }
                    progress?.Report(new PicturesProgress(Interlocked.Increment(ref done), files.Count));
                });
        }
        catch (Exception) when (outcome != PicturesOutcome.UpToDate)
        {
            // Cancelled because another file failed.
        }
        return outcome;
    }

    async Task<PicturesOutcome> FetchAsync(ArtFile file, string staged, CancellationToken cancel)
    {
        for (int retry = 0; ; retry++)
        {
            PicturesOutcome fetched;
            try
            {
                fetched = await TryFetchAsync(file, staged, cancel);
            }
            catch (Exception e) when (IsNetworkError(e, cancel))
            {
                fetched = PicturesOutcome.Unreachable;
            }
            if (fetched != PicturesOutcome.Unreachable || retry == Retries)
                return fetched;
            await Task.Delay(TimeSpan.FromSeconds(retry + 1), clock, cancel);
        }
    }

    // Downloads from art/files/ and checks size and hash.
    async Task<PicturesOutcome> TryFetchAsync(ArtFile file, string staged, CancellationToken cancel)
    {
        using var timeout = new CancellationTokenSource(RequestTimeout, clock);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel, timeout.Token);
        using var response = await http.GetAsync(new Uri(api, "art/files/" + file.StoredName), HttpCompletionOption.ResponseHeadersRead, limit.Token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return PicturesOutcome.Refused;
        if (response.StatusCode != HttpStatusCode.OK)
            return PicturesOutcome.Unreachable;
        string partial = staged + ".part";
        bool whole;
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        await using (var input = await response.Content.ReadAsStreamAsync(limit.Token))
        await using (var output = File.Create(partial))
        {
            var buffer = new byte[81920];
            long size = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, limit.Token)) > 0 && size + read <= file.Size)
            {
                size += read;
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), limit.Token);
            }
            whole = read == 0 && size == file.Size && Convert.ToHexStringLower(hash.GetHashAndReset()) == file.Sha256;
        }
        if (whole && !Accepts(file, partial))
            whole = false;
        if (!whole)
        {
            File.Delete(partial);
            return PicturesOutcome.Refused;
        }
        File.Move(partial, staged, overwrite: true);
        return PicturesOutcome.UpToDate;
    }

    // Copies a staged file over its place in the folder.
    private protected static void Copy(string folder, string staging, ArtFile file)
    {
        string target = Local(folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Delete(target);
        File.Copy(Path.Combine(staging, file.StoredName), target);
    }

    private protected static void RemoveStaging(string staging)
    {
        if (!Directory.Exists(staging))
            return;
        Prune(new DirectoryInfo(staging), []);
        Directory.Delete(staging);
    }

    // Leaves out `skip` and whatever is under it.
    internal static void Prune(DirectoryInfo folder, HashSet<string> listed, string? skip = null)
    {
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            if (skip is not null && string.Equals(entry.FullName, skip, StringComparison.OrdinalIgnoreCase))
                continue;
            bool link = entry.Attributes.HasFlag(FileAttributes.ReparsePoint);
            if (entry is DirectoryInfo sub && !link)
            {
                Prune(sub, listed, skip);
                if (!sub.EnumerateFileSystemInfos().Any())
                    sub.Delete();
            }
            else if (link || !listed.Contains(entry.FullName))
            {
                entry.Delete();
            }
        }
    }

    private protected static void RemoveLinksUnder(string path)
    {
        var folder = new DirectoryInfo(path);
        if (!folder.Exists)
            return;
        if (folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            folder.Delete();
            return;
        }
        foreach (var entry in folder.EnumerateFileSystemInfos())
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                entry.Delete();
            else if (entry is DirectoryInfo)
                RemoveLinksUnder(entry.FullName);
        }
    }

    private protected static string Local(string folder, ArtFile file) => Path.Combine(folder, file.Path.Replace('/', Path.DirectorySeparatorChar));

    // Same size and hash as listed.
    static bool Matches(string path, ArtFile file)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length != file.Size || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return false;
            using var stream = info.OpenRead();
            return Convert.ToHexStringLower(SHA256.HashData(stream)) == file.Sha256;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static bool IsNetworkError(Exception e, CancellationToken cancel) =>
        (e is HttpRequestException or IOException or OperationCanceledException) && !cancel.IsCancellationRequested;
}
