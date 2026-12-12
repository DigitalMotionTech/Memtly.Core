using Memtly.Core.Enums;
using Microsoft.Extensions.Localization;

namespace Memtly.Core.Extensions
{
    public static class GalleryOrderExtensions
    {
        /// <summary>
        /// Returns true when the order represents an ascending direction.
        /// </summary>
        public static bool IsAscending(this GalleryOrder order)
        {
            return order is GalleryOrder.Ascending
                or GalleryOrder.DateTakenAscending
                or GalleryOrder.DateUploadedAscending;
        }

        /// <summary>
        /// Returns a localized display label for the sort order option.
        /// </summary>
        public static string GetDisplayName(this GalleryOrder order, IStringLocalizer localizer)
        {
            return order switch
            {
                GalleryOrder.DateTakenAscending => $"{TranslateOrDefault(localizer, "Date_Taken", "Date Taken")} ({localizer["Ascending"].Value})",
                GalleryOrder.DateTakenDescending => $"{TranslateOrDefault(localizer, "Date_Taken", "Date Taken")} ({localizer["Descending"].Value})",
                GalleryOrder.DateUploadedAscending => $"{TranslateOrDefault(localizer, "Date_Uploaded", "Date Uploaded")} ({localizer["Ascending"].Value})",
                GalleryOrder.DateUploadedDescending => $"{TranslateOrDefault(localizer, "Date_Uploaded", "Date Uploaded")} ({localizer["Descending"].Value})",
                _ => localizer[order.ToString()].Value
            };
        }

        private static string TranslateOrDefault(IStringLocalizer localizer, string key, string fallback)
        {
            var localized = localizer[key];
            return localized.ResourceNotFound || string.Equals(localized.Value, key, StringComparison.Ordinal)
                ? fallback
                : localized.Value;
        }
    }
}
