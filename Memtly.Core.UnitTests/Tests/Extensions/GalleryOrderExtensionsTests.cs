using Memtly.Core.Enums;
using Memtly.Core.Extensions;
using Microsoft.Extensions.Localization;

namespace Memtly.Core.UnitTests.Tests.Extensions
{
    public class GalleryOrderExtensionsTests
    {
        [TestCase(GalleryOrder.Ascending, true)]
        [TestCase(GalleryOrder.Descending, false)]
        [TestCase(GalleryOrder.Random, false)]
        [TestCase(GalleryOrder.DateTakenAscending, true)]
        [TestCase(GalleryOrder.DateTakenDescending, false)]
        [TestCase(GalleryOrder.DateUploadedAscending, true)]
        [TestCase(GalleryOrder.DateUploadedDescending, false)]
        public void IsAscending_ReturnsExpectedValue(GalleryOrder order, bool expected)
        {
            Assert.That(order.IsAscending(), Is.EqualTo(expected));
        }

        [Test]
        public void GetDisplayName_UsesFallbackLabelWhenTranslationKeyNotFound()
        {
            var localizer = Substitute.For<IStringLocalizer>();
            localizer["Ascending"].Returns(new LocalizedString("Ascending", "Ascending", resourceNotFound: false));
            localizer["Descending"].Returns(new LocalizedString("Descending", "Descending", resourceNotFound: false));
            localizer["Random"].Returns(new LocalizedString("Random", "Random", resourceNotFound: false));
            localizer["Date_Taken"].Returns(new LocalizedString("Date_Taken", "Date_Taken", resourceNotFound: true));
            localizer["Date_Uploaded"].Returns(new LocalizedString("Date_Uploaded", "Date_Uploaded", resourceNotFound: true));

            Assert.That(GalleryOrder.DateTakenAscending.GetDisplayName(localizer), Is.EqualTo("Date Taken (Ascending)"));
            Assert.That(GalleryOrder.DateTakenDescending.GetDisplayName(localizer), Is.EqualTo("Date Taken (Descending)"));
            Assert.That(GalleryOrder.DateUploadedAscending.GetDisplayName(localizer), Is.EqualTo("Date Uploaded (Ascending)"));
            Assert.That(GalleryOrder.DateUploadedDescending.GetDisplayName(localizer), Is.EqualTo("Date Uploaded (Descending)"));
            Assert.That(GalleryOrder.Ascending.GetDisplayName(localizer), Is.EqualTo("Ascending"));
            Assert.That(GalleryOrder.Descending.GetDisplayName(localizer), Is.EqualTo("Descending"));
            Assert.That(GalleryOrder.Random.GetDisplayName(localizer), Is.EqualTo("Random"));
        }

        [Test]
        public void GetDisplayName_UsesLocalizedLabelWhenTranslationKeyExists()
        {
            var localizer = Substitute.For<IStringLocalizer>();
            localizer["Ascending"].Returns(new LocalizedString("Ascending", "Croissant", resourceNotFound: false));
            localizer["Descending"].Returns(new LocalizedString("Descending", "Décroissant", resourceNotFound: false));
            localizer["Date_Taken"].Returns(new LocalizedString("Date_Taken", "Date de prise de vue", resourceNotFound: false));

            Assert.That(GalleryOrder.DateTakenAscending.GetDisplayName(localizer), Is.EqualTo("Date de prise de vue (Croissant)"));
            Assert.That(GalleryOrder.DateTakenDescending.GetDisplayName(localizer), Is.EqualTo("Date de prise de vue (Décroissant)"));
        }
    }
}
