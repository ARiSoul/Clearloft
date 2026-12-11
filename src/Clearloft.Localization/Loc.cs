using System.Globalization;
using System.Resources;

namespace Clearloft.Localization;

/// <summary>Localized user interface texts. Keys live in Strings.resx (English) and its translations.</summary>
public static class Loc
{
    internal const string BaseName = "Clearloft.Localization.Strings";

    internal static ResourceManager Resources { get; } = new(BaseName, typeof(Loc).Assembly);

    /// <summary>The text for the key in the current UI language. Usable from x:Bind.</summary>
    public static string Get(string key) =>
        Resources.GetString(key, CultureInfo.CurrentUICulture) ?? $"[{key}]";

    /// <summary>Formats the text for the key with the current regional format (numbers, dates).</summary>
    public static string Format(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    /// <summary>"[1 file]" or "[N files]": the label of a folder's own files.</summary>
    public static string Files(long count) =>
        count == 1 ? Get("Row_OneFile") : Format("Row_Files", count);
}

public sealed record LanguageOption(string? Code, string DisplayName);

/// <summary>The user interface languages and how to apply one at startup.</summary>
public static class AppLanguages
{
    private const string Fallback = "en";

    /// <summary>The Windows display language, read before Clearloft changes anything.</summary>
    private static readonly CultureInfo SystemUiCulture = CultureInfo.CurrentUICulture;

    public static IReadOnlyList<string> Supported { get; } = ["en", "es", "pt"];

    /// <summary>The options for a language picker. The first one follows Windows.</summary>
    public static IReadOnlyList<LanguageOption> Options() =>
    [
        new(null, Loc.Get("App_LanguageSystem")),
        new("en", "English"),
        new("es", "Español"),
        new("pt", "Português"),
    ];

    /// <summary>The culture to use: the chosen language, else Windows' language if supported, else English.</summary>
    public static CultureInfo Resolve(string? chosen, CultureInfo? system = null)
    {
        if (!string.IsNullOrWhiteSpace(chosen) && Supported.Contains(chosen, StringComparer.OrdinalIgnoreCase))
        {
            return CultureInfo.GetCultureInfo(chosen);
        }

        system ??= SystemUiCulture;
        return Supported.Contains(system.TwoLetterISOLanguageName, StringComparer.OrdinalIgnoreCase)
            ? system
            : CultureInfo.GetCultureInfo(Fallback);
    }

    /// <summary>Sets the UI language for the whole process. Call it before the first window is created.</summary>
    public static void Apply(string? chosen)
    {
        CultureInfo culture = Resolve(chosen);
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}

public sealed record ThemeOption(string? Code, string DisplayName);

/// <summary>The color themes: "light", "dark", or null to follow the Windows setting.</summary>
public static class AppThemes
{
    public const string Light = "light";
    public const string Dark = "dark";

    /// <summary>The options for a theme picker. The first one follows Windows.</summary>
    public static IReadOnlyList<ThemeOption> Options() =>
    [
        new(null, Loc.Get("App_ThemeSystem")),
        new(Light, Loc.Get("App_ThemeLight")),
        new(Dark, Loc.Get("App_ThemeDark")),
    ];

    /// <summary>The saved choice as a known code, or null (follow Windows) for anything else.</summary>
    public static string? Normalize(string? code) =>
        string.Equals(code, Light, StringComparison.OrdinalIgnoreCase) ? Light
        : string.Equals(code, Dark, StringComparison.OrdinalIgnoreCase) ? Dark
        : null;
}
