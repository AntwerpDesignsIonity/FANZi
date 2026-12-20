using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Fanzi.FanControl.Models;
using Fanzi.FanControl.Services;

namespace Fanzi.FanControl.ViewModels;

public partial class MainWindowViewModel
{
    public LocalizationService Loc => LocalizationService.Instance;

    public IReadOnlyList<LanguageOption> SupportedLanguages => LocalizationService.SupportedLanguages;

    [ObservableProperty]
    private LanguageOption _selectedLanguageOption = LocalizationService.SupportedLanguages[0];

    public string ActiveLanguageBadgeText => Loc.ActiveBadgeText;
    public string DetectedSystemLanguageSummary => Loc.SystemLanguageSummary;

    private void InitLanguageFromSettings(AppSettings settings)
    {
        string pref = LocalizationService.NormalizePreferenceCode(settings.LanguagePreference);
        LocalizationService.Instance.SetLanguage(pref);
        var match = SupportedLanguages.FirstOrDefault(l => string.Equals(l.Code, pref, StringComparison.OrdinalIgnoreCase))
                    ?? SupportedLanguages[0];
        SelectedLanguageOption = match;
        OnPropertyChanged(nameof(ActiveLanguageBadgeText));
        OnPropertyChanged(nameof(DetectedSystemLanguageSummary));
        OnPropertyChanged(nameof(Loc));
    }

    partial void OnSelectedLanguageOptionChanged(LanguageOption value)
    {
        if (value is null) return;
        ApplyLanguageCodeInternal(value.Code, saveToSettings: !_suppressProfileSync);
    }

    [RelayCommand]
    private void SelectLanguageCode(string? code)
    {
        string normalized = LocalizationService.NormalizePreferenceCode(code);
        var match = SupportedLanguages.FirstOrDefault(l => string.Equals(l.Code, normalized, StringComparison.OrdinalIgnoreCase))
                    ?? SupportedLanguages[0];
        if (!ReferenceEquals(SelectedLanguageOption, match))
        {
            SelectedLanguageOption = match;
        }
        else
        {
            ApplyLanguageCodeInternal(normalized, saveToSettings: true);
        }
    }

    [RelayCommand]
    private void UseSystemLanguage()
    {
        SelectLanguageCode(LocalizationService.AutoCode);
    }

    private void ApplyLanguageCodeInternal(string code, bool saveToSettings)
    {
        string normalized = LocalizationService.NormalizePreferenceCode(code);
        LocalizationService.Instance.SetLanguage(normalized);
        OnPropertyChanged(nameof(ActiveLanguageBadgeText));
        OnPropertyChanged(nameof(DetectedSystemLanguageSummary));
        OnPropertyChanged(nameof(Loc));

        if (!IsLoading && !_suppressProfileSync)
            MarioSoundService.Play("pipe", 0.50);

        if (saveToSettings && !_suppressProfileSync)
        {
            _appSettings.LanguagePreference = normalized;
            _ = SaveSettingsAsync();
        }
    }
}
