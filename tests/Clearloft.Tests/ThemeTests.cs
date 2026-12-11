using System.Globalization;
using Clearloft.Localization;

namespace Clearloft.Tests;

public sealed class ThemeTests
{
    [Theory]
    [InlineData("light", "light")]
    [InlineData("Dark", "dark")]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("blue", null)] // An unknown value in settings.json follows Windows.
    public void Normalizes_the_saved_choice(string? saved, string? expected) =>
        Assert.Equal(expected, AppThemes.Normalize(saved));

    [Fact]
    public void Offers_Windows_first_then_light_and_dark()
    {
        Assert.Equal([null, AppThemes.Light, AppThemes.Dark], AppThemes.Options().Select(static o => o.Code));
    }

    [Theory]
    [InlineData("en", "Automatic (system)", "Light", "Dark")]
    [InlineData("pt", "Automático (sistema)", "Claro", "Escuro")]
    [InlineData("es", "Automático (sistema)", "Claro", "Oscuro")]
    public void Names_the_options_in_the_user_interface_language(string culture, string system, string light, string dark)
    {
        CultureInfo previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            Assert.Equal([system, light, dark], AppThemes.Options().Select(static o => o.DisplayName));

            // The same words as the language picker's first option: one term for one thing.
            Assert.Equal(Loc.Get("App_LanguageSystem"), system);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
