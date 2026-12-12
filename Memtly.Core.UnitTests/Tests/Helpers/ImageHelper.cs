using System.Buffers.Binary;
using System.Text;
using Memtly.Core.Enums;
using Memtly.Core.Extensions;
using Memtly.Core.Helpers;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using SkiaSharp;

namespace Memtly.Core.UnitTests.Tests.Helpers
{
    public class ImageHelperTests
    {
        private readonly IFileHelper _fileHelper = Substitute.For<IFileHelper>();
        private readonly ILogger<ImageHelper> _logger = Substitute.For<ILogger<ImageHelper>>();
        private readonly IStringLocalizer<Memtly.Localization.Translations> _localizer = Substitute.For<IStringLocalizer<Memtly.Localization.Translations>>();
        private readonly IDictionary<ImageOrientation, SKCodec?> _imageCollection;
        private string _tempDir = string.Empty;

        public ImageHelperTests()
        {
            _imageCollection = new Dictionary<ImageOrientation, SKCodec?>()
            {
                { ImageOrientation.Square, CreateMockImage(100, 100) },
                { ImageOrientation.Landscape, CreateMockImage(200, 100) },
                { ImageOrientation.Portrait, CreateMockImage(100, 200) }
            };
        }

        [SetUp]
        public void Setup()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), $"memtly_img_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        [TestCase(ImageOrientation.Square)]
        [TestCase(ImageOrientation.Landscape)]
        [TestCase(ImageOrientation.Portrait)]
        public void ImageHelper_GetOrientation(ImageOrientation orientation)
        {
            var image = _imageCollection[orientation];
            Assert.IsNotNull(image);

            var actual = new ImageHelper(_fileHelper, _logger, _localizer).GetOrientation(image);
            Assert.That(actual, Is.EqualTo(orientation));
        }

        [Test]
        public async Task ImageHelper_GetCreationDateTaken_JpegExifWithOffset()
        {
            var filePath = Path.Combine(_tempDir, "photo_offset.jpg");
            await File.WriteAllBytesAsync(filePath, CreateJpegWithExif("2024:07:04 13:45:12", "-05:00"));

            var helper = new ImageHelper(_fileHelper, _logger, _localizer);
            var actual = await helper.GetCreationDateTaken(filePath);

            Assert.That(actual, Is.Not.Null);
            Assert.That(actual!.Value.Offset, Is.EqualTo(TimeSpan.FromHours(-5)));
            Assert.That(actual.Value.UtcDateTime, Is.EqualTo(new DateTime(2024, 7, 4, 18, 45, 12, DateTimeKind.Utc)));
            Assert.That(helper.GetExifCreationDateTaken(filePath), Is.EqualTo(new DateTime(2024, 7, 4, 18, 45, 12, DateTimeKind.Utc)));
        }

        [Test]
        public async Task ImageHelper_GetCreationDateTaken_JpegExifWithoutOffset()
        {
            var filePath = Path.Combine(_tempDir, "photo_no_offset.jpg");
            await File.WriteAllBytesAsync(filePath, CreateJpegWithExif("2024:07:04 13:45:12", null));

            var helper = new ImageHelper(_fileHelper, _logger, _localizer);
            var actual = await helper.GetCreationDateTaken(filePath);

            Assert.That(actual, Is.Not.Null);
            Assert.That(actual!.Value.LocalDateTime, Is.EqualTo(new DateTime(2024, 7, 4, 13, 45, 12)));
        }

        [Test]
        public async Task ImageHelper_GetCreationDateTaken_Mp4MovieHeaderUtc()
        {
            var filePath = Path.Combine(_tempDir, "video_mvhd.mp4");
            var expectedUtc = new DateTimeOffset(2024, 8, 10, 18, 30, 45, TimeSpan.Zero);
            await File.WriteAllBytesAsync(filePath, CreateMp4WithMovieHeader(expectedUtc));

            var helper = new ImageHelper(_fileHelper, _logger, _localizer);
            var actual = await helper.GetCreationDateTaken(filePath);

            Assert.That(actual, Is.Not.Null);
            Assert.That(actual!.Value.ToUniversalTime(), Is.EqualTo(expectedUtc));
        }

        [Test]
        public async Task ImageHelper_GetCreationDateTaken_Mp4QuickTimeMetadataOffsetOverridesMvhd()
        {
            var filePath = Path.Combine(_tempDir, "video_qt_meta.mov");
            var mvhdUtc = new DateTimeOffset(2024, 8, 10, 18, 30, 0, TimeSpan.Zero);
            await File.WriteAllBytesAsync(filePath, CreateMp4WithMovieHeaderAndAppleCreationDate(mvhdUtc, "2024-08-10T13:30:15-05:00"));

            var helper = new ImageHelper(_fileHelper, _logger, _localizer);
            var actual = await helper.GetCreationDateTaken(filePath);

            Assert.That(actual, Is.Not.Null);
            Assert.That(actual!.Value.Offset, Is.EqualTo(TimeSpan.FromHours(-5)));
            Assert.That(actual.Value.ToUniversalTime(), Is.EqualTo(new DateTimeOffset(2024, 8, 10, 18, 30, 15, TimeSpan.Zero)));
        }

        [Test]
        public async Task ImageHelper_GetCreationDateTaken_Mp4ZeroTimestampReturnsNull()
        {
            var filePath = Path.Combine(_tempDir, "video_zero.mp4");
            await File.WriteAllBytesAsync(filePath, CreateMp4WithMovieHeader(null));

            var helper = new ImageHelper(_fileHelper, _logger, _localizer);
            var actual = await helper.GetCreationDateTaken(filePath);

            Assert.That(actual, Is.Null);
        }

        [Test]
        public async Task ImageHelper_GetCreationDateTaken_MissingFileReturnsNull()
        {
            var helper = new ImageHelper(_fileHelper, _logger, _localizer);
            var actual = await helper.GetCreationDateTaken(Path.Combine(_tempDir, "does_not_exist.jpg"));
            Assert.That(actual, Is.Null);
        }

        private SKCodec CreateMockImage(int width, int height)
        {
            var info = new SKImageInfo(width, height);

            using var surface = SKSurface.Create(info);
            surface.Canvas.Clear(SKColors.White);

            using var image = surface.Snapshot();
            using var encodedData = image.Encode(SKEncodedImageFormat.Png, 100);

            var stream = new MemoryStream(encodedData.ToArray());
            return SKCodec.Create(stream);
        }

        private static byte[] CreateJpegWithExif(string dateTimeOriginal, string? offsetTimeOriginal)
        {
            var info = new SKImageInfo(8, 8);
            using var surface = SKSurface.Create(info);
            surface.Canvas.Clear(SKColors.Blue);
            using var img = surface.Snapshot();
            using var encoded = img.Encode(SKEncodedImageFormat.Jpeg, 80);
            var jpegBytes = encoded.ToArray();

            var dateBytes = Encoding.ASCII.GetBytes(dateTimeOriginal + "\0");
            var offsetBytes = offsetTimeOriginal != null ? Encoding.ASCII.GetBytes(offsetTimeOriginal + "\0") : null;

            using var tiff = new MemoryStream();
            void WriteU16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); tiff.Write(b); }
            void WriteU32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); tiff.Write(b); }

            // TIFF header (big-endian "MM", 42, IFD0 offset 8)
            tiff.Write("MM"u8);
            WriteU16(42);
            WriteU32(8);

            // IFD0: 1 entry (0x8769 ExifIfdPointer) -> SubIFD starts at offset 8 + 2 + 12 + 4 = 26
            WriteU16(1);
            WriteU16(0x8769);
            WriteU16(4); // LONG
            WriteU32(1);
            WriteU32(26);
            WriteU32(0); // next IFD

            // SubIFD at offset 26
            var entryCount = (ushort)(offsetBytes != null ? 2 : 1);
            var dataOffset = (uint)(26 + 2 + entryCount * 12 + 4);
            WriteU16(entryCount);

            // Tag 0x9003 DateTimeOriginal (ASCII)
            WriteU16(0x9003);
            WriteU16(2); // ASCII
            WriteU32((uint)dateBytes.Length);
            WriteU32(dataOffset);

            var offsetDataStart = dataOffset + (uint)dateBytes.Length;
            if (offsetBytes != null)
            {
                // Tag 0x9011 OffsetTimeOriginal (ASCII)
                WriteU16(0x9011);
                WriteU16(2);
                WriteU32((uint)offsetBytes.Length);
                WriteU32(offsetDataStart);
            }

            WriteU32(0); // next IFD
            tiff.Write(dateBytes);
            if (offsetBytes != null)
            {
                tiff.Write(offsetBytes);
            }

            var tiffBytes = tiff.ToArray();
            var app1Length = (ushort)(2 + 6 + tiffBytes.Length);

            using var output = new MemoryStream();
            output.Write(jpegBytes, 0, 2); // FF D8
            output.WriteByte(0xFF);
            output.WriteByte(0xE1);
            Span<byte> lenBytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(lenBytes, app1Length);
            output.Write(lenBytes);
            output.Write("Exif\0\0"u8);
            output.Write(tiffBytes);
            output.Write(jpegBytes, 2, jpegBytes.Length - 2);
            return output.ToArray();
        }

        private static byte[] BuildBox(string type, params byte[][] payloads)
        {
            var payloadLength = payloads.Sum(p => p.Length);
            var totalLength = 8 + payloadLength;
            var result = new byte[totalLength];
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(0, 4), (uint)totalLength);
            Encoding.ASCII.GetBytes(type, result.AsSpan(4, 4));
            var offset = 8;
            foreach (var p in payloads)
            {
                Buffer.BlockCopy(p, 0, result, offset, p.Length);
                offset += p.Length;
            }
            return result;
        }

        private static byte[] CreateMp4WithMovieHeader(DateTimeOffset? createdUtc)
        {
            var ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("mp42\0\0\0\0mp42isom"));
            var mvhdPayload = new byte[100]; // version(1) + flags(3) + 96 bytes
            if (createdUtc.HasValue)
            {
                var qtEpoch = new DateTimeOffset(1904, 1, 1, 0, 0, 0, TimeSpan.Zero);
                var seconds = (uint)(createdUtc.Value - qtEpoch).TotalSeconds;
                BinaryPrimitives.WriteUInt32BigEndian(mvhdPayload.AsSpan(4, 4), seconds);
                BinaryPrimitives.WriteUInt32BigEndian(mvhdPayload.AsSpan(8, 4), seconds);
            }
            var mvhd = BuildBox("mvhd", mvhdPayload);
            var moov = BuildBox("moov", mvhd);
            return ftyp.Concat(moov).ToArray();
        }

        private static byte[] CreateMp4WithMovieHeaderAndAppleCreationDate(DateTimeOffset mvhdUtc, string appleCreationDate)
        {
            var ftyp = BuildBox("ftyp", Encoding.ASCII.GetBytes("qt  \0\0\0\0qt  "));
            var mvhdPayload = new byte[100];
            var qtEpoch = new DateTimeOffset(1904, 1, 1, 0, 0, 0, TimeSpan.Zero);
            var seconds = (uint)(mvhdUtc - qtEpoch).TotalSeconds;
            BinaryPrimitives.WriteUInt32BigEndian(mvhdPayload.AsSpan(4, 4), seconds);
            var mvhd = BuildBox("mvhd", mvhdPayload);

            // meta box (full box? QuickTime meta box has NO version/flags, or hdlr/keys/ilst directly)
            // Build hdlr ("mdta")
            var hdlrPayload = new byte[24];
            Encoding.ASCII.GetBytes("mhlr", hdlrPayload.AsSpan(4, 4));
            Encoding.ASCII.GetBytes("mdta", hdlrPayload.AsSpan(8, 4));
            var hdlr = BuildBox("hdlr", hdlrPayload);

            // keys box: version(1)+flags(3)+entry_count(4=1) + key_box(size(4)+"mdta"(4)+keyStr)
            var keyName = Encoding.UTF8.GetBytes("com.apple.quicktime.creationdate");
            var keyEntry = BuildBox("mdta", keyName);
            var keysHeader = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(keysHeader.AsSpan(4, 4), 1);
            var keys = BuildBox("keys", keysHeader, keyEntry);

            // ilst box: item box (type = 1 in big endian) containing data box (version(1)+flags/type(3=1 UTF8)+locale(4)+utf8bytes)
            var valueBytes = Encoding.UTF8.GetBytes(appleCreationDate);
            var dataHeader = new byte[8];
            BinaryPrimitives.WriteUInt32BigEndian(dataHeader.AsSpan(0, 4), 1); // type = 1 (UTF-8)
            var dataBox = BuildBox("data", dataHeader, valueBytes);

            var itemBox = new byte[8 + dataBox.Length];
            BinaryPrimitives.WriteUInt32BigEndian(itemBox.AsSpan(0, 4), (uint)itemBox.Length);
            BinaryPrimitives.WriteUInt32BigEndian(itemBox.AsSpan(4, 4), 1); // 1-based key index
            Buffer.BlockCopy(dataBox, 0, itemBox, 8, dataBox.Length);
            var ilst = BuildBox("ilst", itemBox);

            var meta = BuildBox("meta", hdlr, keys, ilst);
            var moov = BuildBox("moov", mvhd, meta);
            return ftyp.Concat(moov).ToArray();
        }
    }
}