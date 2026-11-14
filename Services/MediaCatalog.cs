using System.Security.Cryptography;
using System.Text;
using MediaLibrary.Models;

namespace MediaLibrary.Services;

public sealed class MediaCatalog
{
    private readonly MediaPaths _paths;
    private readonly MetadataStore _metadata;
    private readonly ILogger<MediaCatalog> _log;
    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private CatalogSnapshot _snapshot = CatalogSnapshot.Empty;
    public DateTime LastScanUtc { get; private set; }

    private static readonly Dictionary<string, (string Kind, string Mime)> Types =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".mp3"] = ("audio", "audio/mpeg"),
            [".m4a"] = ("audio", "audio/mp4"),
            [".aac"] = ("audio", "audio/aac"),
            [".ogg"] = ("audio", "audio/ogg"),
            [".wav"] = ("audio", "audio/wav"),
            [".flac"] = ("audio", "audio/flac"),
            [".mp4"] = ("video", "video/mp4"),
            [".webm"] = ("video", "video/webm")
        };

    private sealed record CatalogSnapshot(
        IReadOnlyList<MediaTrack> All,
        IReadOnlyList<MediaTrack> Public,
        IReadOnlyDictionary<string, MediaTrack> ById,
        IReadOnlyList<CategoryInfo> Categories,
        IReadOnlyList<ArtistInfo> Artists,
        IReadOnlyList<AlbumInfo> Albums)
    {
        public static CatalogSnapshot Empty => new([], [],
            new Dictionary<string, MediaTrack>(), [], [], []);
    }

    public MediaCatalog(MediaPaths paths, MetadataStore metadata, ILogger<MediaCatalog> log)
    {
        _paths = paths;
        _metadata = metadata;
        _log = log;
    }

    public IReadOnlyList<MediaTrack> Tracks => Volatile.Read(ref _snapshot).Public;
    public IReadOnlyList<MediaTrack> AllTracks => Volatile.Read(ref _snapshot).All;
    public IReadOnlyList<CategoryInfo> Categories => Volatile.Read(ref _snapshot).Categories;
    public IReadOnlyList<ArtistInfo> Artists => Volatile.Read(ref _snapshot).Artists;
    public IReadOnlyList<AlbumInfo> Albums => Volatile.Read(ref _snapshot).Albums;
    public MediaTrack? Find(string id) => Volatile.Read(ref _snapshot).ById.GetValueOrDefault(id) is { Hidden: false } t ? t : null;
    public MediaTrack? FindAdmin(string id) => Volatile.Read(ref _snapshot).ById.GetValueOrDefault(id);
    public static bool AllowedExtension(string extension) => Types.ContainsKey(extension);

    public static string MakeId(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()[..24];

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        await _scanLock.WaitAsync(cancellationToken);
        try
        {
            var result = await Task.Run(() => BuildSnapshot(cancellationToken), cancellationToken);
            Volatile.Write(ref _snapshot, result);
            LastScanUtc = DateTime.UtcNow;
            _log.LogInformation("Library indexed: {Count} visible / {Total} files", result.Public.Count, result.All.Count);
        }
        finally { _scanLock.Release(); }
    }

    private CatalogSnapshot BuildSnapshot(CancellationToken ct)
    {
        var overrides = _metadata.GetTrackSnapshot();
        var all = new List<MediaTrack>();
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };
        foreach (var file in Directory.EnumerateFiles(_paths.MediaRoot, "*", enumeration))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var ext = Path.GetExtension(file);
                if (!Types.TryGetValue(ext, out var type)) continue;
                var relative = Path.GetRelativePath(_paths.MediaRoot, file).Replace('\\', '/');
                var parts = relative.Split('/');
                var category = parts.Length >= 2 ? parts[0] : "غير مصنفة";
                var artist = parts.Length >= 3 ? parts[1] : "متنوع";
                var album = parts.Length >= 4
                    ? string.Join(" / ", parts.Skip(2).Take(parts.Length - 3))
                    : "ملفات منفردة";
                var id = MakeId(relative);
                overrides.TryGetValue(id, out var edit);
                var info = new FileInfo(file);
                var title = Path.GetFileNameWithoutExtension(file);
                all.Add(new MediaTrack(id, relative, file,
                    NonEmpty(edit?.Title, title), NonEmpty(edit?.Category, category),
                    NonEmpty(edit?.Artist, artist), NonEmpty(edit?.Album, album),
                    type.Kind, type.Mime, info.Length, info.LastWriteTimeUtc, edit?.Hidden ?? false));
            }
            catch (IOException ex) { _log.LogWarning(ex, "Skipped unreadable media file {File}", file); }
            catch (UnauthorizedAccessException ex) { _log.LogWarning(ex, "Skipped inaccessible file {File}", file); }
        }
        var ordered = all.OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var shown = ordered.Where(t => !t.Hidden).ToArray();
        var categories = shown.GroupBy(t => t.Category)
            .Select(g => new CategoryInfo(g.Key, g.Count(),
                g.Select(t => t.AlbumKey).Distinct().Count()))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var artists = shown.GroupBy(t => new { t.Category, t.Artist })
            .Select(g => new ArtistInfo(g.Key.Category, g.Key.Artist, g.Count(),
                g.Select(t => t.AlbumKey).Distinct().Count()))
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var albums = shown.GroupBy(t => new { t.Category, t.Artist, t.Album })
            .Select(g => new AlbumInfo(g.Key.Category, g.Key.Artist, g.Key.Album, g.Count(),
                g.Max(t => t.ModifiedUtc)))
            .OrderByDescending(a => a.ModifiedUtc).ToArray();
        return new CatalogSnapshot(ordered, shown,
            ordered.ToDictionary(t => t.Id), categories, artists, albums);
    }

    private static string NonEmpty(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
}
