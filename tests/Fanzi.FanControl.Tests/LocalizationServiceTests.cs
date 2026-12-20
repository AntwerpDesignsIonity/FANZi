using System.Globalization;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;
using Xunit;

namespace Fanzi.FanControl.Tests;

public sealed class LocalizationServiceTests
{
    [Theory]
    [InlineData("en-US", "en")]
    [InlineData("en-ZA", "en")]
    [InlineData("af-ZA", "af")]
    [InlineData("zu-ZA", "zu")]
    [InlineData("de-DE", "de")]
    [InlineData("de-AT", "de")]
    [InlineData("fr-FR", "fr")]
    [InlineData("es-MX", "es")]
    [InlineData("pt-BR", "pt")]
    [InlineData("nl-NL", "nl")]
    [InlineData("it-IT", "it")]
    [InlineData("pl-PL", "pl")]
    [InlineData("ru-RU", "ru")]
    [InlineData("uk-UA", "uk")]
    [InlineData("tr-TR", "tr")]
    [InlineData("ar-SA", "ar")]
    [InlineData("hi-IN", "hi")]
    [InlineData("zh-CN", "zh-CN")]
    [InlineData("zh-Hans-SG", "zh-CN")]
    [InlineData("zh-TW", "zh-TW")]
    [InlineData("zh-HK", "zh-TW")]
    [InlineData("ja-JP", "ja")]
    [InlineData("ko-KR", "ko")]
    [InlineData("sv-SE", "en")] // Unsupported culture falls back cleanly to English
    public void ResolveCultureToSupportedCode_MapsOsCulturesCleanly(string cultureName, string expectedCode)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        string actual = LocalizationService.ResolveCultureToSupportedCode(culture, allowTestHostFallback: false);
        Assert.Equal(expectedCode, actual);
    }

    [Fact]
    public void SetLanguage_AutoDetectsHostCulture_AndSwitchesLiveWithoutRestart()
    {
        var loc = LocalizationService.Instance;
        try
        {
            int changeCount = 0;
            void OnProp(object? s, System.ComponentModel.PropertyChangedEventArgs e) => changeCount++;
            loc.PropertyChanged += OnProp;

            try
            {
                // 1. Auto-detect Afrikaans OS
                loc.SetLanguage("auto", CultureInfo.GetCultureInfo("af-ZA"));
                Assert.Equal("auto", loc.PreferenceCode);
                Assert.Equal("af", loc.ResolvedCode);
                Assert.Equal("Paneelbord", loc.TabDashboard);
                Assert.Equal("Instellings", loc.TabSettings);
                Assert.Contains("AF", loc.ActiveBadgeText);

                // 2. Manual switch to German
                loc.SetLanguage("de");
                Assert.Equal("de", loc.PreferenceCode);
                Assert.Equal("de", loc.ResolvedCode);
                Assert.Equal("Übersicht", loc.TabDashboard);
                Assert.Equal("Einstellungen", loc.TabSettings);

                // 3. Manual switch to Simplified Chinese
                loc.SetLanguage("zh-CN");
                Assert.Equal("仪表盘", loc.TabDashboard);
                Assert.Equal("设置", loc.TabSettings);

                // 4. Manual switch to Japanese
                loc.SetLanguage("ja");
                Assert.Equal("ダッシュボード", loc.TabDashboard);

                Assert.True(changeCount >= 4);
            }
            finally
            {
                loc.PropertyChanged -= OnProp;
            }
        }
        finally
        {
            loc.SetLanguage("auto");
        }
    }

    [Fact]
    public void AllTwentyLanguageOptions_ResolveValidNonEmptyTabAndHudStrings()
    {
        var loc = LocalizationService.Instance;
        try
        {
            Assert.Equal(20, LocalizationService.SupportedLanguages.Count);
            foreach (var option in LocalizationService.SupportedLanguages)
            {
                loc.SetLanguage(option.Code, CultureInfo.GetCultureInfo("en-US"));
                Assert.False(string.IsNullOrWhiteSpace(loc.TabDashboard));
                Assert.False(string.IsNullOrWhiteSpace(loc.TabFans));
                Assert.False(string.IsNullOrWhiteSpace(loc.TabNetwork));
                Assert.False(string.IsNullOrWhiteSpace(loc.TabSettings));
                Assert.False(string.IsNullOrWhiteSpace(loc.HudCpuTemp));
                Assert.False(string.IsNullOrWhiteSpace(loc.LanguageCardTitle));
                Assert.False(string.IsNullOrWhiteSpace(loc.NetworkTitle));
            }
        }
        finally
        {
            loc.SetLanguage("auto");
        }
    }

    [Fact]
    public void AppSettings_LanguagePreference_DefaultsToAutoAndNormalizes()
    {
        var settings = new AppSettings();
        Assert.Equal("auto", settings.LanguagePreference);

        settings.LanguagePreference = "  AF-ZA  ";
        settings.Normalize();
        Assert.Equal("af", settings.LanguagePreference);

        settings.LanguagePreference = "";
        settings.Normalize();
        Assert.Equal("auto", settings.LanguagePreference);
    }
}
