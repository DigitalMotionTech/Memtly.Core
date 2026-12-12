using System.Globalization;
using System.Reflection;
using Memtly.Core.Constants;
using Memtly.Core.Enums;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.QuickTime;
using MetadataExtractor.Formats.Xmp;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Localization;
using SkiaSharp;
using Xabe.FFmpeg;
using Xabe.FFmpeg.Downloader;

namespace Memtly.Core.Helpers
{
    public interface IImageHelper
    {
        Task<bool> GenerateThumbnail(string filePath, string savePath, int size = 720);
        MediaType GuessMediaTypeFromExtension(string path);
        MediaType GetMediaType(string filePath);
        ImageOrientation GetOrientation(string path);
        DateTime? GetExifCreationDateTaken(string path);
        Task<DateTimeOffset?> GetCreationDateTaken(string path);
        Task<bool> DownloadFFMPEG(string path);
    }

    public class ImageHelper : IImageHelper
    {
        private readonly IFileHelper _fileHelper;
        private readonly ILogger _logger;
        private readonly IStringLocalizer<Localization.Translations> _localizer;

        private static bool FfmpegInstalled = false;

        public ImageHelper(IFileHelper fileHelper, ILogger<ImageHelper> logger, IStringLocalizer<Localization.Translations> localizer)
        {
            _fileHelper = fileHelper;
            _logger = logger;
            _localizer = localizer;
        }

        public async Task<bool> GenerateThumbnail(string filePath, string savePath, int resolution = 720)
        {
            if (_fileHelper.FileExists(filePath))
            {
                var mediaType = MediaType.Unknown;

                try
                {
                    mediaType = GetMediaType(filePath);
                    if (mediaType == MediaType.Image || mediaType == MediaType.Video)
                    {
                        var filename = Path.GetFileName(filePath);

                        if (mediaType == MediaType.Video)
                        {
                            try
                            {
                                if (FfmpegInstalled == false)
                                {
                                    _logger.LogWarning(_localizer["FFMPEG_Downloading"].Value);
                                    return false;
                                }

                                var conversion = await FFmpeg.Conversions.FromSnippet.Snapshot(filePath, savePath, TimeSpan.FromSeconds(0));
                                await conversion.Start();
                            }
                            catch (Exception ex)
                            {
                                _logger.LogWarning(ex, $"Failed to grab thumbnail frame from video - '{filePath}' - {ex?.Message}");
                                File.Copy(Path.Combine(Path.GetDirectoryName(Assembly.GetEntryAssembly()!.Location)!, Directories.Private.Assets, $"BrokenVideo.webp"), savePath, true);
                            }

                            filePath = savePath;
                        }

                        using var input = File.OpenRead(filePath);
                        using var codec = SKCodec.Create(input, out var result) ?? throw new InvalidOperationException("Unsupported or invalid image.");

                        using var rawBitmap = new SKBitmap(codec.Info);
                        var decodeResult = codec.GetPixels(codec.Info, rawBitmap.GetPixels());
                        if (decodeResult != SKCodecResult.Success)
                        { 
                            throw new InvalidOperationException($"Pixel decode failed: {decodeResult}");
                        }

                        using var rawImage = SKImage.FromBitmap(rawBitmap);

                        var (originWidth, originHeight) = GetDimensions(codec);

                        SKImage correctedImage;
                        if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft)
                        {
                            correctedImage = rawImage;
                        }
                        else
                        {
                            using var orientSurface = SKSurface.Create(new SKImageInfo(originWidth, originHeight));
                            var orientCanvas = orientSurface.Canvas;
                            orientCanvas.Clear(SKColors.Transparent);

                            switch (codec.EncodedOrigin)
                            {
                                case SKEncodedOrigin.TopRight:
                                    orientCanvas.Translate(originWidth, 0);
                                    orientCanvas.Scale(-1, 1);
                                    break;
                                case SKEncodedOrigin.BottomRight:
                                    orientCanvas.Translate(originWidth, originHeight);
                                    orientCanvas.RotateDegrees(180);
                                    break;
                                case SKEncodedOrigin.BottomLeft:
                                    orientCanvas.Translate(0, originHeight);
                                    orientCanvas.Scale(1, -1);
                                    break;
                                case SKEncodedOrigin.LeftTop:
                                    orientCanvas.RotateDegrees(90);
                                    orientCanvas.Scale(1, -1);
                                    break;
                                case SKEncodedOrigin.RightTop:
                                    orientCanvas.Translate(originWidth, 0);
                                    orientCanvas.RotateDegrees(90);
                                    break;
                                case SKEncodedOrigin.RightBottom:
                                    orientCanvas.Translate(originWidth, originHeight);
                                    orientCanvas.RotateDegrees(90);
                                    orientCanvas.Scale(-1, 1);
                                    break;
                                case SKEncodedOrigin.LeftBottom:
                                    orientCanvas.Translate(0, originHeight);
                                    orientCanvas.RotateDegrees(-90);
                                    break;
                            }

                            orientCanvas.DrawImage(rawImage, 0, 0, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                            correctedImage = orientSurface.Snapshot();
                        }

                        int width, height, drawWidth, drawHeight;

                        var orientation = GetOrientation(filePath);
                        if (orientation == ImageOrientation.Portrait)
                        {
                            var scale = (float)resolution / originHeight;
                            width = (int)Math.Round(originWidth * scale);
                            height = resolution;
                        }
                        else
                        {
                            var scale = (float)resolution / originWidth;
                            width = resolution;
                            height = (int)Math.Round(originHeight * scale);
                        }
                        
                        drawWidth = width;
                        drawHeight = height;

                        var drawX = (int)((width - drawWidth) / 2f);
                        var drawY = (int)((height - drawHeight) / 2f);

                        using var surface = SKSurface.Create(new SKImageInfo(width, height));
                        var canvas = surface.Canvas;
                        canvas.Clear(SKColors.Transparent);
                        canvas.DrawImage(correctedImage, new SKRect(drawX, drawY, drawX + drawWidth, drawY + drawHeight), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                        canvas.ClipRect(new SKRect(0, 0, width, height));

                        if (!ReferenceEquals(correctedImage, rawImage))
                        { 
                            correctedImage.Dispose();
                        }

                        using var thumbnail = surface.Snapshot(new SKRectI(0, 0, width, height));
                        using var data = thumbnail.Encode(SKEncodedImageFormat.Webp, 80);

                        input.Flush();
                        input.Close();

                        using var output = File.Create(savePath);
                        data.SaveTo(output);
                        output.Flush();
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, $"Failed to generate thumbnail - '{filePath}'");
                    File.Copy(Path.Combine(Path.GetDirectoryName(Assembly.GetEntryAssembly()!.Location)!, Directories.Private.Assets, $"{(mediaType == MediaType.Video ? "BrokenVideo" : "BrokenImage")}.webp"), savePath, true);
                }
            }

            return false;
        }

        public MediaType GuessMediaTypeFromExtension(string path)
        {
            try
            {
                var imageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".svg", ".tiff", ".tif", ".ico", ".heic", ".heif", ".avif" };
                var videoExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov", ".avi", ".wmv", ".flv", ".mkv", ".webm", ".m4v", ".mpg", ".mpeg", ".3gp", ".ts" };

                var extension = $".{Path.GetExtension(path).Trim('.')}";
                if (imageExtensions.Contains(extension))
                {
                    return MediaType.Image;
                }
                else if (videoExtensions.Contains(extension))
                {
                    return MediaType.Video;
                }
            }
            catch { }

            return MediaType.Unknown;
        }

        public MediaType GetMediaType(string path)
        {
            try
            {
                var provider = new FileExtensionContentTypeProvider();
                if (provider.TryGetContentType(path, out string? contentType))
                {
                    if (contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    {
                        return MediaType.Image;
                    }
                    else if (contentType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                    {
                        return MediaType.Video;
                    }
                }
            }
            catch { }
                
            return MediaType.Unknown;
        }

        public ImageOrientation GetOrientation(string path)
        {
            if (_fileHelper.FileExists(path))
            {
                try
                {
                    using var input = File.OpenRead(path);
                    using var codec = SKCodec.Create(input) ?? throw new InvalidOperationException("Unsupported or invalid image.");

                    return GetOrientation(codec);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, $"Failed to get image orientation - '{path}'");
                }
            }

            return ImageOrientation.Unknown;
        }

        public ImageOrientation GetOrientation(SKCodec codec)
        {
            var (width, height) = GetDimensions(codec);
            if (width > height)
            {
                return ImageOrientation.Landscape;
            }
            else if (width < height)
            {
                return ImageOrientation.Portrait;
            }
            else
            {
                return ImageOrientation.Square;
            }
        }

        public (int, int) GetDimensions(SKCodec codec)
        {
            var rotated = IsRotated(codec);

            var width = rotated ? codec.Info.Height : codec.Info.Width;
            var height = rotated ? codec.Info.Width : codec.Info.Height;

            return (width, height);
        }

        public bool IsRotated(SKCodec codec)
        {
            return codec.EncodedOrigin == SKEncodedOrigin.LeftTop ||
                codec.EncodedOrigin == SKEncodedOrigin.RightTop ||
                codec.EncodedOrigin == SKEncodedOrigin.LeftBottom ||
                codec.EncodedOrigin == SKEncodedOrigin.RightBottom;
        }

        public DateTime? GetExifCreationDateTaken(string path)
        {
            return ExtractMetadataCreationDateTaken(path)?.UtcDateTime;
        }

        public async Task<DateTimeOffset?> GetCreationDateTaken(string path)
        {
            var metadataDate = ExtractMetadataCreationDateTaken(path);
            if (metadataDate.HasValue)
            {
                return metadataDate;
            }

            if (FfmpegInstalled && (GetMediaType(path) == MediaType.Video || GuessMediaTypeFromExtension(path) == MediaType.Video))
            {
                try
                {
                    var mediaInfo = await FFmpeg.GetMediaInfo(path);
                    if (mediaInfo?.CreationTime is DateTime ffDate && ffDate.Year > 1904)
                    {
                        return ffDate.Kind == DateTimeKind.Utc
                            ? new DateTimeOffset(ffDate)
                            : new DateTimeOffset(DateTime.SpecifyKind(ffDate, DateTimeKind.Utc));
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, $"Failed to get video creation datetime via FFmpeg - '{path}'");
                }
            }

            return null;
        }

        private DateTimeOffset? ExtractMetadataCreationDateTaken(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    return null;
                }

                var directories = ImageMetadataReader.ReadMetadata(path);

                var subIfd = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
                if (subIfd?.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dateOriginal) == true && dateOriginal.Year > 1904)
                {
                    return CreateExifDateTimeOffset(dateOriginal, subIfd.GetString(ExifDirectoryBase.TagTimeZoneOriginal));
                }

                if (subIfd?.TryGetDateTime(ExifDirectoryBase.TagDateTimeDigitized, out var dateDigitized) == true && dateDigitized.Year > 1904)
                {
                    return CreateExifDateTimeOffset(dateDigitized, subIfd.GetString(ExifDirectoryBase.TagTimeZoneDigitized));
                }

                var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
                if (ifd0?.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var dateTime) == true && dateTime.Year > 1904)
                {
                    return CreateExifDateTimeOffset(dateTime, ifd0.GetString(ExifDirectoryBase.TagTimeZone) ?? subIfd?.GetString(ExifDirectoryBase.TagTimeZone));
                }

                var qtMetaDir = directories.OfType<QuickTimeMetadataHeaderDirectory>().FirstOrDefault();
                if (qtMetaDir != null)
                {
                    var qtMetaObj = qtMetaDir.GetObject(QuickTimeMetadataHeaderDirectory.TagCreationDate);
                    if (qtMetaObj is DateTimeOffset qtMetaDto && qtMetaDto.Year > 1904)
                    {
                        return qtMetaDto;
                    }

                    if (qtMetaObj is DateTime qtMetaDt && qtMetaDt.Year > 1904)
                    {
                        return qtMetaDt.Kind == DateTimeKind.Unspecified
                            ? new DateTimeOffset(DateTime.SpecifyKind(qtMetaDt, DateTimeKind.Utc))
                            : new DateTimeOffset(qtMetaDt);
                    }

                    var qtMetaStr = qtMetaDir.GetString(QuickTimeMetadataHeaderDirectory.TagCreationDate);
                    if (TryParseMetadataDateString(qtMetaStr, out var qtMetaDate) && qtMetaDate.Year > 1904)
                    {
                        return qtMetaDate;
                    }
                }

                var qtMovieDir = directories.OfType<QuickTimeMovieHeaderDirectory>().FirstOrDefault();
                if (qtMovieDir?.TryGetDateTime(QuickTimeMovieHeaderDirectory.TagCreated, out var qtMovieDate) == true && qtMovieDate.Year > 1904)
                {
                    return qtMovieDate.Kind == DateTimeKind.Unspecified
                        ? new DateTimeOffset(DateTime.SpecifyKind(qtMovieDate, DateTimeKind.Utc))
                        : new DateTimeOffset(qtMovieDate);
                }

                var qtTrackDir = directories.OfType<QuickTimeTrackHeaderDirectory>().FirstOrDefault();
                if (qtTrackDir?.TryGetDateTime(QuickTimeTrackHeaderDirectory.TagCreated, out var qtTrackDate) == true && qtTrackDate.Year > 1904)
                {
                    return qtTrackDate.Kind == DateTimeKind.Unspecified
                        ? new DateTimeOffset(DateTime.SpecifyKind(qtTrackDate, DateTimeKind.Utc))
                        : new DateTimeOffset(qtTrackDate);
                }

                var xmpDir = directories.OfType<XmpDirectory>().FirstOrDefault();
                if (xmpDir?.XmpMeta != null)
                {
                    var xmpCandidates = new (string Namespace, string Property)[]
                    {
                        ("http://ns.adobe.com/xap/1.0/", "xmp:CreateDate"),
                        ("http://ns.adobe.com/photoshop/1.0/", "photoshop:DateCreated"),
                        ("http://ns.adobe.com/exif/1.0/", "exif:DateTimeOriginal"),
                        ("http://ns.adobe.com/exif/1.0/", "exif:DateTimeDigitized")
                    };

                    foreach (var (ns, prop) in xmpCandidates)
                    {
                        try
                        {
                            var xmpDateStr = xmpDir.XmpMeta.GetPropertyString(ns, prop);
                            if (TryParseMetadataDateString(xmpDateStr, out var xmpDate) && xmpDate.Year > 1904)
                            {
                                return xmpDate;
                            }
                        }
                        catch { }
                    }
                }

                var pngDir = directories.OfType<PngDirectory>().FirstOrDefault();
                if (pngDir?.TryGetDateTime(PngDirectory.TagLastModificationTime, out var pngDate) == true && pngDate.Year > 1904)
                {
                    return pngDate.Kind == DateTimeKind.Unspecified
                        ? new DateTimeOffset(DateTime.SpecifyKind(pngDate, DateTimeKind.Utc))
                        : new DateTimeOffset(pngDate);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Failed to get media metadata creation datetime - '{path}'");
            }

            return null;
        }

        private static DateTimeOffset CreateExifDateTimeOffset(DateTime dateTime, string? offsetString)
        {
            if (TryParseOffsetString(offsetString, out var offset))
            {
                return new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Unspecified), offset);
            }

            return dateTime.Kind == DateTimeKind.Utc
                ? new DateTimeOffset(dateTime)
                : new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Local));
        }

        private static bool TryParseOffsetString(string? offsetString, out TimeSpan offset)
        {
            offset = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(offsetString))
            {
                return false;
            }

            var trimmed = offsetString.Trim();
            if (trimmed.Equals("Z", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var sign = 1;
            if (trimmed.StartsWith('-'))
            {
                sign = -1;
                trimmed = trimmed[1..];
            }
            else if (trimmed.StartsWith('+'))
            {
                trimmed = trimmed[1..];
            }

            trimmed = trimmed.Replace(":", string.Empty);
            if (trimmed.Length == 4 && int.TryParse(trimmed[..2], out var hours) && int.TryParse(trimmed[2..], out var minutes)
                && hours >= 0 && hours <= 14 && minutes >= 0 && minutes < 60)
            {
                offset = new TimeSpan(hours, minutes, 0) * sign;
                return true;
            }

            return false;
        }

        private static bool TryParseMetadataDateString(string? value, out DateTimeOffset result)
        {
            result = default;
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            var trimmed = value.Trim();

            // Preserve explicit timezone offsets (e.g., 2024-06-15T14:30:00-05:00 or Z)
            if (trimmed.EndsWith("Z", StringComparison.OrdinalIgnoreCase)
                || System.Text.RegularExpressions.Regex.IsMatch(trimmed, @"[+-]\d{2}:?\d{2}$"))
            {
                if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out result))
                {
                    return true;
                }
            }

            string[] formats =
            {
                "yyyy:MM:dd HH:mm:ss",
                "yyyy:MM:dd HH:mm:ss.fff",
                "yyyy-MM-dd HH:mm:ss",
                "yyyy-MM-ddTHH:mm:ss",
                "yyyy-MM-ddTHH:mm:ss.fff"
            };

            if (DateTime.TryParseExact(trimmed, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var exactDt)
                || DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out exactDt))
            {
                result = new DateTimeOffset(exactDt);
                return true;
            }

            return false;
        }

        public async Task<bool> DownloadFFMPEG(string path)
        {
            try
            {
                if (!_fileHelper.DirectoryExists(path))
                {
                    _fileHelper.CreateDirectoryIfNotExists(path);
                    await FFmpegDownloader.GetLatestVersion(FFmpegVersion.Official, path);
                }

                FFmpeg.SetExecutablesPath(path);
                FfmpegInstalled = true;

                return true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Failed to download FFmpeg - '{path}'");
            }

            return false;
        }
    }
}