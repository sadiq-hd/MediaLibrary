using Microsoft.AspNetCore.Mvc;
using MediaLibrary.Models;
using MediaLibrary.Services;

namespace MediaLibrary.Controllers;

public sealed class HomeController : Controller
{
    private readonly MediaCatalog _catalog;
    public HomeController(MediaCatalog catalog) => _catalog = catalog;

    [HttpGet("/")]
    public IActionResult Index()
    {
        var tracks = _catalog.Tracks;
        return View(new HomePageVm(_catalog.Categories,
            _catalog.Albums.Take(16).ToArray(),
            tracks.OrderByDescending(t => t.ModifiedUtc).Take(14).ToArray(),
            tracks.Count, _catalog.Artists.Count));
    }

    [HttpGet("/category")]
    public IActionResult Category([FromQuery] string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !_catalog.Categories.Any(c => c.Name == name)) return NotFound();
        return View(new CategoryPageVm(name,
            _catalog.Artists.Where(a => a.Category == name).ToArray(),
            _catalog.Albums.Where(a => a.Category == name).ToArray(),
            _catalog.Tracks.Count(t => t.Category == name)));
    }

    [HttpGet("/artist")]
    public IActionResult Artist([FromQuery] string category, [FromQuery] string name)
    {
        if (!_catalog.Artists.Any(a => a.Category == category && a.Name == name)) return NotFound();
        return View(new ArtistPageVm(category, name,
            _catalog.Albums.Where(a => a.Category == category && a.Artist == name).ToArray(),
            _catalog.Tracks.Count(t => t.Category == category && t.Artist == name)));
    }

    [HttpGet("/album")]
    public IActionResult Album([FromQuery] string category, [FromQuery] string artist, [FromQuery] string name)
    {
        var tracks = _catalog.Tracks.Where(t => t.Category == category && t.Artist == artist && t.Album == name)
            .OrderBy(t => t.RelativePath, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (tracks.Length == 0) return NotFound();
        return View(new AlbumPageVm(category, artist, name, tracks, tracks[0].AlbumKey));
    }

    [HttpGet("/search")]
    public IActionResult Search([FromQuery] string? q, [FromQuery] int page = 1)
    {
        var query = (q ?? "").Trim();
        if (query.Length > 120) query = query[..120];
        var results = string.IsNullOrWhiteSpace(query) ? Array.Empty<MediaTrack>() :
            _catalog.Tracks.Where(t =>
                t.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                t.Artist.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                t.Album.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                t.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        var totalPages = Math.Max(1, (int)Math.Ceiling(results.Length / 30d));
        page = Math.Clamp(page, 1, totalPages);
        return View(new SearchPageVm(query, results.Skip((page - 1) * 30).Take(30).ToArray(),
            page, totalPages, results.Length));
    }

    [HttpGet("/error")]
    public IActionResult Error() => View();
}
