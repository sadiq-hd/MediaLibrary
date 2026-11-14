using System.Text.Json;
using MediaLibrary.Models;

namespace MediaLibrary.Services;

public sealed class MetadataStore
{
    private readonly string _path;
    private readonly object _lock = new();
    private LibraryMetadata _state;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public MetadataStore(MediaPaths paths, ILogger<MetadataStore> logger)
    {
        _path = Path.Combine(paths.DataRoot, "metadata.json");
        try
        {
            _state = File.Exists(_path)
                ? JsonSerializer.Deserialize<LibraryMetadata>(File.ReadAllText(_path), JsonOptions) ?? new()
                : new();
            _state.Tracks ??= new();
            _state.Covers ??= new();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Metadata file could not be read. Rename or repair it before saving edits.");
            throw new InvalidOperationException("Could not read metadata.json. The file is not overwritten.", ex);
        }
    }

    public Dictionary<string, TrackMetadata> GetTrackSnapshot()
    {
        lock (_lock) return _state.Tracks.ToDictionary(k => k.Key, v => new TrackMetadata
        {
            Title = v.Value.Title,
            Category = v.Value.Category,
            Artist = v.Value.Artist,
            Album = v.Value.Album,
            Hidden = v.Value.Hidden
        });
    }

    public void SetTrack(string id, TrackMetadata data)
    {
        lock (_lock)
        {
            _state.Tracks[id] = data;
            Save();
        }
    }

    public string? GetCover(string albumId)
    {
        lock (_lock) return _state.Covers.TryGetValue(albumId, out var name) ? name : null;
    }

    public void SetCover(string albumId, string fileName)
    {
        lock (_lock)
        {
            _state.Covers[albumId] = fileName;
            Save();
        }
    }

    private void Save()
    {
        var temp = _path + ".new";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state, JsonOptions));
        File.Move(temp, _path, overwrite: true);
    }
}
