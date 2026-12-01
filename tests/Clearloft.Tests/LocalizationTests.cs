using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
using Clearloft.Cleanup;
using Clearloft.Localization;

namespace Clearloft.Tests;

public sealed partial class LocalizationTests
{
    public static TheoryData<string> Translations => ["es", "pt"];

    [Theory]
    [MemberData(nameof(Translations))]
    public void Every_text_is_translated_with_the_same_placeholders(string culture)
    {
        Dictionary<string, string> english = Read(CultureInfo.InvariantCulture);
        Dictionary<string, string> translated = Read(CultureInfo.GetCultureInfo(culture));

        Assert.Equal(english.Keys.Order(), translated.Keys.Order());
        foreach ((string key, string text) in english)
        {
            Assert.True(
                Placeholders(text).SetEquals(Placeholders(translated[key])),
                $"'{key}' in '{culture}' has different placeholders.");
        }
    }

    [Theory]
    [InlineData("en", "Cleanup")]
    [InlineData("es", "Limpieza")]
    [InlineData("pt-PT", "Limpeza")]
    [InlineData("pt-BR", "Limpeza")]
    [InlineData("de", "Cleanup")]
    public void Falls_back_to_the_parent_language_then_English(string culture, string expected)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal(expected, Loc.Get("Tab_Cleanup"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory]
    [InlineData("es", "pt-PT", "es")]
    [InlineData(null, "pt-BR", "pt-BR")]
    [InlineData(null, "de-DE", "en")]
    [InlineData("xx", "es-MX", "es-MX")]
    public void Resolves_the_language_from_the_choice_or_Windows(string? chosen, string system, string expected) =>
        Assert.Equal(expected, AppLanguages.Resolve(chosen, CultureInfo.GetCultureInfo(system)).Name);

    [Fact]
    public void Every_rule_in_the_catalog_has_all_languages()
    {
        RuleCatalog catalog = RuleCatalogLoader.LoadFile(Path.Combine(AppContext.BaseDirectory, RuleCatalogLoader.DefaultFileName));

        foreach (CleanupRule rule in catalog.Rules)
        {
            foreach (LocalizedText? text in new[] { rule.Name, rule.Description, rule.Advice })
            {
                if (text is not null)
                {
                    Assert.Equal(AppLanguages.Supported.Order(), text.Cultures.Order(StringComparer.OrdinalIgnoreCase));
                }
            }
        }
    }

    [Fact]
    public void Localized_text_reads_plain_strings_and_culture_objects()
    {
        const string json = """
            { "rules": [ {
                "id": "a",
                "name": { "en": "Cache", "pt": "Cache PT" },
                "description": "Same in every language",
                "paths": [ "C:\\a" ]
            } ] }
            """;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        CleanupRule rule = Assert.Single(RuleCatalogLoader.Load(stream).Rules);

        Assert.Equal("Cache PT", rule.Name.Resolve(CultureInfo.GetCultureInfo("pt-PT")));
        Assert.Equal("Cache", rule.Name.Resolve(CultureInfo.GetCultureInfo("es-ES")));
        Assert.Equal("Same in every language", rule.Description.Resolve(CultureInfo.GetCultureInfo("es-ES")));
    }

    private static Dictionary<string, string> Read(CultureInfo culture)
    {
        ResourceSet set = Loc.Resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture.Name}'.");
        return set.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    private static HashSet<string> Placeholders(string text) =>
        PlaceholderPattern().Matches(text).Select(m => m.Value).ToHashSet();

    [GeneratedRegex(@"\{\d+(:[^}]*)?\}")]
    private static partial Regex PlaceholderPattern();
}
