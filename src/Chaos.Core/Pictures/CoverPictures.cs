namespace Chaos.Pictures;

/// <summary>The pack covers: the list the game reads and the pictures it names.</summary>
public sealed class CoverPictures(HttpClient http, Uri api, TimeProvider? clock = null, CoverStock? stock = null)
    : PictureUpdater(http, api, clock)
{
    private protected override string ManifestPath => "art/covers.json";

    private protected override ArtKind Kind => ArtKind.Covers;

    private protected override string Staging(string folder) => folder + ".covers.partial";

    // The whole tree the covers live in, which card updates leave alone.
    internal static string Root(string folder) => Path.GetFullPath(Path.Combine(folder, "data", "y"));

    public static string Result(string folder) => Path.GetFullPath(Path.Combine(folder, "data", "y", "online", "result"));

    // Whether the six banner files are in place, from the set this Play applied.
    public bool BannerInPlace(string folder) => BannerCheck.InPlace(Result(folder), Applied);

    static string ListPath(string folder) => Path.Combine(Result(folder), "selectpack.txt");

    // A list or a banner that doesn't suit the game is refused like a corrupt one.
    private protected override bool Accepts(ArtFile file, string path) =>
        file.Path == ArtManifest.CoverList ? CoverList.Accepts(File.ReadAllBytes(path), stock ?? CoverList.Stock)
        : !Banner.IsBanner(file.Path) || Banner.HasHeader(File.ReadAllBytes(path));

    private protected override void RemoveLinks(string folder)
    {
        string path = folder;
        foreach (var step in new[] { "", "data", "y", "online", "result" })
        {
            path = Path.Combine(path, step);
            var info = new DirectoryInfo(path);
            if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                info.Delete();
                return;
            }
        }
        RemoveLinksUnder(path);
    }

    private protected override void Place(string folder, string staging, ArtManifest manifest, List<ArtFile> missing)
    {
        // The list last: it is what makes the game use the pictures.
        foreach (var file in missing.Where(file => file.Path != ArtManifest.CoverList))
            Swap(folder, staging, file);
        foreach (var file in missing.Where(file => file.Path == ArtManifest.CoverList))
            Replace(folder, staging, file);
        var listed = manifest.Files.Select(file => Path.GetFullPath(Local(folder, file))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Prune(new DirectoryInfo(Result(folder)), listed);
        RemoveStaging(staging);
    }

    // A picture the list already names is swapped in whole, never deleted before its copy is made.
    static void Swap(string folder, string staging, ArtFile file)
    {
        string target = Local(folder, file);
        if (!File.Exists(target))
        {
            Copy(folder, staging, file);
            return;
        }
        string partial = target + ".new";
        try
        {
            File.Copy(Path.Combine(staging, file.StoredName), partial, overwrite: true);
            File.Move(partial, target, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LauncherFiles.TryDelete(partial);
            throw;
        }
    }

    // Swaps the list in whole, never through a missing or short one.
    static void Replace(string folder, string staging, ArtFile file)
    {
        string target = Local(folder, file);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Delete(target + ".new");
        LauncherFiles.Replace(target, File.ReadAllBytes(Path.Combine(staging, file.StoredName)));
    }

    private protected override PicturesOutcome Clear(string folder)
    {
        RemoveLinks(folder);
        RemoveLinksUnder(Staging(folder));
        string result = Result(folder);
        if (Directory.Exists(result))
        {
            // The list first, so a stop partway leaves none rather than one for missing pictures.
            if (File.Exists(ListPath(folder)))
                File.Delete(ListPath(folder));
            Prune(new DirectoryInfo(result), []);
            foreach (var path in new[] { result, Path.GetDirectoryName(result)!, Root(folder) })
            {
                var info = new DirectoryInfo(path);
                if (!info.Exists || info.EnumerateFileSystemInfos().Any())
                    break;
                info.Delete();
            }
        }
        RemoveStaging(Staging(folder));
        return PicturesOutcome.None;
    }
}
