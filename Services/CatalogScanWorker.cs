namespace MediaLibrary.Services;

public sealed class CatalogScanWorker : BackgroundService
{
    private readonly MediaCatalog _catalog;
    private readonly ILogger<CatalogScanWorker> _log;
    private readonly TimeSpan _interval;

    public CatalogScanWorker(MediaCatalog catalog, IConfiguration config, ILogger<CatalogScanWorker> log)
    {
        _catalog = catalog;
        _log = log;
        _interval = TimeSpan.FromMinutes(Math.Clamp(config.GetValue("Media:ScanMinutes", 15), 1, 1440));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await _catalog.RefreshAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { _log.LogError(ex, "Background library scan failed"); }
        }
    }
}
