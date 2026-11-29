using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text;
using SkyPaste.Core.Localization;
using Xunit;

namespace SkyPaste.Tests;

public sealed class LocalizationTests
{
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("zh-Hant")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("fr")]
    public void TranslationsMatchEnglishKeysAndArgumentCounts(string language)
    {
        var manager = new ResourceManager("SkyPaste.Core.Localization.Strings", typeof(L10n).Assembly);
        var english = ReadResources(manager, CultureInfo.InvariantCulture);
        var translations = ReadResources(manager, CultureInfo.GetCultureInfo(language));
        Assert.Equal(english.Keys.Order(StringComparer.Ordinal), translations.Keys.Order(StringComparer.Ordinal));

        foreach (var (key, source) in english)
        {
            var translation = translations[key];
            Assert.False(string.IsNullOrWhiteSpace(translation), $"Empty translation for {key} ({language}).");
            var expected = CompositeFormat.Parse(L10n.ConvertPrintfFormat(source)).MinimumArgumentCount;
            var actual = CompositeFormat.Parse(L10n.ConvertPrintfFormat(translation)).MinimumArgumentCount;
            Assert.True(expected == actual, $"Invalid argument count for {key} ({language}).");
        }
    }

    private static Dictionary<string, string> ReadResources(ResourceManager manager, CultureInfo culture) =>
        manager.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.Ordinal);
}
