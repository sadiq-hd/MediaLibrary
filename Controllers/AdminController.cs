using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MediaLibrary.Models;
using MediaLibrary.Services;

namespace MediaLibrary.Controllers;

[Route("admin")]
public sealed class AdminController : Controller
{
    private readonly MediaCatalog _catalog;
    private readonly MetadataStore _metadata;
    private readonly MediaPaths _paths;
    private readonly ILogger<AdminController> _log;

    public AdminController(MediaCatalog catalog, MetadataStore metadata, MediaPaths paths,
        ILogger<AdminController> log)
    {
        _catalog = catalog;
        _metadata = metadata;
        _paths = paths;
        _log = log;
    }

    [AllowAnonymous]
    [HttpGet("login")]
    public IActionResult Login()
    {
        if (User.Identity?.IsAuthenticated == true) return RedirectToAction(nameof(Index));
        ViewBag.Configured = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("MEDIA_ADMIN_PASSWORD"));
        return View();
    }

    [AllowAnonymous]
    [EnableRateLimiting("admin-login")]
    [HttpPost("login")]
    public async Task<IActionResult> LoginPost([FromForm] string password)
    {
        var actual = Environment.GetEnvironmentVariable("MEDIA_ADMIN_PASSWORD");
        if (string.IsNullOrWhiteSpace(actual) || !SameSecret(actual, password ?? ""))
        {
            ViewBag.Configured = !string.IsNullOrWhiteSpace(actual);
            ModelState.AddModelError("", "كلمة المرور غير صحيحة أو لم يتم إعداد حساب الإدارة.");
            return View("Login");
        }
        var claims = new[] { new Claim(ClaimTypes.Name, "admin"), new Claim(ClaimTypes.Role, "Administrator") };
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
        return RedirectToAction(nameof(Index));
    }

    private static bool SameSecret(string expected, string supplied)
    {
        var a = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var b = SHA256.HashData(Encoding.UTF8.GetBytes(supplied));
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync();
        return RedirectToAction("Index", "Home");
    }

    [Authorize]
    [HttpGet("")]
    public IActionResult Index([FromQuery] string? q)
    {
        q = (q ?? "").Trim();
        if (q.Length > 120) q = q[..120];
        var all = _catalog.AllTracks;
        var matches = string.IsNullOrWhiteSpace(q) ? all : all.Where(t =>
            t.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
            t.RelativePath.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        return View(new AdminPageVm(matches.Take(100).ToArray(), all.Count, q, _catalog.LastScanUtc));
    }

    [Authorize]
    [HttpPost("scan")]
    public async Task<IActionResult> Scan()
    {
        await _catalog.RefreshAsync(HttpContext.RequestAborted);
        TempData["Notice"] = "تم تحديث فهرس المكتبة بنجاح.";
        return RedirectToAction(nameof(Index));
    }

    [Authorize]
    [HttpGet("edit/{id}")]
    public IActionResult Edit(string id)
    {
        var item = _catalog.FindAdmin(id);
        return item is null ? NotFound() : View(item);
    }

    [Authorize]
    [HttpPost("edit/{id}")]
    public async Task<IActionResult> EditPost(string id, [FromForm] string? title,
        [FromForm] string? category, [FromForm] string? artist,
        [FromForm] string? album, [FromForm] bool hidden = false)
    {
        if (_catalog.FindAdmin(id) is null) return NotFound();
        if (new[] { title, category, artist, album }.Any(s => (s?.Length ?? 0) > 150))
            return BadRequest("القيمة أطول من الحد المسموح.");
        _metadata.SetTrack(id, new TrackMetadata
        {
            Title = title?.Trim(), Category = category?.Trim(),
            Artist = artist?.Trim(), Album = album?.Trim(), Hidden = hidden
        });
        await _catalog.RefreshAsync(HttpContext.RequestAborted);
        TempData["Notice"] = "تم حفظ التعديلات. الملفات الأصلية لم تتغير.";
        return RedirectToAction(nameof(Index));
    }

    [Authorize]
    [HttpPost("upload")]
    [RequestSizeLimit(2_000_000_000L)]
    [RequestFormLimits(MultipartBodyLengthLimit = 2_000_000_000L)]
    public async Task<IActionResult> Upload([FromForm] string? folder, [FromForm] List<IFormFile>? files)
    {
        if (files is null || files.Count == 0) return BadRequest("اختر ملفًا واحدًا على الأقل.");
        if (files.Count > 30) return BadRequest("يمكن رفع 30 ملفًا في كل دفعة.");
        string directory;
        try { directory = UploadPathGuard.SafeDirectory(_paths.MediaRoot, folder); }
        catch (ArgumentException ex) { return BadRequest(ex.Message); }
        Directory.CreateDirectory(directory);
        var added = 0;
        foreach (var file in files)
        {
            if (file.Length == 0) continue;
            string name;
            try { name = UploadPathGuard.SafeName(file.FileName); }
            catch (ArgumentException) { continue; }
            if (!MediaCatalog.AllowedExtension(Path.GetExtension(name))) continue;
            var candidate = Path.Combine(directory, name);
            var baseName = Path.GetFileNameWithoutExtension(name);
            var ext = Path.GetExtension(name);
            var n = 1;
            while (System.IO.File.Exists(candidate)) candidate = Path.Combine(directory, $"{baseName} ({n++}){ext}");
            var created = false;
            try
            {
                await using var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 1024 * 128, useAsync: true);
                created = true;
                await file.CopyToAsync(output, HttpContext.RequestAborted);
                added++;
            }
            catch
            {
                if (created && System.IO.File.Exists(candidate)) System.IO.File.Delete(candidate);
                throw;
            }
        }
        await _catalog.RefreshAsync(HttpContext.RequestAborted);
        TempData["Notice"] = $"تمت إضافة {added} ملف. الملفات القديمة لم تتغير.";
        return RedirectToAction(nameof(Index));
    }

    [Authorize]
    [HttpPost("cover")]
    [RequestSizeLimit(6_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 6_000_000)]
    public async Task<IActionResult> Cover([FromForm] string category, [FromForm] string artist,
        [FromForm] string album, [FromForm] IFormFile cover)
    {
        if (new[] { category, artist, album }.Any(string.IsNullOrWhiteSpace) || cover is null ||
            cover.Length == 0 || cover.Length > 5_000_000) return BadRequest();
        if (!_catalog.Albums.Any(a => a.Category == category && a.Artist == artist && a.Name == album))
            return NotFound("الإصدار غير موجود.");
        var extension = Path.GetExtension(cover.FileName).ToLowerInvariant();
        if (extension is not (".jpg" or ".jpeg" or ".png" or ".webp")) return BadRequest("صيغة الصورة غير مدعومة.");
        await using var input = cover.OpenReadStream();
        var header = new byte[12];
        var bytes = await input.ReadAsync(header.AsMemory(0, header.Length));
        var valid = extension switch
        {
            ".jpg" or ".jpeg" => bytes >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".png" => bytes >= 8 && header.AsSpan(0, 8).SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}),
            ".webp" => bytes >= 12 && Encoding.ASCII.GetString(header, 0, 4) == "RIFF" && Encoding.ASCII.GetString(header, 8, 4) == "WEBP",
            _ => false
        };
        if (!valid) return BadRequest("محتوى الصورة لا يتطابق مع صيغتها.");
        var albumId = MediaCatalog.MakeId($"{category}\n{artist}\n{album}");
        var name = $"{albumId}-{Guid.NewGuid():N}{extension}";
        var outputPath = Path.Combine(_paths.DataRoot, "covers", name);
        await using (var output = System.IO.File.Create(outputPath))
        await using (var fullInput = cover.OpenReadStream())
            await fullInput.CopyToAsync(output, HttpContext.RequestAborted);
        _metadata.SetCover(albumId, name);
        TempData["Notice"] = "تم تحديث صورة الإصدار.";
        return RedirectToAction(nameof(Index));
    }
}
