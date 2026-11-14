namespace MediaLibrary.Models;

public sealed record MediaPaths(string MediaRoot, string DataRoot);

public sealed record MediaTrack(
    string Id, string RelativePath, string FullPath, string Title,
    string Category, string Artist, string Album, string Kind,
    string MimeType, long Size, DateTime ModifiedUtc, bool Hidden)
{
    public string AlbumKey => MediaLibrary.Services.MediaCatalog.MakeId($"{Category}\n{Artist}\n{Album}");
    public string DisplaySize => Size >= 1_073_741_824 ? $"{Size / 1_073_741_824d:0.##} GB" :
        Size >= 1_048_576 ? $"{Size / 1_048_576d:0.#} MB" : $"{Size / 1024d:0} KB";
}

public sealed record CategoryInfo(string Name, int Count, int AlbumCount);
public sealed record ArtistInfo(string Category, string Name, int Count, int AlbumCount);
public sealed record AlbumInfo(string Category, string Artist, string Name, int Count, DateTime ModifiedUtc)
{
    public string CoverId => MediaLibrary.Services.MediaCatalog.MakeId($"{Category}\n{Artist}\n{Name}");
}

public sealed class TrackMetadata
{
    public string? Title { get; set; }
    public string? Category { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public bool Hidden { get; set; }
}
public sealed class LibraryMetadata
{
    public Dictionary<string, TrackMetadata> Tracks { get; set; } = new();
    public Dictionary<string, string> Covers { get; set; } = new();
}

public sealed record HomePageVm(IReadOnlyList<CategoryInfo> Categories,
    IReadOnlyList<AlbumInfo> Albums, IReadOnlyList<MediaTrack> Recent,
    int Total, int ArtistCount);
public sealed record CategoryPageVm(string Name, IReadOnlyList<ArtistInfo> Artists,
    IReadOnlyList<AlbumInfo> Albums, int Count);
public sealed record ArtistPageVm(string Category, string Name,
    IReadOnlyList<AlbumInfo> Albums, int Count);
public sealed record AlbumPageVm(string Category, string Artist, string Name,
    IReadOnlyList<MediaTrack> Tracks, string CoverId);
public sealed record SearchPageVm(string Query, IReadOnlyList<MediaTrack> Tracks,
    int Page, int TotalPages, int Total);
public sealed record AdminPageVm(IReadOnlyList<MediaTrack> Tracks, int Total, string Query,
    DateTime LastScanUtc);
