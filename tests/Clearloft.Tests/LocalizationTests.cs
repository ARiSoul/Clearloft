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

    [Fact]
    public void Every_memory_help_topic_has_its_texts()
    {
        // The topics of Clearloft.App.Controls.MemoryHelp: a title and the rest of the section each, and a short
        // text (the ⓘ) for all but NoButton, which only the page shows.
        string[] topics = ["Bar", "Committed", "Pools", "Compressed", "Focus", "NoButton", "Apps", "Restart", "Startup"];
        Dictionary<string, string> english = Read(CultureInfo.InvariantCulture);

        foreach (string topic in topics)
        {
            Assert.Contains($"Help_{topic}_Title", english.Keys);
            Assert.Contains($"Help_{topic}_Rest", english.Keys);
            Assert.Equal(topic != "NoButton", english.ContainsKey($"Help_{topic}_Short"));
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

    [Theory]
    [InlineData("en", "Mode_Disk", "Disk")]
    [InlineData("es", "Mode_Disk", "Disco")]
    [InlineData("pt", "Mode_Disk", "Disco")]
    [InlineData("en", "Mode_Memory", "Memory")]
    [InlineData("es", "Mode_Memory", "Memoria")]
    [InlineData("pt", "Mode_Memory", "Memória")]
    [InlineData("en", "Memory_InUse", "{0} of {1} in use")]
    [InlineData("es", "Memory_InUse", "{0} de {1} en uso")]
    [InlineData("pt", "Memory_InUse", "{0} de {1} em uso")]
    [InlineData("en", "Memory_Commit", "Committed {0} of {1}")]
    [InlineData("es", "Memory_Commit", "Comprometida {0} de {1}")]
    [InlineData("pt", "Memory_Commit", "Comprometida {0} de {1}")]
    [InlineData("en", "Memory_Pools", "Kernel pools: paged {0}, non-paged {1}")]
    [InlineData("es", "Memory_Pools", "Grupos del kernel: paginado {0}, no paginado {1}")]
    [InlineData("pt", "Memory_Pools", "Pools do kernel: paginado {0}, não paginado {1}")]
    [InlineData("en", "Memory_Compressed", "Compressed {0}")]
    [InlineData("es", "Memory_Compressed", "Comprimida {0}")]
    [InlineData("pt", "Memory_Compressed", "Comprimida {0}")]
    [InlineData("en", "Memory_Legend_InUse", "In use")]
    [InlineData("es", "Memory_Legend_InUse", "En uso")]
    [InlineData("pt", "Memory_Legend_InUse", "Em uso")]
    [InlineData("en", "Memory_Legend_Modified", "Modified")]
    [InlineData("es", "Memory_Legend_Modified", "Modificada")]
    [InlineData("pt", "Memory_Legend_Modified", "Modificada")]
    [InlineData("en", "Memory_Legend_Standby", "Standby")]
    [InlineData("es", "Memory_Legend_Standby", "En espera")]
    [InlineData("pt", "Memory_Legend_Standby", "Em espera")]
    [InlineData("en", "Memory_Legend_Free", "Free")]
    [InlineData("es", "Memory_Legend_Free", "Libre")]
    [InlineData("pt", "Memory_Legend_Free", "Livre")]
    [InlineData("en", "Memory_Apps", "Apps")]
    [InlineData("es", "Memory_Apps", "Aplicaciones")]
    [InlineData("pt", "Memory_Apps", "Aplicações")]
    [InlineData("en", "Memory_Col_Private", "Private")]
    [InlineData("es", "Memory_Col_Private", "Privada")]
    [InlineData("pt", "Memory_Col_Private", "Privada")]
    [InlineData("en", "Memory_Col_WorkingSet", "Working set")]
    [InlineData("es", "Memory_Col_WorkingSet", "Conjunto de trabajo")]
    [InlineData("pt", "Memory_Col_WorkingSet", "Conjunto de trabalho")]
    [InlineData("en", "Memory_Col_Trend", "Last 24 h")]
    [InlineData("es", "Memory_Col_Trend", "Últimas 24 h")]
    [InlineData("pt", "Memory_Col_Trend", "Últimas 24 h")]
    [InlineData("en", "Memory_OneProcess", "1 process")]
    [InlineData("es", "Memory_OneProcess", "1 proceso")]
    [InlineData("pt", "Memory_OneProcess", "1 processo")]
    [InlineData("en", "Memory_Processes", "{0} processes")]
    [InlineData("es", "Memory_Processes", "{0} procesos")]
    [InlineData("pt", "Memory_Processes", "{0} processos")]
    [InlineData("en", "Memory_Growing", "Growing for {0} h, +{1}")]
    [InlineData("es", "Memory_Growing", "Crece desde hace {0} h, +{1}")]
    [InlineData("pt", "Memory_Growing", "A crescer há {0} h, +{1}")]
    [InlineData("en", "Memory_DriverLeak", "The kernel's non-paged pool uses {0}, more than usual. A driver may be leaking memory: update your drivers and restart Windows.")]
    [InlineData("es", "Memory_DriverLeak", "El grupo no paginado del kernel usa {0}, más de lo normal. Puede que un controlador esté perdiendo memoria: actualiza los controladores y reinicia Windows.")]
    [InlineData("pt", "Memory_DriverLeak", "O pool não paginado do kernel usa {0}, mais do que o normal. Um controlador pode estar a perder memória: atualiza os controladores e reinicia o Windows.")]
    [InlineData("en", "Memory_CommitNearLimit", "Committed memory is at {0} of its {1} limit. Close some apps, or let Windows manage the page file size.")]
    [InlineData("es", "Memory_CommitNearLimit", "La memoria comprometida está en {0} de su límite de {1}. Cierra algunas aplicaciones o deja que Windows administre el tamaño del archivo de paginación.")]
    [InlineData("pt", "Memory_CommitNearLimit", "A memória comprometida está em {0} do limite de {1}. Fecha algumas aplicações ou deixa o Windows gerir o tamanho do ficheiro de paginação.")]
    [InlineData("en", "Memory_Unreadable", "{0} processes could not be read.")]
    [InlineData("es", "Memory_Unreadable", "No se pudieron leer {0} procesos.")]
    [InlineData("pt", "Memory_Unreadable", "Não foi possível ler {0} processos.")]
    [InlineData("en", "Memory_LiveOnly", "History and leak detection need the Clearloft helper in the notification area. Showing live numbers only.")]
    [InlineData("es", "Memory_LiveOnly", "El historial y la detección de fugas necesitan el asistente de Clearloft en el área de notificación. Solo se muestran los valores actuales.")]
    [InlineData("pt", "Memory_LiveOnly", "O histórico e a deteção de fugas precisam do assistente do Clearloft na área de notificação. Só são mostrados os valores atuais.")]
    public void The_memory_view_strings_exist_in_every_language(string culture, string key, string expected)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal(expected, Loc.Get(key));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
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
