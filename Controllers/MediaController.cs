using System.IO.Compression;
using Microsoft.AspNetCore.Mvc;
using MediaLibrary.Models;
using MediaLibrary.Services;

namespace MediaLibrary.Controllers;

[Route("media")]
public sealed class MediaController : Controller
{
    private static readonly SemaphoreSlim ZipSlots = new(1, 1);
    private readonly MediaCatalog _catalog;
    private readonly MetadataStore _metadata;
    private readonly MediaPaths _paths;

    public MediaController(MediaCatalog catalog, MetadataStore metadata, MediaPaths paths)
    {
        _catalog = catalog;
        _metadata = metadata;
        _paths = paths;
    }

    [HttpGet("stream/{id}")]
    public IActionResult StreamFile(string id)
    {
        var item = _catalog.Find(id);
        if (item is null || !System.IO.File.Exists(item.FullPath)) return NotFound();
        return PhysicalFile(item.FullPath, item.MimeType, enableRangeProcessing: true);
    }

    [HttpGet("download/{id}")]
    public IActionResult Download(string id)
    {
        var item = _catalog.Find(id);
        if (item is null || !System.IO.File.Exists(item.FullPath)) return NotFound();
        return PhysicalFile(item.FullPath, "application/octet-stream",
            Path.GetFileName(item.FullPath), enableRangeProcessing: true);
    }

    [HttpGet("cover/{id}")]
    public IActionResult Cover(string id)
    {
        var fileName = _metadata.GetCover(id);
        if (string.IsNullOrEmpty(fileName) || Path.GetFileName(fileName) != fileName) return NotFound();
        var absolute = Path.Combine(_paths.DataRoot, "covers", fileName);
        if (!System.IO.File.Exists(absolute)) return NotFound();
        var type = Path.GetExtension(absolute).ToLowerInvariant() switch
        {
            ".png" => "image/png", ".webp" => "image/webp", ".jpg" or ".jpeg" => "image/jpeg",
            _ => null
        };
        return type is null ? NotFound() : PhysicalFile(absolute, type);
    }

    [HttpGet("zip")]
    public async Task<IActionResult> Zip([FromQuery] string scope = "album",
        [FromQuery] string? category = null, [FromQuery] string? artist = null,
        [FromQuery] string? album = null)
    {
        if (scope is not ("album" or "category" or "all")) return BadRequest();
        if (scope == "album" && (string.IsNullOrWhiteSpace(category) || string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(album)))
            return BadRequest();
        if (scope == "category" && string.IsNullOrWhiteSpace(category)) return BadRequest();

        var tracks = _catalog.Tracks.Where(t => scope switch
        {
            "all" => true,
            "category" => t.Category == category,
            _ => t.Category == category && t.Artist == artist && t.Album == album
        }).ToArray();
        if (tracks.Length == 0) return NotFound();
        return await WriteZip(tracks, scope switch
        {
            "all" => "complete-library.zip", "category" => "category.zip", _ => "album.zip"
        });
    }

    [HttpPost("zip-selected")]
    public async Task<IActionResult> ZipSelected([FromForm] List<string>? ids)
    {
        if (ids is null || ids.Count == 0) return BadRequest("لم يتم اختيار أي ملفات.");
        if (ids.Count > 500) return BadRequest("اختر 500 ملف أو أقل في الدفعة الواحدة.");
        var tracks = ids.Distinct(StringComparer.Ordinal)
            .Select(_catalog.Find).OfType<MediaTrack>().ToArray();
        if (tracks.Length == 0) return NotFound();
        return await WriteZip(tracks, "selected-files.zip");
    }

    private async Task<IActionResult> WriteZip(MediaTrack[] tracks, string zipName)
    {
        // One active ZIP at a time: avoids multiple concurrent 80 GB archive jobs.
        if (!await ZipSlots.WaitAsync(0)) return StatusCode(StatusCodes.Status429TooManyRequests,
            "هناك تحميل جماعي قيد التنفيذ. حاول لاحقًا.");
        try
        {
            Response.ContentType = "application/zip";
            Response.Headers.ContentDisposition = $"attachment; filename=\"{zipName}\"";
            Response.Headers.CacheControl = "no-store";
            Response.Headers["X-Accel-Buffering"] = "no";
            using (var archive = new ZipArchive(Response.Body, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var item in tracks.OrderBy(t => t.RelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    HttpContext.RequestAborted.ThrowIfCancellationRequested();
                    if (!System.IO.File.Exists(item.FullPath)) continue;
                    var entry = archive.CreateEntry(item.RelativePath, CompressionLevel.NoCompression);
                    await using var entryStream = entry.Open();
                    await using var fileStream = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read,
                        FileShare.Read, 1024 * 128, useAsync: true);
                    await fileStream.CopyToAsync(entryStream, HttpContext.RequestAborted);
                }
            }
            return new EmptyResult();
        }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested)
        {
            return new EmptyResult();
        }
        finally { ZipSlots.Release(); }
    }
}
