using Memtly.Core.BackgroundWorkers;
using Memtly.Core.EntityFramework;
using Memtly.Core.EntityFramework.Models;
using Memtly.Core.Enums;
using Memtly.Core.Helpers;
using Memtly.Core.Helpers.Database;
using Memtly.Core.Models.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Memtly.Core.UnitTests.Tests.Helpers
{
    public class MetadataScannerTests
    {
        private SqliteConnection _connection = null!;
        private CoreDbContext _dbContext = null!;
        private EFDatabaseHelper _databaseHelper = null!;
        private IServiceScopeFactory _scopeFactory = null!;
        private IFileHelper _fileHelper = null!;
        private IImageHelper _imageHelper = null!;
        private IAuditHelper _auditHelper = null!;
        private MetadataScanner _sut = null!;

        [SetUp]
        public async Task SetUp()
        {
            _connection = new SqliteConnection("DataSource=:memory:");
            await _connection.OpenAsync();

            var options = new DbContextOptionsBuilder<CoreDbContext>()
                .UseSqlite(_connection)
                .Options;

            _dbContext = new CoreDbContext(options);
            await _dbContext.Database.EnsureCreatedAsync();

            _databaseHelper = new EFDatabaseHelper(_dbContext, Substitute.For<ILogger<EFDatabaseHelper>>());

            var serviceProvider = Substitute.For<IServiceProvider>();
            serviceProvider.GetService(typeof(IDatabaseHelper)).Returns(_databaseHelper);
            serviceProvider.GetService(typeof(CoreDbContext)).Returns(_dbContext);

            var serviceScope = Substitute.For<IServiceScope>();
            serviceScope.ServiceProvider.Returns(serviceProvider);

            _scopeFactory = Substitute.For<IServiceScopeFactory>();
            _scopeFactory.CreateScope().Returns(serviceScope);

            _fileHelper = Substitute.For<IFileHelper>();
            _imageHelper = Substitute.For<IImageHelper>();
            _auditHelper = Substitute.For<IAuditHelper>();

            _sut = new MetadataScanner(
                _scopeFactory,
                _fileHelper,
                _imageHelper,
                _auditHelper,
                Substitute.For<ILogger<MetadataScanner>>());
        }

        [TearDown]
        public async Task TearDown()
        {
            await _dbContext.DisposeAsync();
            await _connection.DisposeAsync();
        }

        [Test]
        public async Task ScanMetadataAsync_BackfillsNullAndUpdatesExistingVideoAndTimezoneMetadataWithoutClobberingNoMetadataFallbacks()
        {
            const string uploadsDir = "/fake/uploads";
            _fileHelper.DirectoryExists(uploadsDir).Returns(true);

            _dbContext.Galleries.Add(new Gallery
            {
                Id = 1,
                Identifier = "summer2026",
                Name = "Summer 2026",
                Type = GalleryType.Basic,
                CreatedAt = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)
            });

            var uploadFallbackDate = new DateTimeOffset(2026, 6, 20, 12, 0, 0, TimeSpan.Zero);
            var trueVideoDate = new DateTimeOffset(2026, 6, 5, 18, 30, 0, TimeSpan.FromHours(-5));
            var oldNaiveExifDate = new DateTimeOffset(2026, 6, 6, 14, 0, 0, TimeSpan.Zero);
            var trueOffsetExifDate = new DateTimeOffset(2026, 6, 6, 14, 0, 0, TimeSpan.FromHours(-4));
            var pendingVideoMetadataDate = new DateTimeOffset(2026, 6, 7, 9, 15, 0, TimeSpan.Zero);
            var preservedNoMetadataUploadDate = new DateTimeOffset(2025, 12, 25, 10, 0, 0, TimeSpan.Zero);
            var nullItemFallbackDiskDate = new DateTimeOffset(2026, 6, 8, 11, 0, 0, TimeSpan.Zero);
            var alreadyAccurateDate = new DateTimeOffset(2026, 6, 9, 16, 45, 0, TimeSpan.Zero);

            _dbContext.GalleryItems.AddRange(
                // 1. Existing video previously saved with filesystem upload date -> should update to QuickTime metadata date
                new GalleryItem
                {
                    Id = 1,
                    GalleryId = 1,
                    Title = "existing_video.mov",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Video,
                    Orientation = ImageOrientation.Landscape,
                    FileSize = 1024,
                    DateTaken = uploadFallbackDate,
                    CreatedAt = uploadFallbackDate
                },
                // 2. Existing photo previously saved without EXIF timezone offset -> should update to true offset date
                new GalleryItem
                {
                    Id = 2,
                    GalleryId = 1,
                    Title = "timezone_photo.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Landscape,
                    FileSize = 2048,
                    DateTaken = oldNaiveExifDate,
                    CreatedAt = uploadFallbackDate
                },
                // 3. Existing Pending item with null DateTaken -> should backfill from Pending/ subfolder metadata
                new GalleryItem
                {
                    Id = 3,
                    GalleryId = 1,
                    Title = "pending_clip.mp4",
                    State = GalleryItemState.Pending,
                    Type = MediaType.Video,
                    Orientation = ImageOrientation.Portrait,
                    FileSize = 4096,
                    DateTaken = null,
                    CreatedAt = uploadFallbackDate
                },
                // 4. Existing stripped PNG with NO embedded metadata that already has an original DateTaken -> should preserve existing DateTaken
                new GalleryItem
                {
                    Id = 4,
                    GalleryId = 1,
                    Title = "stripped.png",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Square,
                    FileSize = 512,
                    DateTaken = preservedNoMetadataUploadDate,
                    CreatedAt = preservedNoMetadataUploadDate
                },
                // 5. Item with null DateTaken and NO embedded metadata -> should backfill from filesystem creation date
                new GalleryItem
                {
                    Id = 5,
                    GalleryId = 1,
                    Title = "null_no_exif.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Landscape,
                    FileSize = 768,
                    DateTaken = null,
                    CreatedAt = uploadFallbackDate
                },
                // 6. Item whose DateTaken already matches metadata -> should NOT count as updated
                new GalleryItem
                {
                    Id = 6,
                    GalleryId = 1,
                    Title = "already_accurate.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Landscape,
                    FileSize = 1500,
                    DateTaken = alreadyAccurateDate,
                    CreatedAt = uploadFallbackDate
                }
            );
            await _dbContext.SaveChangesAsync();

            var videoPath = Path.Combine(uploadsDir, "summer2026", "existing_video.mov");
            var photoPath = Path.Combine(uploadsDir, "summer2026", "timezone_photo.jpg");
            var pendingPath = Path.Combine(uploadsDir, "summer2026", "Pending", "pending_clip.mp4");
            var strippedPath = Path.Combine(uploadsDir, "summer2026", "stripped.png");
            var nullNoExifPath = Path.Combine(uploadsDir, "summer2026", "null_no_exif.jpg");
            var accuratePath = Path.Combine(uploadsDir, "summer2026", "already_accurate.jpg");

            foreach (var p in new[] { videoPath, photoPath, pendingPath, strippedPath, nullNoExifPath, accuratePath })
            {
                _fileHelper.FileExists(p).Returns(true);
            }

            _imageHelper.GetCreationDateTaken(videoPath).Returns(trueVideoDate);
            _imageHelper.GetCreationDateTaken(photoPath).Returns(trueOffsetExifDate);
            _imageHelper.GetCreationDateTaken(pendingPath).Returns(pendingVideoMetadataDate);
            _imageHelper.GetCreationDateTaken(strippedPath).Returns((DateTimeOffset?)null);
            _imageHelper.GetCreationDateTaken(nullNoExifPath).Returns((DateTimeOffset?)null);
            _imageHelper.GetCreationDateTaken(accuratePath).Returns(alreadyAccurateDate);

            // Simulate a newer disk mtime on strippedPath to verify it does NOT clobber preservedNoMetadataUploadDate
            _fileHelper.GetCreationDatetime(strippedPath).Returns(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc));
            _fileHelper.GetCreationDatetime(nullNoExifPath).Returns(nullItemFallbackDiskDate.UtcDateTime);

            var (scanned, updated) = await _sut.ScanMetadataAsync(uploadsDir);

            Assert.That(scanned, Is.EqualTo(6));
            Assert.That(updated, Is.EqualTo(4)); // Items 1, 2, 3, and 5 updated; Items 4 and 6 untouched

            var refreshed1 = await _databaseHelper.GetGalleryItem(1);
            var refreshed2 = await _databaseHelper.GetGalleryItem(2);
            var refreshed3 = await _databaseHelper.GetGalleryItem(3);
            var refreshed4 = await _databaseHelper.GetGalleryItem(4);
            var refreshed5 = await _databaseHelper.GetGalleryItem(5);
            var refreshed6 = await _databaseHelper.GetGalleryItem(6);

            Assert.That(refreshed1!.DateTaken!.Value.UtcTicks, Is.EqualTo(trueVideoDate.UtcTicks));
            Assert.That(refreshed2!.DateTaken!.Value.UtcTicks, Is.EqualTo(trueOffsetExifDate.UtcTicks));
            Assert.That(refreshed3!.DateTaken!.Value.UtcTicks, Is.EqualTo(pendingVideoMetadataDate.UtcTicks));
            Assert.That(refreshed4!.DateTaken!.Value.UtcTicks, Is.EqualTo(preservedNoMetadataUploadDate.UtcTicks));
            Assert.That(refreshed5!.DateTaken!.Value.UtcTicks, Is.EqualTo(nullItemFallbackDiskDate.UtcTicks));
            Assert.That(refreshed6!.DateTaken!.Value.UtcTicks, Is.EqualTo(alreadyAccurateDate.UtcTicks));

            await _auditHelper.Received(1).LogAction(Arg.Is<string>(s => s.Contains("checked 6 items") && s.Contains("updated 4 items")), AuditSeverity.Information);
        }
    }
}
