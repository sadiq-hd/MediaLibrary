using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using MediaLibrary.Services;
using MediaLibrary.Models;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllersWithViews(options =>
    options.Filters.Add(new Microsoft.AspNetCore.Mvc.AutoValidateAntiforgeryTokenAttribute()));

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/admin/login";
        options.AccessDeniedPath = "/admin/login";
        options.Cookie.Name = "__MediaLibraryAdmin";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("admin-login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 8,
            Window = TimeSpan.FromMinutes(5),
            QueueLimit = 0,
            AutoReplenishment = true
        }));
});
builder.Services.Configure<FormOptions>(options =>
{
    // Bulk-import 80 GB with rsync/SFTP; browser uploads are for smaller additions.
    options.MultipartBodyLengthLimit = 2_000_000_000L;
});

static string AbsolutePath(string path, string contentRoot) =>
    Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(contentRoot, path));

var mediaRoot = AbsolutePath(Environment.GetEnvironmentVariable("MEDIA_ROOT")
    ?? builder.Configuration["Media:Root"] ?? "./media", builder.Environment.ContentRootPath);
var dataRoot = AbsolutePath(Environment.GetEnvironmentVariable("MEDIA_DATA_ROOT")
    ?? builder.Configuration["Media:DataRoot"] ?? "./data", builder.Environment.ContentRootPath);
var prefix = mediaRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
if (dataRoot == mediaRoot || dataRoot.StartsWith(prefix, StringComparison.Ordinal))
    throw new InvalidOperationException("Media data must be outside MEDIA_ROOT.");
Directory.CreateDirectory(mediaRoot);
Directory.CreateDirectory(dataRoot);
Directory.CreateDirectory(Path.Combine(dataRoot, "covers"));
Directory.CreateDirectory(Path.Combine(dataRoot, "keys"));
builder.Services.AddDataProtection().SetApplicationName("AsdaaMediaLibrary")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataRoot, "keys")));

builder.Services.AddSingleton(new MediaPaths(mediaRoot, dataRoot));
builder.Services.AddSingleton<MetadataStore>();
builder.Services.AddSingleton<MediaCatalog>();
builder.Services.AddHostedService<CatalogScanWorker>();

var app = builder.Build();
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/error");
app.UseForwardedHeaders(new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
    // Keep defaults: only loopback reverse proxies are trusted.
});
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next();
});
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

await app.Services.GetRequiredService<MediaCatalog>().RefreshAsync();
app.Run();
