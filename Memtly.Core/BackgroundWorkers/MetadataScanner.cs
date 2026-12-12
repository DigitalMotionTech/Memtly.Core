using System.Reflection;
using Memtly.Core.Constants;
using Memtly.Core.EntityFramework;
using Memtly.Core.Enums;
using Memtly.Core.Helpers;
using Memtly.Core.Helpers.Database;
using Memtly.Core.Models.Database;
using Microsoft.EntityFrameworkCore;

namespace Memtly.Core.BackgroundWorkers
{
    public sealed class MetadataScanner : BackgroundService
    {
        public static DateTime? NextExecutionTime = null;

        private readonly IServiceScopeFactory _scopeFactory;
        private readonly IFileHelper _fileHelper;
        private readonly IImageHelper _imageHelper;
        private readonly IAuditHelper _auditHelper;
        private readonly ILogger<MetadataScanner> _logger;

        private bool _running = false;

        public MetadataScanner(
            IServiceScopeFactory scopeFactory,
            IFileHelper fileHelper,
            IImageHelper imageHelper,
            IAuditHelper auditHelper,
            ILogger<MetadataScanner> logger)
        {
            _scopeFactory = scopeFactory;
            _fileHelper = fileHelper;
            _imageHelper = imageHelper;
            _auditHelper = auditHelper;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var now = DateTime.Now;
                if (NextExecutionTime != null && now >= NextExecutionTime)
                {
                    NextExecutionTime = null;
                    if (!_running)
                    {
                        _running = true;
                        try
                        {
                            var rootDirectory = Path.GetDirectoryName(Assembly.GetEntryAssembly()!.Location)!;
                            var uploadsDirectory = Path.Combine(rootDirectory, Directories.Public.Uploads);
                            await ScanMetadataAsync(uploadsDirectory, stoppingToken);
                        }
                        finally
                        {
                            _running = false;
                        }
                    }
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
            }
        }

        public async Task<(int Scanned, int Updated)> ScanMetadataAsync(string uploadsDirectory, CancellationToken stoppingToken = default)
        {
            var scannedCount = 0;
            var updatedCount = 0;

            try
            {
                if (!_fileHelper.DirectoryExists(uploadsDirectory))
                {
                    return (0, 0);
                }

                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<IDatabaseHelper>();
                var dbContext = scope.ServiceProvider.GetService<CoreDbContext>();

                var items = await db.GetGalleryItems(new GalleryItemSearch
                {
                    ItemState = new GalleryItemStateFilter
                    {
                        Approved = ItemOwner.All,
                        Pending = ItemOwner.All
                    }
                });

                var galleryIdentifierCache = new Dictionary<int, string?>();

                foreach (var item in items)
                {
                    if (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }

                    try
                    {
                        if (!galleryIdentifierCache.TryGetValue(item.GalleryId, out var galleryIdentifier))
                        {
                            galleryIdentifier = (await db.GetGalleryIdentifier(item.GalleryId))?.Identifier;
                            if (string.IsNullOrWhiteSpace(galleryIdentifier) && dbContext != null)
                            {
                                galleryIdentifier = await dbContext.Galleries
                                    .AsNoTracking()
                                    .Where(g => g.Id == item.GalleryId)
                                    .Select(g => g.Identifier)
                                    .FirstOrDefaultAsync(stoppingToken);
                            }

                            galleryIdentifierCache[item.GalleryId] = galleryIdentifier;
                        }

                        if (string.IsNullOrWhiteSpace(galleryIdentifier))
                        {
                            continue;
                        }

                        var galleryPath = Path.Combine(uploadsDirectory, galleryIdentifier);
                        var filePath = item.State == GalleryItemState.Pending
                            ? Path.Combine(galleryPath, "Pending", item.Title)
                            : Path.Combine(galleryPath, item.Title);

                        if (!_fileHelper.FileExists(filePath) && item.State == GalleryItemState.Pending)
                        {
                            var fallbackApprovedPath = Path.Combine(galleryPath, item.Title);
                            if (_fileHelper.FileExists(fallbackApprovedPath))
                            {
                                filePath = fallbackApprovedPath;
                            }
                        }

                        if (!_fileHelper.FileExists(filePath))
                        {
                            continue;
                        }

                        scannedCount++;
                        var updated = false;

                        var metadataDate = await _imageHelper.GetCreationDateTaken(filePath);
                        if (metadataDate != null)
                        {
                            if (item.DateTaken == null || item.DateTaken.Value.UtcTicks != metadataDate.Value.UtcTicks)
                            {
                                item.DateTaken = metadataDate;
                                updated = true;
                            }
                        }
                        else if (item.DateTaken == null)
                        {
                            var fallbackDate = await _fileHelper.GetCreationDatetime(filePath);
                            item.DateTaken = new DateTimeOffset(DateTime.SpecifyKind(fallbackDate, DateTimeKind.Utc));
                            updated = true;
                        }

                        if (item.MediaType == MediaType.Unknown)
                        {
                            item.MediaType = _imageHelper.GetMediaType(filePath);
                            updated = true;
                        }

                        if (item.FileSize == 0)
                        {
                            item.FileSize = _fileHelper.FileSize(filePath);
                            updated = true;
                        }

                        if (updated)
                        {
                            await db.EditGalleryItem(item);
                            updatedCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, $"MetadataScanner - Failed to rescan metadata for item '{item.Title}' (ID {item.Id})");
                    }
                }

                await _auditHelper.LogAction($"Metadata scanner checked {scannedCount} items and updated {updatedCount} items", AuditSeverity.Information);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"MetadataScanner - Failed to scan media metadata - {ex?.Message}");
            }

            return (scannedCount, updatedCount);
        }
    }
}
