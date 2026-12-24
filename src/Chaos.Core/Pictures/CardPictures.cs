using Chaos.Game;
using Chaos.Titles;

namespace Chaos.Pictures;

public sealed class CardPictures(HttpClient http, Uri api, TimeProvider? clock = null) : PictureUpdater(http, api, clock)
{
    private protected override string ManifestPath => "art/manifest.json";

    private protected override ArtKind Kind => ArtKind.Cards;

    private protected override string Staging(string folder) => folder + ".partial";

    private protected override void RemoveLinks(string folder) => RemoveLinksUnder(folder);

    private protected override void Place(string folder, string staging, ArtManifest manifest, List<ArtFile> missing)
    {
        Directory.CreateDirectory(folder);
        foreach (var file in missing)
            Copy(folder, staging, file);
        var listed = manifest.Files.Select(file => Path.GetFullPath(Local(folder, file))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        listed.UnionWith(KeptFiles(folder));
        Prune(new DirectoryInfo(folder), listed, CoverPictures.Root(folder));
        RemoveStaging(staging);
    }

    private protected override PicturesOutcome Clear(string folder)
    {
        RemoveLinksUnder(folder);
        RemoveLinksUnder(Staging(folder));
        if (Directory.Exists(folder))
            Prune(new DirectoryInfo(folder), KeptFiles(folder), CoverPictures.Root(folder));
        RemoveStaging(Staging(folder));
        return PicturesOutcome.None;
    }

    static HashSet<string> KeptFiles(string folder) =>
        new([Path.GetFullPath(Path.Combine(folder, TitleNames.FileName)),
             .. CardTexts.Entries.Concat(CardSlots.Entries).Select(entry => Path.GetFullPath(Path.Combine(folder, entry)))],
            StringComparer.OrdinalIgnoreCase);
}
