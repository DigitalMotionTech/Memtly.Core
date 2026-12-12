using Memtly.Core.EntityFramework;
using Memtly.Core.EntityFramework.Models;
using Memtly.Core.Enums;
using Memtly.Core.Helpers.Database;
using Memtly.Core.Models.Database;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Memtly.Core.UnitTests.Tests.Helpers
{
    public class EFDatabaseHelperSortingTests
    {
        private SqliteConnection _connection = null!;
        private CoreDbContext _dbContext = null!;
        private EFDatabaseHelper _sut = null!;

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

            var logger = Substitute.For<ILogger<EFDatabaseHelper>>();
            _sut = new EFDatabaseHelper(_dbContext, logger);
        }

        [TearDown]
        public async Task TearDown()
        {
            await _dbContext.DisposeAsync();
            await _connection.DisposeAsync();
        }

        [Test]
        public async Task GetGalleryItems_Ungrouped_SortsByDateTakenAndDateUploaded()
        {
            var gallery = new Gallery
            {
                Id = 1,
                Identifier = "wedding",
                Name = "Wedding",
                Type = GalleryType.Basic,
                CreatedAt = new DateTimeOffset(2026, 6, 1, 0, 0, 0, TimeSpan.Zero)
            };
            _dbContext.Galleries.Add(gallery);

            // Item 1: Taken June 3 15:00Z, Uploaded June 10 12:00Z
            // Item 2: Taken June 1 10:00-05:00 (= June 1 15:00Z), Uploaded June 8 12:00Z
            // Item 3: DateTaken null (falls back to CreatedAt June 2 12:00Z), Uploaded June 2 12:00Z
            // Item 4: Taken June 5 09:30+02:00 (= June 5 07:30Z), Uploaded June 9 12:00Z
            _dbContext.GalleryItems.AddRange(
                new GalleryItem
                {
                    Id = 1,
                    GalleryId = 1,
                    Title = "photo1.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Landscape,
                    DateTaken = new DateTimeOffset(2026, 6, 3, 15, 0, 0, TimeSpan.Zero),
                    CreatedAt = new DateTimeOffset(2026, 6, 10, 12, 0, 0, TimeSpan.Zero)
                },
                new GalleryItem
                {
                    Id = 2,
                    GalleryId = 1,
                    Title = "video1.mov",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Video,
                    Orientation = ImageOrientation.Landscape,
                    DateTaken = new DateTimeOffset(2026, 6, 1, 10, 0, 0, TimeSpan.FromHours(-5)),
                    CreatedAt = new DateTimeOffset(2026, 6, 8, 12, 0, 0, TimeSpan.Zero)
                },
                new GalleryItem
                {
                    Id = 3,
                    GalleryId = 1,
                    Title = "no_exif.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Portrait,
                    DateTaken = null,
                    CreatedAt = new DateTimeOffset(2026, 6, 2, 12, 0, 0, TimeSpan.Zero)
                },
                new GalleryItem
                {
                    Id = 4,
                    GalleryId = 1,
                    Title = "photo2.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Square,
                    DateTaken = new DateTimeOffset(2026, 6, 5, 9, 30, 0, TimeSpan.FromHours(2)),
                    CreatedAt = new DateTimeOffset(2026, 6, 9, 12, 0, 0, TimeSpan.Zero)
                }
            );
            await _dbContext.SaveChangesAsync();

            var dateTakenAsc = await _sut.GetGalleryItems(CreateSearch(GalleryGroup.None, GalleryOrder.DateTakenAscending));
            Assert.That(dateTakenAsc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 2, 3, 1, 4 }));

            var dateTakenDesc = await _sut.GetGalleryItems(CreateSearch(GalleryGroup.None, GalleryOrder.DateTakenDescending));
            Assert.That(dateTakenDesc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 4, 1, 3, 2 }));

            var dateUploadedAsc = await _sut.GetGalleryItems(CreateSearch(GalleryGroup.None, GalleryOrder.DateUploadedAscending));
            Assert.That(dateUploadedAsc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 3, 2, 4, 1 }));

            var legacyAsc = await _sut.GetGalleryItems(CreateSearch(GalleryGroup.None, GalleryOrder.Ascending));
            Assert.That(legacyAsc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 3, 2, 4, 1 }));

            var dateUploadedDesc = await _sut.GetGalleryItems(CreateSearch(GalleryGroup.None, GalleryOrder.DateUploadedDescending));
            Assert.That(dateUploadedDesc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 1, 4, 2, 3 }));

            var legacyDesc = await _sut.GetGalleryItems(CreateSearch(GalleryGroup.None, GalleryOrder.Descending));
            Assert.That(legacyDesc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 1, 4, 2, 3 }));
        }

        [Test]
        public async Task GetGalleryItems_DateTaken_NormalizesDifferentTimezonesAndBreaksTiesDeterministically()
        {
            var gallery = new Gallery
            {
                Id = 1,
                Identifier = "trip",
                Name = "Trip",
                Type = GalleryType.Basic,
                CreatedAt = new DateTimeOffset(2026, 7, 1, 0, 0, 0, TimeSpan.Zero)
            };
            _dbContext.Galleries.Add(gallery);

            // Item 10: 2026-07-04 09:00:00 -04:00 => 13:00:00 UTC
            // Item 11: 2026-07-04 10:00:00 +02:00 => 08:00:00 UTC (earlier instant despite later wall-clock hour)
            // Item 12: 2026-07-04 08:00:00 +00:00 => 08:00:00 UTC (ties with Item 11)
            _dbContext.GalleryItems.AddRange(
                new GalleryItem
                {
                    Id = 10,
                    GalleryId = 1,
                    Title = "ny.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Landscape,
                    DateTaken = new DateTimeOffset(2026, 7, 4, 9, 0, 0, TimeSpan.FromHours(-4)),
                    CreatedAt = new DateTimeOffset(2026, 7, 5, 1, 0, 0, TimeSpan.Zero)
                },
                new GalleryItem
                {
                    Id = 11,
                    GalleryId = 1,
                    Title = "paris.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Landscape,
                    DateTaken = new DateTimeOffset(2026, 7, 4, 10, 0, 0, TimeSpan.FromHours(2)),
                    CreatedAt = new DateTimeOffset(2026, 7, 5, 2, 0, 0, TimeSpan.Zero)
                },
                new GalleryItem
                {
                    Id = 12,
                    GalleryId = 1,
                    Title = "london.mp4",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Video,
                    Orientation = ImageOrientation.Landscape,
                    DateTaken = new DateTimeOffset(2026, 7, 4, 8, 0, 0, TimeSpan.Zero),
                    CreatedAt = new DateTimeOffset(2026, 7, 5, 3, 0, 0, TimeSpan.Zero)
                }
            );
            await _dbContext.SaveChangesAsync();

            var asc = await _sut.GetGalleryItems(CreateSearch(GalleryGroup.None, GalleryOrder.DateTakenAscending));
            Assert.That(asc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 11, 12, 10 }));

            var desc = await _sut.GetGalleryItems(CreateSearch(GalleryGroup.None, GalleryOrder.DateTakenDescending));
            Assert.That(desc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 10, 12, 11 }));
        }

        [Test]
        public async Task GetGalleryItems_GroupedByDateTakenAndMediaType_RespectsDateTakenOrderAndPendingPriority()
        {
            var gallery = new Gallery
            {
                Id = 1,
                Identifier = "party",
                Name = "Party",
                Type = GalleryType.Basic,
                CreatedAt = new DateTimeOffset(2026, 8, 1, 0, 0, 0, TimeSpan.Zero)
            };
            _dbContext.Galleries.Add(gallery);

            _dbContext.GalleryItems.AddRange(
                new GalleryItem
                {
                    Id = 1,
                    GalleryId = 1,
                    Title = "approved_late.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Landscape,
                    DateTaken = new DateTimeOffset(2026, 8, 10, 18, 0, 0, TimeSpan.Zero),
                    CreatedAt = new DateTimeOffset(2026, 8, 11, 0, 0, 0, TimeSpan.Zero)
                },
                new GalleryItem
                {
                    Id = 2,
                    GalleryId = 1,
                    Title = "approved_early.jpg",
                    State = GalleryItemState.Approved,
                    Type = MediaType.Image,
                    Orientation = ImageOrientation.Landscape,
                    DateTaken = new DateTimeOffset(2026, 8, 10, 12, 0, 0, TimeSpan.Zero),
                    CreatedAt = new DateTimeOffset(2026, 8, 12, 0, 0, 0, TimeSpan.Zero)
                },
                new GalleryItem
                {
                    Id = 3,
                    GalleryId = 1,
                    Title = "pending_item.mp4",
                    State = GalleryItemState.Pending,
                    Type = MediaType.Video,
                    Orientation = ImageOrientation.Landscape,
                    DateTaken = new DateTimeOffset(2026, 8, 10, 20, 0, 0, TimeSpan.Zero),
                    CreatedAt = new DateTimeOffset(2026, 8, 10, 21, 0, 0, TimeSpan.Zero)
                }
            );
            await _dbContext.SaveChangesAsync();

            var search = CreateSearch(GalleryGroup.DateTaken, GalleryOrder.DateTakenAscending, includePending: true);
            var groupedByDateAsc = await _sut.GetGalleryItems(search);
            // Pending item (3) stays first, followed by Approved items ordered by DateTaken ascending (2 then 1)
            Assert.That(groupedByDateAsc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 3, 2, 1 }));

            var searchDesc = CreateSearch(GalleryGroup.DateTaken, GalleryOrder.DateTakenDescending, includePending: true);
            var groupedByDateDesc = await _sut.GetGalleryItems(searchDesc);
            Assert.That(groupedByDateDesc.Select(x => x.Id).ToArray(), Is.EqualTo(new[] { 3, 1, 2 }));
        }

        private static GalleryItemSearch CreateSearch(GalleryGroup groupBy, GalleryOrder orderBy, bool includePending = false)
        {
            return new GalleryItemSearch
            {
                GalleryIds = new List<int> { 1 },
                GroupBy = groupBy,
                OrderBy = orderBy,
                MediaType = MediaType.All,
                ImageOrientation = ImageOrientation.All,
                Page = 1,
                Limit = 50,
                ItemState = new GalleryItemStateFilter
                {
                    Approved = ItemOwner.All,
                    Pending = includePending ? ItemOwner.All : ItemOwner.None
                }
            };
        }
    }
}
