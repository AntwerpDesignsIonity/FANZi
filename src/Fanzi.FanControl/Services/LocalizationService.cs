using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Fanzi.FanControl.Services;

public sealed record LanguageOption(string Code, string DisplayName, string ShortBadge, string NativeName);

/// <summary>
/// Universal live multi-language engine for FANZi by Ionity.
/// Detects the host OS UI language automatically when preference is "auto",
/// supports instant zero-restart language switching, and exposes strongly-typed
/// observable strings for compiled Avalonia XAML bindings.
/// </summary>
public sealed class LocalizationService : ObservableObject
{
    public static LocalizationService Instance { get; } = new();

    public const string AutoCode = "auto";

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } = new List<LanguageOption>
    {
        new("auto",  "🌐 Auto (Detect System Language)", "AUTO", "System"),
        new("en",    "🇬🇧 English",                       "EN",   "English"),
        new("af",    "🇿🇦 Afrikaans",                     "AF",   "Afrikaans"),
        new("zu",    "🇿🇦 isiZulu",                       "ZU",   "isiZulu"),
        new("de",    "🇩🇪 Deutsch (German)",              "DE",   "Deutsch"),
        new("fr",    "🇫🇷 Français (French)",             "FR",   "Français"),
        new("es",    "🇪🇸 Español (Spanish)",             "ES",   "Español"),
        new("pt",    "🇧🇷 Português (Portuguese)",        "PT",   "Português"),
        new("nl",    "🇳🇱 Nederlands (Dutch)",            "NL",   "Nederlands"),
        new("it",    "🇮🇹 Italiano (Italian)",            "IT",   "Italiano"),
        new("pl",    "🇵🇱 Polski (Polish)",               "PL",   "Polski"),
        new("ru",    "🇷🇺 Русский (Russian)",             "RU",   "Русский"),
        new("uk",    "🇺🇦 Українська (Ukrainian)",        "UK",   "Українська"),
        new("tr",    "🇹🇷 Türkçe (Turkish)",              "TR",   "Türkçe"),
        new("ar",    "🇸🇦 العربية (Arabic)",              "AR",   "العربية"),
        new("hi",    "🇮🇳 हिन्दी (Hindi)",                 "HI",   "हिन्दी"),
        new("zh-CN", "🇨🇳 简体中文 (Chinese Simplified)",  "ZH",   "简体中文"),
        new("zh-TW", "🇹🇼 繁體中文 (Chinese Traditional)", "ZHT",  "繁體中文"),
        new("ja",    "🇯🇵 日本語 (Japanese)",              "JA",   "日本語"),
        new("ko",    "🇰🇷 한국어 (Korean)",                "KO",   "한국어"),
    };

    private string _preferenceCode = AutoCode;
    private string _resolvedCode = "en";
    private CultureInfo _osCulture = DetectHostOsCulture();

    private LocalizationService()
    {
        _resolvedCode = ResolveCultureToSupportedCode(_osCulture, allowTestHostFallback: true);
    }

    public event EventHandler? LanguageChanged;

    public string PreferenceCode => _preferenceCode;
    public string ResolvedCode => _resolvedCode;
    public bool IsRightToLeft => string.Equals(_resolvedCode, "ar", StringComparison.OrdinalIgnoreCase);

    public string ActiveBadgeText
    {
        get
        {
            var match = SupportedLanguages.FirstOrDefault(l => string.Equals(l.Code, _resolvedCode, StringComparison.OrdinalIgnoreCase));
            string badge = match?.ShortBadge ?? _resolvedCode.ToUpperInvariant();
            return string.Equals(_preferenceCode, AutoCode, StringComparison.OrdinalIgnoreCase)
                ? $"🌐 {badge} · Auto"
                : $"🌐 {badge}";
        }
    }

    public string SystemLanguageSummary
    {
        get
        {
            string matched = ResolveCultureToSupportedCode(_osCulture, allowTestHostFallback: false);
            var opt = SupportedLanguages.FirstOrDefault(l => string.Equals(l.Code, matched, StringComparison.OrdinalIgnoreCase));
            string mappedLabel = opt?.NativeName ?? "English";
            return $"{_osCulture.DisplayName} [{_osCulture.Name}] → {mappedLabel}";
        }
    }

    public static CultureInfo DetectHostOsCulture()
    {
        try
        {
            var ui = CultureInfo.CurrentUICulture;
            if (!string.IsNullOrWhiteSpace(ui.Name))
                return ui;
            return CultureInfo.InstalledUICulture;
        }
        catch
        {
            return CultureInfo.GetCultureInfo("en-US");
        }
    }

    /// <summary>
    /// Maps any Windows / POSIX CultureInfo (e.g. "af-ZA", "de-AT", "zh-Hans-CN", "pt-BR")
    /// to the closest supported FANZi language code, falling back cleanly to "en".
    /// </summary>
    public static string ResolveCultureToSupportedCode(CultureInfo? culture, bool allowTestHostFallback = false)
    {
        if (allowTestHostFallback && IsAutomatedRenderTestHost())
            return "en";

        if (culture is null || string.IsNullOrWhiteSpace(culture.Name))
            return "en";

        string name = culture.Name.Trim();
        string twoLetter = culture.TwoLetterISOLanguageName.Trim().ToLowerInvariant();

        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            if (name.Contains("TW", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("HK", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("MO", StringComparison.OrdinalIgnoreCase) ||
                name.Contains("Hant", StringComparison.OrdinalIgnoreCase))
                return "zh-TW";
            return "zh-CN";
        }

        return twoLetter switch
        {
            "en" => "en",
            "af" => "af",
            "zu" => "zu",
            "de" => "de",
            "fr" => "fr",
            "es" => "es",
            "pt" => "pt",
            "nl" => "nl",
            "it" => "it",
            "pl" => "pl",
            "ru" => "ru",
            "uk" => "uk",
            "tr" => "tr",
            "ar" => "ar",
            "hi" => "hi",
            "ja" => "ja",
            "ko" => "ko",
            _ => "en"
        };
    }

    public static string NormalizePreferenceCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return AutoCode;
        string trimmed = code.Trim();
        var exact = SupportedLanguages.FirstOrDefault(l => string.Equals(l.Code, trimmed, StringComparison.OrdinalIgnoreCase));
        if (exact is not null)
            return exact.Code;

        try
        {
            return ResolveCultureToSupportedCode(CultureInfo.GetCultureInfo(trimmed), allowTestHostFallback: false);
        }
        catch
        {
            return AutoCode;
        }
    }

    public void SetLanguage(string? preferenceCode, CultureInfo? overrideOsCulture = null)
    {
        if (overrideOsCulture is not null)
            _osCulture = overrideOsCulture;
        else
            _osCulture = DetectHostOsCulture();

        string normalized = NormalizePreferenceCode(preferenceCode);
        string resolved = string.Equals(normalized, AutoCode, StringComparison.OrdinalIgnoreCase)
            ? ResolveCultureToSupportedCode(_osCulture, allowTestHostFallback: overrideOsCulture is null)
            : normalized;

        bool changed = !string.Equals(_preferenceCode, normalized, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(_resolvedCode, resolved, StringComparison.OrdinalIgnoreCase)
                    || overrideOsCulture is not null;

        _preferenceCode = normalized;
        _resolvedCode = resolved;

        if (changed)
        {
            // Notify all bound properties across every open Avalonia view simultaneously
            OnPropertyChanged(string.Empty);
            LanguageChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool IsAutomatedRenderTestHost()
    {
        return !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FANZI_RENDER_TESTS"));
    }

    public string Get(string key)
    {
        if (Translations.TryGetValue(_resolvedCode, out var table) && table.TryGetValue(key, out var val))
            return val;
        if (Translations["en"].TryGetValue(key, out var fallback))
            return fallback;
        return key;
    }

    public string this[string key] => Get(key);

    // ── Strongly-Typed Bindable Properties for Compiled XAML ──────────────────
    public string AiThermalSubtitle       => Get("AiThermalSubtitle");
    public string GearButtonLabel         => Get("GearButtonLabel");
    public string StudiosButtonLabel      => Get("StudiosButtonLabel");

    // HUD Strip
    public string HudCpuTemp              => Get("HudCpuTemp");
    public string HudGpuTemp              => Get("HudGpuTemp");
    public string HudCpuLoad              => Get("HudCpuLoad");
    public string HudGpuLoad              => Get("HudGpuLoad");
    public string HudCpuFan               => Get("HudCpuFan");
    public string HudRam                  => Get("HudRam");
    public string HudHealth               => Get("HudHealth");
    public string HudProfile              => Get("HudProfile");

    // 12 Main Navigation Tabs
    public string TabDashboard            => Get("TabDashboard");
    public string TabFans                 => Get("TabFans");
    public string TabSensors              => Get("TabSensors");
    public string TabRgb                  => Get("TabRgb");
    public string TabTasks                => Get("TabTasks");
    public string TabNetwork              => Get("TabNetwork");
    public string TabPower                => Get("TabPower");
    public string TabCleaner              => Get("TabCleaner");
    public string TabTools                => Get("TabTools");
    public string TabBench                => Get("TabBench");
    public string TabAlerts               => Get("TabAlerts");
    public string TabSettings             => Get("TabSettings");

    // Dashboard & AEDi Co-Pilot
    public string AutopilotBadge          => Get("AutopilotBadge");
    public string QuietLabel              => Get("QuietLabel");
    public string BalancedLabel           => Get("BalancedLabel");
    public string CoolLabel               => Get("CoolLabel");
    public string GameModeHeader          => Get("GameModeHeader");
    public string ThermalCoachHeader      => Get("ThermalCoachHeader");
    public string CoolingFingerprintHeader=> Get("CoolingFingerprintHeader");
    public string SelfDoctorHeader        => Get("SelfDoctorHeader");
    public string QuickStartCarouselTitle => Get("QuickStartCarouselTitle");
    public string AllStudiosButton        => Get("AllStudiosButton");
    public string AediSubtitle            => Get("AediSubtitle");
    public string AediQuickClickHint      => Get("AediQuickClickHint");
    public string AediDirectRelations     => Get("AediDirectRelations");
    public string LivePulseHeader         => Get("LivePulseHeader");
    public string CloudSyncHeader         => Get("CloudSyncHeader");
    public string SignInGoogleLabel       => Get("SignInGoogleLabel");

    // Gear Dropdown & Language Controls
    public string GearHeaderTitle         => Get("GearHeaderTitle");
    public string LanguageCardTitle       => Get("LanguageCardTitle");
    public string LanguageCardSubtitle    => Get("LanguageCardSubtitle");
    public string UseSystemLanguageLabel  => Get("UseSystemLanguageLabel");
    public string EdgeAuraLabel           => Get("EdgeAuraLabel");
    public string LineSpeedLabel          => Get("LineSpeedLabel");
    public string SafetyGuardLabel        => Get("SafetyGuardLabel");
    public string AutoProfilesLabel       => Get("AutoProfilesLabel");
    public string GlobalRgbLabel          => Get("GlobalRgbLabel");
    public string CloseToTrayLabel        => Get("CloseToTrayLabel");
    public string ToastAlertsLabel        => Get("ToastAlertsLabel");
    public string SaveVaultLabel          => Get("SaveVaultLabel");
    public string AllSettingsButton       => Get("AllSettingsButton");

    // Settings Tab Cards & Child Studio Headers
    public string UpdatesCardTitle        => Get("UpdatesCardTitle");
    public string CheckNowButton          => Get("CheckNowButton");
    public string ReleaseNotesButton      => Get("ReleaseNotesButton");
    public string AutoUpdateCheckTitle    => Get("AutoUpdateCheckTitle");
    public string NotificationsCardTitle  => Get("NotificationsCardTitle");
    public string ToastNotificationsTitle => Get("ToastNotificationsTitle");
    public string AppearanceCardTitle     => Get("AppearanceCardTitle");
    public string ReduceMotionTitle       => Get("ReduceMotionTitle");
    public string NetworkTitle            => Get("NetworkTitle");
    public string PowerTitle              => Get("PowerTitle");
    public string CleanerTitle            => Get("CleanerTitle");
    public string ToolsTitle              => Get("ToolsTitle");
    public string BenchTitle              => Get("BenchTitle");
    public string TasksTitle              => Get("TasksTitle");
    public string RgbTitle                => Get("RgbTitle");
    public string FansTitle               => Get("FansTitle");
    public string SensorsTitle            => Get("SensorsTitle");

    private static Dictionary<string, string> MakeTable(
        string aiSubtitle, string gearBtn, string studiosBtn,
        string cpuTemp, string gpuTemp, string cpuLoad, string gpuLoad, string cpuFan, string ram, string health, string profile,
        string tDash, string tFans, string tSens, string tRgb, string tTasks, string tNet, string tPow, string tClean, string tTools, string tBench, string tAlerts, string tSet,
        string autopilot, string quiet, string balanced, string cool, string gameMode, string coach, string fingerprint, string doctor, string quickCarousel, string allStudios,
        string aediSub, string aediHint, string aediRel, string livePulse, string cloudSync, string signGoogle,
        string gearTitle, string langTitle, string langSub, string useSysLang, string edgeAura, string lineSpeed,
        string safetyGuard, string autoProf, string globalRgb, string closeTray, string toastAlerts, string saveVault, string allSetBtn,
        string updTitle, string checkNow, string relNotes, string autoUpd, string notifTitle, string toastTitle, string appTitle, string redMotion,
        string netTitle, string powTitle, string cleanTitle, string toolsTitle, string benchTitle, string tasksTitle, string rgbTitle, string fansTitle, string sensTitle)
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["AiThermalSubtitle"]        = aiSubtitle,
            ["GearButtonLabel"]          = gearBtn,
            ["StudiosButtonLabel"]       = studiosBtn,
            ["HudCpuTemp"]               = cpuTemp,
            ["HudGpuTemp"]               = gpuTemp,
            ["HudCpuLoad"]               = cpuLoad,
            ["HudGpuLoad"]               = gpuLoad,
            ["HudCpuFan"]                = cpuFan,
            ["HudRam"]                   = ram,
            ["HudHealth"]                = health,
            ["HudProfile"]               = profile,
            ["TabDashboard"]             = tDash,
            ["TabFans"]                  = tFans,
            ["TabSensors"]               = tSens,
            ["TabRgb"]                   = tRgb,
            ["TabTasks"]                 = tTasks,
            ["TabNetwork"]               = tNet,
            ["TabPower"]                 = tPow,
            ["TabCleaner"]               = tClean,
            ["TabTools"]                 = tTools,
            ["TabBench"]                 = tBench,
            ["TabAlerts"]                = tAlerts,
            ["TabSettings"]              = tSet,
            ["AutopilotBadge"]           = autopilot,
            ["QuietLabel"]               = quiet,
            ["BalancedLabel"]            = balanced,
            ["CoolLabel"]                = cool,
            ["GameModeHeader"]           = gameMode,
            ["ThermalCoachHeader"]       = coach,
            ["CoolingFingerprintHeader"] = fingerprint,
            ["SelfDoctorHeader"]         = doctor,
            ["QuickStartCarouselTitle"]  = quickCarousel,
            ["AllStudiosButton"]         = allStudios,
            ["AediSubtitle"]             = aediSub,
            ["AediQuickClickHint"]       = aediHint,
            ["AediDirectRelations"]      = aediRel,
            ["LivePulseHeader"]          = livePulse,
            ["CloudSyncHeader"]          = cloudSync,
            ["SignInGoogleLabel"]        = signGoogle,
            ["GearHeaderTitle"]          = gearTitle,
            ["LanguageCardTitle"]        = langTitle,
            ["LanguageCardSubtitle"]     = langSub,
            ["UseSystemLanguageLabel"]   = useSysLang,
            ["EdgeAuraLabel"]            = edgeAura,
            ["LineSpeedLabel"]           = lineSpeed,
            ["SafetyGuardLabel"]         = safetyGuard,
            ["AutoProfilesLabel"]        = autoProf,
            ["GlobalRgbLabel"]           = globalRgb,
            ["CloseToTrayLabel"]         = closeTray,
            ["ToastAlertsLabel"]         = toastAlerts,
            ["SaveVaultLabel"]           = saveVault,
            ["AllSettingsButton"]        = allSetBtn,
            ["UpdatesCardTitle"]         = updTitle,
            ["CheckNowButton"]           = checkNow,
            ["ReleaseNotesButton"]       = relNotes,
            ["AutoUpdateCheckTitle"]     = autoUpd,
            ["NotificationsCardTitle"]   = notifTitle,
            ["ToastNotificationsTitle"]  = toastTitle,
            ["AppearanceCardTitle"]      = appTitle,
            ["ReduceMotionTitle"]        = redMotion,
            ["NetworkTitle"]             = netTitle,
            ["PowerTitle"]               = powTitle,
            ["CleanerTitle"]             = cleanTitle,
            ["ToolsTitle"]               = toolsTitle,
            ["BenchTitle"]               = benchTitle,
            ["TasksTitle"]               = tasksTitle,
            ["RgbTitle"]                 = rgbTitle,
            ["FansTitle"]                = fansTitle,
            ["SensorsTitle"]             = sensTitle,
        };
    }

    private static readonly Dictionary<string, Dictionary<string, string>> Translations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = MakeTable(
            "AI THERMAL INTELLIGENCE", "Gear ▾", "Studios ▸",
            "CPU TEMP", "GPU TEMP", "CPU LOAD", "GPU LOAD", "CPU FAN", "RAM", "HEALTH", "PROFILE",
            "Dashboard", "Fans", "Sensors", "RGB", "Tasks", "Network", "Power", "Cleaner", "Tools", "Bench", "Alerts", "Settings",
            "AUTOPILOT", "Quiet", "Balanced", "Cool", "GAME MODE AI", "AI THERMAL COACH", "AEDI COOLING FINGERPRINT", "AEDI SELF-DOCTOR",
            "WHAT WOULD YOU LIKE TO DO? — SMART QUICK-START CAROUSEL", "All 27 Studios ▸",
            "CO-PILOT · SEARCH & TELEMETRY", "• Click any bullet or tab pill to automate instantly:", "↔ DIRECT TAB RELATIONS", "• LIVE PULSE", "CLOUD SYNC", "Sign in with Google",
            "GEAR MENU · LANGUAGE · OVERLAYS · AURA", "Universal Language & Region", "Auto-detects your Windows system language on launch, or switch languages live anytime with zero restart.", "Use System Language",
            "Edge Aura & Border Line", "Line Speed", "Safety Guard Armed", "Auto-Profiles", "Global Board RGB", "Close to Tray", "Toast Alerts", "Save Vault", "All Settings →",
            "Updates", "Check now", "Release notes", "Check for updates automatically", "Alerts & Notifications", "Toast notifications", "Appearance & Accessibility", "Reduce motion",
            "Network Manager & Bandwidth Limiter", "Power, Sleep & Battery Hub", "System Cleaner & Optimiser", "Tools & Maintenance Hub", "Thermal Cooling Benchmark", "Task & Process Manager", "Universal RGB Lighting Studio", "Fan & Pump Channels", "Thermal Heatmap & Live Sensors"),

        ["af"] = MakeTable(
            "KI-TERMIESE INTELLIGENSIE", "Rat ▾", "Ateljees ▸",
            "SVE-TEMP", "GVE-TEMP", "SVE-LAS", "GVE-LAS", "SVE-WAAIER", "GEHEUE", "GESONDHEID", "PROFIEL",
            "Paneelbord", "Waaiers", "Sensors", "RGB", "Take", "Netwerk", "Krag", "Skoonmaker", "Gereedskap", "Toetsbank", "Waarskuwings", "Instellings",
            "OUTOPILOOT", "Stil", "Gebalanseerd", "Koel", "SPEELMODUS-KI", "KI-TERMIESE AFRIGTER", "AEDI-VERKOELINGSVINGERAFDRUK", "AEDI-SELFDOKTER",
            "WAT WIL JY DOEN? — SLIM VINNIG-BEGIN-KARROUSEL", "Al 27 Ateljees ▸",
            "KO-PILOOT · SOEK & TELEMETRIE", "• Klik enige punt of oortjie om dadelik te outomatiseer:", "↔ DIREKTE OORTJIE-VERWANTSKAPPE", "• LEWENDIGE POLS", "WOLKSINKRONISASIE", "Meld aan met Google",
            "RATKIESLYS · TAAL · OORLEGSELS · AURA", "Universele Taal & Streek", "Bespeur jou Windows-stelseltaal outomaties of skakel lewendig oor sonder om te herbegin.", "Gebruik Stelseltaal",
            "Rand-Aura & Raamlyn", "Lynspoed", "Veiligheidswag Aktief", "Outo-Profiele", "Globale Bord-RGB", "Sluit na Stelsellaai", "Opspring-waarskuwings", "Stoor Kluis", "Alle Instellings →",
            "Opdaterings", "Kontroleer nou", "Vrystellingnotas", "Kontroleer outomaties vir opdaterings", "Waarskuwings & Kennisgewings", "Opspring-kennisgewings", "Voorkoms & Toeganklikheid", "Verminder beweging",
            "Netwerkbestuurder & Bandwydtebeperker", "Krag-, Slaap- & Batterykern", "Stelselskoonmaker & Optimiseerder", "Gereedskap- & Instandhoudingskern", "Termiese Verkoelingstoetsbank", "Taak- & Prosesbestuurder", "Universele RGB-Beligtingsateljee", "Waaier- & Pompkanale", "Termiese Hittekaart & Sensors"),

        ["zu"] = MakeTable(
            "UBUHLAKANI BOKUSHISA BE-AI", "Igiya ▾", "Izitudiyo ▸",
            "UKUSHISA CPU", "UKUSHISA GPU", "UMTHWALO CPU", "UMTHWALO GPU", "IFENI CPU", "I-RAM", "IMPILO", "IPHROFAYELA",
            "Ideshibhodi", "Amafen", "Izinzwa", "I-RGB", "Imisebenzi", "Inethiwekhi", "Amandla", "Isihlanzi", "Amathuluzi", "Ukuhlola", "Izexwayiso", "Izilungiselelo",
            "I-AUTOPILOT", "Thula", "Ibhalansi", "Phola", "IMODI YOMDLALO AI", "UMQEQESHI WOKUSHISA AI", "UPHAWU LOKUPHOLISA AEDI", "UDODKOTELA AEDI",
            "UFUNA UKWENZANI? — UKUQALA OKUSHESHAYO", "Zonke Izitudiyo 27 ▸",
            "UMSIZI · SESHA & ITHELEMETRI", "• Chofoza noma yiliphi iphoyinti ukuze uzihambisele:", "↔ UKUXHUMANA KWAMATHEBHU", "• UKUSHAYA BUKHOMA", "IFU LE-SYNC", "Ngena nge-Google",
            "IMENYU YEGIYA · ULIMI · I-AURA", "Ulimi Lomhlaba Wonke", "Ibona ulimi lwesistimu yakho ye-Windows ngokuzenzakalelayo noma ushintshe ulimi ngokushesha.", "Sebenzisa Ulimi Lwesistimu",
            "Ukukhanya Komngcele", "Isivinini Somugqa", "Unogada Wokuphepha", "Amaphrofayela Ozenzakalelayo", "I-RGB Yebhodi Yonke", "Vala ku-Tray", "Izexwayiso Ze-Toast", "Gcina i-Vault", "Zonke Izilungiselelo →",
            "Izibuyekezo", "Hlola manje", "Amanothi okukhishwa", "Hlola izibuyekezo ngokuzenzakalelayo", "Izexwayiso Nezaziso", "Izaziso ze-Toast", "Ukubukeka Nokufinyeleleka", "Nciphisa ukunyakaza",
            "Umphathi Wenethiwekhi", "Amandla Nokulala", "Isihlanzi Sesistimu", "Isikhungo Samathuluzi", "Ukuhlolwa Kokupholisa", "Umphathi Wemisebenzi", "Isitudiyo Se-RGB", "Iziteshi Zamafeni", "Imephu Yokushisa"),

        ["de"] = MakeTable(
            "KI-THERMALINTELLIGENZ", "Menü ▾", "Studios ▸",
            "CPU-TEMP", "GPU-TEMP", "CPU-LAST", "GPU-LAST", "CPU-LÜFTER", "RAM", "ZUSTAND", "PROFIL",
            "Übersicht", "Lüfter", "Sensoren", "RGB", "Prozesse", "Netzwerk", "Energie", "Reiniger", "Werkzeuge", "Benchmark", "Warnungen", "Einstellungen",
            "AUTOPILOT", "Leise", "Ausgewogen", "Kühl", "SPIELMODUS-KI", "KI-THERMAL-COACH", "AEDI-KÜHLPROFIL", "AEDI-SELBSTDIAGNOSE",
            "WAS MÖCHTEN SIE TUN? — SCHNELLSTART-KARUSSELL", "Alle 27 Studios ▸",
            "CO-PILOT · SUCHE & TELEMETRIE", "• Klicken Sie für sofortige 1-Klick-Automatisierung:", "↔ DIREKTE TAB-VERKNÜPFUNGEN", "• LIVE-PULS", "CLOUD-SYNC", "Mit Google anmelden",
            "SCHNELLMENÜ · SPRACHE · OVERLAYS · AURA", "Universelle Sprache & Region", "Erkennt automatisch Ihre Windows-Systemsprache oder wechselt sofort ohne Neustart.", "Systemsprache verwenden",
            "Rand-Aura & Rahmenlinie", "Linientempo", "Schutzwächter aktiv", "Auto-Profile", "Globales Board-RGB", "In Tray minimieren", "Toast-Warnungen", "Tresor speichern", "Alle Einstellungen →",
            "Updates", "Jetzt prüfen", "Versionshinweise", "Automatisch nach Updates suchen", "Warnungen & Benachrichtigungen", "Popup-Benachrichtigungen", "Darstellung & Barrierefreiheit", "Bewegung reduzieren",
            "Netzwerk-Manager & Bandbreitenbegrenzer", "Energie-, Ruhe- & Akku-Zentrale", "Systemreiniger & Optimierer", "Werkzeug- & Wartungszentrale", "Thermischer Kühlungs-Benchmark", "Task- & Prozess-Manager", "Universelles RGB-Studio", "Lüfter- & Pumpenkanäle", "Thermische Heatmap & Sensoren"),

        ["fr"] = MakeTable(
            "INTELLIGENCE THERMIQUE IA", "Options ▾", "Studios ▸",
            "TEMP CPU", "TEMP GPU", "CHARGE CPU", "CHARGE GPU", "VENTILO CPU", "RAM", "SANTÉ", "PROFIL",
            "Tableau", "Ventilos", "Capteurs", "RGB", "Tâches", "Réseau", "Énergie", "Nettoyeur", "Outils", "Bench", "Alertes", "Paramètres",
            "AUTOPILOTE", "Silencieux", "Équilibré", "Frais", "IA MODE JEU", "COACH THERMIQUE IA", "EMPREINTE THERMIQUE AEDI", "AUTO-DIAGNOSTIC AEDI",
            "QUE SOUHAITEZ-VOUS FAIRE ? — CARROUSEL RAPIDE", "Les 27 Studios ▸",
            "COPILOTE · RECHERCHE & TÉLÉMÉTRIE", "• Cliquez sur une puce pour automatiser instantanément :", "↔ RELATIONS DIRECTES", "• POULS EN DIRECT", "SYNC CLOUD", "Connexion Google",
            "MENU RAPIDE · LANGUE · OVERLAYS · AURA", "Langue Universelle & Région", "Détecte automatiquement la langue Windows ou change instantanément sans redémarrage.", "Langue du système",
            "Aura & Bordure lumineuse", "Vitesse ligne", "Garde sécurité actif", "Profils auto", "RGB carte globale", "Réduire en zone notif", "Alertes Toast", "Sauver coffre", "Tous les paramètres →",
            "Mises à jour", "Vérifier", "Notes de version", "Vérifier automatiquement les mises à jour", "Alertes et notifications", "Notifications contextuelles", "Apparence et accessibilité", "Réduire les animations",
            "Gestionnaire Réseau & Limiteur", "Énergie, Veille & Batterie", "Nettoyeur & Optimiseur Système", "Centre d'Outils & Maintenance", "Benchmark Thermique", "Gestionnaire des Tâches", "Studio RGB Universel", "Canaux Ventilos & Pompes", "Carte Thermique & Capteurs"),

        ["es"] = MakeTable(
            "INTELIGENCIA TÉRMICA IA", "Ajustes ▾", "Estudios ▸",
            "TEMP CPU", "TEMP GPU", "CARGA CPU", "CARGA GPU", "VENT. CPU", "RAM", "SALUD", "PERFIL",
            "Panel", "Ventiladores", "Sensores", "RGB", "Tareas", "Red", "Energía", "Limpiador", "Herramientas", "Bench", "Alertas", "Ajustes",
            "AUTOPILOTO", "Silencio", "Equilibrado", "Fresco", "MODO JUEGO IA", "ENTRENADOR TÉRMICO IA", "HUELLA DE ENFRIAMIENTO AEDI", "AUTODIAGNÓSTICO AEDI",
            "¿QUÉ TE GUSTARÍA HACER? — CARRUSEL DE INICIO RÁPIDO", "Los 27 Estudios ▸",
            "COPILOTO · BÚSQUEDA Y TELEMETRÍA", "• Haz clic en cualquier punto para automatizar al instante:", "↔ RELACIONES DIRECTAS", "• PULSO EN VIVO", "SINC. EN LA NUBE", "Iniciar con Google",
            "MENÚ RÁPIDO · IDIOMA · SUPERPOSICIONES · AURA", "Idioma Universal y Región", "Detecta automáticamente el idioma de Windows o cámbialo en vivo sin reiniciar.", "Usar idioma del sistema",
            "Aura de borde y línea", "Velocidad", "Guardia de seguridad", "Perfiles auto", "RGB global placa", "Cerrar a bandeja", "Alertas emergentes", "Guardar bóveda", "Todos los ajustes →",
            "Actualizaciones", "Comprobar ahora", "Notas de versión", "Buscar actualizaciones automáticamente", "Alertas y notificaciones", "Notificaciones emergentes", "Apariencia y accesibilidad", "Reducir movimiento",
            "Gestor de Red y Limitador", "Energía, Suspensión y Batería", "Limpiador y Optimizador del Sistema", "Centro de Herramientas y Mantenimiento", "Benchmark Térmico", "Administrador de Tareas", "Estudio RGB Universal", "Canales de Ventiladores y Bombas", "Mapa de Calor y Sensores"),

        ["pt"] = MakeTable(
            "INTELIGÊNCIA TÉRMICA IA", "Menu ▾", "Estúdios ▸",
            "TEMP CPU", "TEMP GPU", "CARGA CPU", "CARGA GPU", "COOLER CPU", "RAM", "SAÚDE", "PERFIL",
            "Painel", "Ventoinhas", "Sensores", "RGB", "Tarefas", "Rede", "Energia", "Limpeza", "Ferramentas", "Bench", "Alertas", "Definições",
            "AUTOPILOTO", "Silencioso", "Equilibrado", "Frio", "MODO JOGO IA", "TREINADOR TÉRMICO IA", "ASSINATURA TÉRMICA AEDI", "AUTODIAGNÓSTICO AEDI",
            "O QUE DESEJA FAZER? — CARROSSEL DE AÇÃO RÁPIDA", "Todos os 27 Estúdios ▸",
            "COPILOTO · PESQUISA E TELEMETRIA", "• Clique num item para automatizar com 1 clique:", "↔ RELAÇÕES DIRETAS", "• PULSO AO VIVO", "NUVEM SYNC", "Entrar com Google",
            "MENU RÁPIDO · IDIOMA · OVERLAYS · AURA", "Idioma Universal e Região", "Deteta automaticamente o idioma do Windows ou altera ao vivo sem reiniciar.", "Usar idioma do sistema",
            "Aura e Linha da Borda", "Velocidade", "Guarda de Segurança", "Perfis Auto", "RGB Global da Placa", "Fechar na Bandeja", "Alertas Toast", "Salvar Cofre", "Todas as Definições →",
            "Atualizações", "Verificar agora", "Notas de versão", "Verificar atualizações automaticamente", "Alertas e Notificações", "Notificações pop-up", "Aparência e Acessibilidade", "Reduzir movimento",
            "Gestor de Rede e Limitador", "Energia, Suspensão e Bateria", "Limpador e Otimizador do Sistema", "Central de Ferramentas e Manutenção", "Benchmark Térmico", "Gestor de Tarefas", "Estúdio RGB Universal", "Canais de Ventoinhas e Bombas", "Mapa Térmico e Sensores"),

        ["nl"] = MakeTable(
            "AI THERMISCHE INTELLIGENTIE", "Opties ▾", "Studio's ▸",
            "CPU-TEMP", "GPU-TEMP", "CPU-LAST", "GPU-LAST", "CPU-FAN", "RAM", "GEZONDHEID", "PROFIEL",
            "Overzicht", "Ventilatoren", "Sensoren", "RGB", "Taken", "Netwerk", "Energie", "Opschoner", "Hulpmiddelen", "Bench", "Meldingen", "Instellingen",
            "AUTOPILOOT", "Stil", "Gebalanceerd", "Koel", "GAMEMODUS-AI", "AI THERMISCHE COACH", "AEDI KOELPROFIEL", "AEDI ZELFDIAGNOSE",
            "WAT WILT U DOEN? — SNELSTART-CARROUSEL", "Alle 27 Studio's ▸",
            "CO-PILOOT · ZOEKEN & TELEMETRIE", "• Klik op een actie om direct te automatiseren:", "↔ DIRECTE TAB-RELATIES", "• LIVE HARTSLAG", "CLOUDSYNC", "Inloggen met Google",
            "SNELMENU · TAAL · OVERLAYS · AURA", "Universele Taal & Regio", "Detecteert automatisch uw Windows-systeemtaal of wissel direct zonder herstart.", "Systeemtaal gebruiken",
            "Rand-Aura & Kaderlijn", "Lijnsnelheid", "Veiligheidswacht actief", "Auto-Profielen", "Globaal Bord-RGB", "Sluiten naar systeemvak", "Toast-meldingen", "Kluis opslaan", "Alle Instellingen →",
            "Updates", "Nu controleren", "Release-opmerkingen", "Automatisch op updates controleren", "Waarschuwingen & Meldingen", "Pop-upmeldingen", "Weergave & Toegankelijkheid", "Beweging verminderen",
            "Netwerkbeheer & Bandbreedtelimiter", "Energie, Slaapstand & Batterij", "Systeemopschoner & Optimalisatie", "Onderhouds- & Gereedschapscentrum", "Thermische Benchmark", "Taak- & Procesbeheer", "Universele RGB-Studio", "Ventilator- & Pompkanalen", "Thermische Heatmap & Sensoren"),

        ["it"] = MakeTable(
            "INTELLIGENZA TERMICA IA", "Menu ▾", "Studi ▸",
            "TEMP CPU", "TEMP GPU", "CARICO CPU", "CARICO GPU", "VENTOLA CPU", "RAM", "SALUTE", "PROFILO",
            "Cruscotto", "Ventole", "Sensori", "RGB", "Processi", "Rete", "Energia", "Pulizia", "Strumenti", "Bench", "Avvisi", "Impostazioni",
            "AUTOPILOTA", "Silenzioso", "Bilanciato", "Fresco", "MODALITÀ GIOCO IA", "COACH TERMICO IA", "IMPRONTA RAFFREDDAMENTO AEDI", "AUTODIAGNOSI AEDI",
            "COSA VUOI FARE? — CAROSELLO AVVIO RAPIDO", "Tutti i 27 Studi ▸",
            "COPILOTA · RICERCA E TELEMETRIA", "• Clicca un punto per automatizzare subito:", "↔ RELAZIONI DIRETTE", "• IMPULSO LIVE", "CLOUD SYNC", "Accedi con Google",
            "MENU RAPIDO · LINGUA · OVERLAY · AURA", "Lingua Universale e Regione", "Rileva automaticamente la lingua di Windows o cambia subito senza riavvio.", "Usa lingua di sistema",
            "Aura bordo e linea", "Velocità linea", "Protezione attiva", "Profili auto", "RGB globale scheda", "Chiudi nel vassoio", "Avvisi Toast", "Salva cassaforte", "Tutte le impostazioni →",
            "Aggiornamenti", "Controlla ora", "Note di rilascio", "Controlla aggiornamenti automaticamente", "Avvisi e notifiche", "Notifiche a comparsa", "Aspetto e accessibilità", "Riduci movimento",
            "Gestione Rete e Limitatore", "Energia, Sospensione e Batteria", "Pulizia e Ottimizzazione Sistema", "Centro Strumenti e Manutenzione", "Benchmark Termico", "Gestione Attività", "Studio RGB Universale", "Canali Ventole e Pompe", "Mappa Termica e Sensori"),

        ["pl"] = MakeTable(
            "INTELIGENCJA TERMICZNA AI", "Opcje ▾", "Studia ▸",
            "TEMP CPU", "TEMP GPU", "OBCIĄŻ. CPU", "OBCIĄŻ. GPU", "WENT. CPU", "RAM", "ZDROWIE", "PROFIL",
            "Pulpit", "Wentylatory", "Czujniki", "RGB", "Procesy", "Sieć", "Zasilanie", "Czyszczenie", "Narzędzia", "Bench", "Alerty", "Ustawienia",
            "AUTOPILOT", "Cichy", "Zrównoważony", "Chłodny", "TRYB GRY AI", "TRENER TERMICZNY AI", "PROFIL CHŁODZENIA AEDI", "AUTODIAGNOSTYKA AEDI",
            "CO CHCESZ ZROBIĆ? — SZYBKI START", "Wszystkie 27 Studiów ▸",
            "KOPILOT · SZUKAJ I TELEMETRIA", "• Kliknij element, aby zautomatyzować jednym kliknięciem:", "↔ POWIĄZANIA ZAKŁADEK", "• PULS NA ŻYWO", "CHMURA SYNC", "Zaloguj przez Google",
            "SZYBKIE MENU · JĘZYK · NAKŁADKI · AURA", "Uniwersalny Język i Region", "Automatycznie wykrywa język systemu Windows lub przełącza na żywo bez restartu.", "Użyj języka systemu",
            "Aura krawędzi i linia", "Szybkość linii", "Strażnik bezpieczeństwa", "Auto-profile", "Globalne RGB płyty", "Zamknij do zasobnika", "Powiadomienia Toast", "Zapisz sejf", "Wszystkie ustawienia →",
            "Aktualizacje", "Sprawdź teraz", "Informacje o wydaniu", "Sprawdzaj aktualizacje automatycznie", "Alerty i powiadomienia", "Wyskakujące powiadomienia", "Wygląd i dostępność", "Ogranicz animacje",
            "Menedżer Sieci i Limiter", "Zasilanie, Uśpienie i Bateria", "Czyszczenie i Optymalizacja", "Centrum Narzędzi i Konserwacji", "Benchmark Termiczny", "Menedżer Zadań", "Uniwersalne Studio RGB", "Kanały Wentylatorów i Pomp", "Mapa Ciepła i Czujniki"),

        ["ru"] = MakeTable(
            "ИИ-ТЕРМАЛЬНЫЙ ИНТЕЛЛЕКТ", "Меню ▾", "Студии ▸",
            "ТЕМП ЦП", "ТЕМП ГП", "НАГР. ЦП", "НАГР. ГП", "КУЛЕР ЦП", "ОЗУ", "ЗДОРОВЬЕ", "ПРОФИЛЬ",
            "Обзор", "Кулеры", "Датчики", "RGB", "Задачи", "Сеть", "Питание", "Очистка", "Утилиты", "Тест", "Тревоги", "Настройки",
            "АВТОПИЛОТ", "Тихий", "Баланс", "Холод", "ИГРОВОЙ ИИ", "ТЕРМО-ТРЕНЕР ИИ", "ПРОФИЛЬ ОХЛАЖДЕНИЯ AEDI", "САМОДИАГНОСТИКА AEDI",
            "ЧТО ВЫ ХОТИТЕ СДЕЛАТЬ? — БЫСТРЫЙ СТАРТ", "Все 27 студий ▸",
            "КОПИЛОТ · ПОИСК И ТЕЛЕМЕТРИЯ", "• Нажмите на пункт для мгновенной автоматизации:", "↔ СВЯЗАННЫЕ ВКЛАДКИ", "• ПУЛЬС ПК", "ОБЛАКО SYNC", "Войти через Google",
            "БЫСТРОЕ МЕНЮ · ЯЗЫК · ОВЕРЛЕЙ · АУРА", "Язык интерфейса и регион", "Автоматически определяет язык Windows или мгновенно меняет его без перезапуска.", "Язык системы",
            "Свечение рамки и контур", "Скорость линии", "Защита активна", "Авто-профили", "Общая RGB платы", "Свернуть в трей", "Всплывающие уведомления", "Сохранить сейф", "Все настройки →",
            "Обновления", "Проверить", "Список изменений", "Проверять обновления автоматически", "Оповещения и уведомления", "Всплывающие оповещения", "Внешний вид и доступность", "Уменьшить анимацию",
            "Сетевой менеджер и лимитер", "Питание, сон и батарея", "Очистка и оптимизация системы", "Центр утилит и обслуживания", "Тест охлаждения", "Диспетчер задач", "Универсальная RGB-студия", "Каналы кулеров и помп", "Тепловая карта и датчики"),

        ["uk"] = MakeTable(
            "ШІ-ТЕРМАЛЬНИЙ ІНТЕЛЕКТ", "Меню ▾", "Студії ▸",
            "ТЕМП ЦП", "ТЕМП ГП", "НАВАНТ. ЦП", "НАВАНТ. ГП", "КУЛЕР ЦП", "ОЗП", "ЗДОРОВ'Я", "ПРОФІЛЬ",
            "Огляд", "Кулери", "Датчики", "RGB", "Задачі", "Мережа", "Живлення", "Очищення", "Інструменти", "Тест", "Сповіщення", "Налаштування",
            "АВТОПІЛОТ", "Тихий", "Баланс", "Холод", "ІГРОВИЙ ШІ", "ТЕРМО-ТРЕНЕР ШІ", "ПРОФІЛЬ ОХОЛОДЖЕННЯ AEDI", "САМОДІАГНОСТИКА AEDI",
            "ЩО ВИ БАЖАЄТЕ ЗРОБИТИ? — ШВИДКИЙ СТАРТ", "Усі 27 студій ▸",
            "КОПІЛОТ · ПОШУК І ТЕЛЕМЕТРІЯ", "• Натисніть пункт для миттєвої автоматизації:", "↔ ПОВ'ЯЗАНІ ВКЛАДКИ", "• ПУЛЬС НАЖИВО", "ХМАРНА СИНХР.", "Увійти через Google",
            "ШВИДКЕ МЕНЮ · МОВА · ОВЕРЛЕЙ · АУРА", "Універсальна мова та регіон", "Автоматично визначає системну мову Windows або змінює її без перезапуску.", "Мова системи",
            "Сяйво рамки та лінія", "Швидкість лінії", "Захист активний", "Авто-профілі", "Глобальне RGB плати", "Згортати в трей", "Спливаючі сповіщення", "Зберегти сховище", "Усі налаштування →",
            "Оновлення", "Перевірити", "Примітки до випуску", "Автоматично перевіряти оновлення", "Оповіщення та сповіщення", "Спливаючі оповіщення", "Вигляд і доступність", "Зменшити рух",
            "Мережевий менеджер і лімітер", "Живлення, сон та батарея", "Очищення та оптимізація", "Центр інструментів і сервісу", "Тест охолодження", "Диспетчер задач", "Універсальна RGB-студія", "Канали кулерів і помп", "Теплова карта і датчики"),

        ["tr"] = MakeTable(
            "YAPAY ZEKA TERMAL ZEKA", "Ayarlar ▾", "Stüdyolar ▸",
            "CPU SICAK.", "GPU SICAK.", "CPU YÜKÜ", "GPU YÜKÜ", "CPU FANI", "RAM", "SAĞLIK", "PROFİL",
            "Panel", "Fanlar", "Sensörler", "RGB", "Görevler", "Ağ", "Güç", "Temizleyici", "Araçlar", "Test", "Uyarılar", "Ayarlar",
            "OTOPİLOT", "Sessiz", "Dengeli", "Serin", "OYUN MODU YZ", "YZ TERMAL KOÇ", "AEDI SOĞUTMA İZİ", "AEDI OTO-DOKTOR",
            "NE YAPMAK İSTERSİNİZ? — HIZLI BAŞLANGIÇ", "Tüm 27 Stüdyo ▸",
            "YARDIMCI PİLOT · ARAMA VE TELEMETRİ", "• Anında otomasyon için bir maddeye tıklayın:", "↔ DOĞRUDAN SEKME BAĞLANTILARI", "• CANLI NABIZ", "BULUT EŞİTLEME", "Google ile Giriş",
            "HIZLI MENÜ · DİL · KAPLAMALAR · AURA", "Evrensel Dil ve Bölge", "Windows sistem dilinizi otomatik algılar veya yeniden başlatmadan anında değiştirir.", "Sistem Dilini Kullan",
            "Kenar Aurası ve Çerçeve", "Çizgi Hızı", "Güvenlik Koruması", "Oto-Profiller", "Genel Anakart RGB", "Tepsiye Küçült", "Anlık Bildirimler", "Kasayı Kaydet", "Tüm Ayarlar →",
            "Güncellemeler", "Şimdi denetle", "Sürüm notları", "Güncellemeleri otomatik denetle", "Uyarılar ve Bildirimler", "Açılır bildirimler", "Görünüm ve Erişilebilirlik", "Hareketi azalt",
            "Ağ Yöneticisi ve Hız Sınırlayıcı", "Güç, Uyku ve Pil Merkezi", "Sistem Temizleyici ve Optimize Edici", "Araçlar ve Bakım Merkezi", "Termal Soğutma Testi", "Görev Yöneticisi", "Evrensel RGB Stüdyosu", "Fan ve Pompa Kanalları", "Termal Isı Haritası"),

        ["ar"] = MakeTable(
            "الذكاء الحراري بالذكاء الاصطناعي", "الإعدادات ▾", "الاستوديوهات ▸",
            "حرارة المعالج", "حرارة الرسوميات", "حمل المعالج", "حمل الرسوميات", "مروحة المعالج", "الذاكرة", "الصحة", "الملف",
            "لوحة التحكم", "المراوح", "المستشعرات", "إضاءة RGB", "المهام", "الشبكة", "الطاقة", "المنظف", "الأدوات", "الاختبار", "التنبيهات", "الإعدادات",
            "الطيار الآلي", "هادئ", "متوازن", "بارد", "وضع الألعاب الذكي", "المدرب الحراري الذكي", "بصمة التبريد AEDI", "الفحص الذاتي AEDI",
            "ماذا تريد أن تفعل؟ — التشغيل السريع الذكي", "جميع الاستوديوهات 27 ▸",
            "المساعد الذكي · البحث والقياس", "• انقر على أي عنصر للتنفيذ التلقائي الفوري:", "↔ روابط التبويبات المباشرة", "• النبض المباشر", "المزامنة السحابية", "تسجيل الدخول عبر Google",
            "القائمة السريعة · اللغة · الهالة", "اللغة العالمية والمنطقة", "يكتشف لغة نظام Windows تلقائياً أو يبدل اللغة فوراً بدون إعادة تشغيل.", "استخدام لغة النظام",
            "هالة الحافة وخط الإطار", "سرعة الخط", "حارس الأمان مفعل", "ملفات تلقائية", "إضاءة اللوحة الشاملة", "إغلاق إلى الشريط", "تنبيهات فورية", "حفظ الخزنة", "كل الإعدادات ←",
            "التحديثات", "تحقق الآن", "ملاحظات الإصدار", "التحقق التلقائي من التحديثات", "التنبيهات والإشعارات", "الإشعارات المنبثقة", "المظهر وإمكانية الوصول", "تقليل الحركة",
            "مدير الشبكة ومحدد السرعة", "مركز الطاقة والسكون والبطارية", "منظف ومحسن النظام", "مركز الأدوات والصيانة", "اختبار التبريد الحراري", "مدير المهام والعمليات", "استوديو RGB الشامل", "قنوات المراوح والمضخات", "الخريطة الحرارية والمستشعرات"),

        ["hi"] = MakeTable(
            "AI थर्मल इंटेलिजेंस", "सेटिंग्स ▾", "स्टूडियो ▸",
            "CPU तापमान", "GPU तापमान", "CPU लोड", "GPU लोड", "CPU फैन", "RAM", "स्वास्थ्य", "प्रोफ़ाइल",
            "डैशबोर्ड", "पंखे", "सेंसर", "RGB", "कार्य", "नेटवर्क", "पावर", "क्लीनर", "टूल्स", "बेंच", "अलर्ट", "सेटिंग्स",
            "ऑटोपायलट", "शांत", "संतुलित", "ठंडा", "गेम मोड AI", "AI थर्मल कोच", "AEDI कूलिंग फ़िंगरप्रिंट", "AEDI सेल्फ़-डॉक्टर",
            "आप क्या करना चाहेंगे? — स्मार्ट क्विक-स्टार्ट", "सभी 27 स्टूडियो ▸",
            "को-पायलट · खोज और टेलीमेट्री", "• तुरंत ऑटोमेशन के लिए किसी भी विकल्प पर क्लिक करें:", "↔ सीधा टैब संबंध", "• लाइव पल्स", "क्लाउड सिंक", "Google से साइन इन करें",
            "क्विक मेनू · भाषा · ओवरले · ऑरा", "यूनिवर्सल भाषा और क्षेत्र", "Windows सिस्टम भाषा स्वतः पहचानता है या बिना रीस्टार्ट तुरंत भाषा बदलें।", "सिस्टम भाषा चुनें",
            "बॉर्डर ऑरा और लाइन", "लाइन गति", "सेफ़्टी गार्ड सक्रिय", "ऑटो-प्रोफ़ाइल", "ग्लोबल बोर्ड RGB", "ट्रे में बंद करें", "टोस्ट अलर्ट", "वॉल्ट सहेजें", "सभी सेटिंग्स →",
            "अपडेट्स", "अभी जांचें", "रिलीज़ नोट्स", "स्वचालित रूप से अपडेट जांचें", "अलर्ट और सूचनाएं", "पॉप-अप सूचनाएं", "दिखावट और पहुंच", "मोशन कम करें",
            "नेटवर्क मैनेजर और बैंडविड्थ लिमिटर", "पावर, स्लीप और बैटरी हब", "सिस्टम क्लीनर और ऑप्टिमाइज़र", "टूल्स और मेंटेनेंस हब", "थर्मल कूलिंग बेंचमार्क", "टास्क और प्रोसेस मैनेजर", "यूनिवर्सल RGB स्टूडियो", "फैन और पंप चैनल", "थर्मल हीटमैप और सेंसर"),

        ["zh-CN"] = MakeTable(
            "AI 智能散热与硬件中枢", "快捷设置 ▾", "工作室 ▸",
            "CPU 温度", "GPU 温度", "CPU 负载", "GPU 负载", "CPU 风扇", "内存", "健康度", "配置方案",
            "仪表盘", "风扇", "传感器", "RGB 灯效", "任务", "网络", "电源", "清理", "工具箱", "烤机测试", "警报", "设置",
            "AI 自动驾驶", "静音", "均衡", "强冷", "AI 游戏模式", "AI 散热教练", "AEDI 散热指纹", "AEDI 自检医生",
            "您想执行什么操作？— 智能一键轮播", "全部 27 个工作室 ▸",
            "AI 副驾驶 · 搜索与遥测", "• 点击任意条目即可一键自动执行：", "↔ 跨页快捷联动", "• 实时脉搏", "云端同步", "使用 Google 登录",
            "快捷齿轮 · 多语言 · 悬浮球 · 光环", "全球多语言与区域设置", "启动时自动识别 Windows 系统语言，也可随时免重启实时切换语言。", "使用系统语言",
            "边缘光环与流光边框", "流光速度", "硬件安全卫士", "游戏自动切换", "全主板 RGB 同步", "关闭至托盘", "弹窗提醒", "保存配置库", "全部设置 →",
            "版本更新", "立即检查", "更新日志", "自动检查新版本更新", "警报与通知", "桌面弹窗通知", "外观与无障碍", "减少动态动画",
            "网络管家与进程限速器", "电源、睡眠与电池中心", "系统深度清理与内存优化", "全能维护工具箱", "散热效能基准测试", "任务与进程管理器", "全品牌 RGB 灯效工作室", "风扇与水冷泵通道", "核心热力图与实时传感器"),

        ["zh-TW"] = MakeTable(
            "AI 智慧散熱與硬體中樞", "捷徑設定 ▾", "工作室 ▸",
            "CPU 溫度", "GPU 溫度", "CPU 負載", "GPU 負載", "CPU 風扇", "記憶體", "健康度", "設定檔",
            "儀表板", "風扇", "感測器", "RGB 燈效", "工作", "網路", "電源", "清理", "工具箱", "壓力測試", "警報", "設定",
            "AI 自動駕駛", "靜音", "平衡", "強冷", "AI 遊戲模式", "AI 散熱教練", "AEDI 散熱指紋", "AEDI 自我診斷",
            "您想執行什麼操作？— 智慧一鍵輪播", "全部 27 個工作室 ▸",
            "AI 副駕駛 · 搜尋與遙測", "• 點擊任意項目即可一鍵自動執行：", "↔ 跨分頁快速連動", "• 即時脈搏", "雲端同步", "使用 Google 登入",
            "快速選單 · 多語言 · 懸浮球 · 光環", "全球多語言與地區設定", "啟動時自動偵測 Windows 系統語言，亦可隨時免重啟即時切換語言。", "使用系統語言",
            "邊緣光環與流光邊框", "流光速度", "硬體安全防護", "自動設定檔", "全主機板 RGB 同步", "關閉至系統列", "彈出通知", "儲存設定庫", "所有設定 →",
            "軟體更新", "立即檢查", "發行說明", "自動檢查更新", "警報與通知", "快顯通知", "外觀與協助工具", "減少動態效果",
            "網路管理與頻寬限制器", "電源、睡眠與電池中心", "系統清理與最佳化", "全方位維護工具箱", "散熱基準測試", "工作與處理程序管理", "通用 RGB 燈效工作室", "風扇與水冷幫浦通道", "核心熱力圖與即時感測器"),

        ["ja"] = MakeTable(
            "AI サーマルインテリジェンス", "設定メニュー ▾", "スタジオ ▸",
            "CPU 温度", "GPU 温度", "CPU 負荷", "GPU 負荷", "CPU ファン", "メモリ", "健全性", "プロファイル",
            "ダッシュボード", "ファン", "センサー", "RGB", "タスク", "ネットワーク", "電源", "クリーナー", "ツール", "ベンチ", "アラート", "設定",
            "オートパイロット", "静音", "バランス", "冷却優先", "ゲームモード AI", "AI サーマルコーチ", "AEDI 冷却特性学習", "AEDI セルフ診断",
            "クイックスタート — ワンクリック自動操作", "全27スタジオ ▸",
            "AI コパイロット · 検索＆テレメトリ", "• 項目をクリックすると即座に自動実行します：", "↔ タブ間ダイレクト連携", "• ライブパルス", "クラウド同期", "Google でログイン",
            "クイック設定 · 言語 · オーバーレイ · オーラ", "ユニバーサル言語＆地域設定", "Windows のシステム言語を自動検出し、再起動なしで即座に切り替えられます。", "システム言語を使用",
            "エッジオーラ＆枠ライン", "ライン速度", "セーフティガード", "自動プロファイル", "全ボード RGB 同期", "トレイに格納", "トースト通知", "Vault 保存", "すべての設定 →",
            "アップデート", "今すぐ確認", "リリースノート", "アップデートを自動的に確認する", "アラートと通知", "ポップアップ通知", "外観とアクセシビリティ", "視差・動きを減らす",
            "ネットワーク管理＆帯域リミッター", "電源・スリープ・バッテリー管理", "システムクリーナー＆メモリ最適化", "メンテナンス＆ツールハブ", "冷却サーマルベンチマーク", "タスク＆プロセスマネージャー", "ユニバーサル RGB スタジオ", "ファン＆ポンプ制御", "サーマルヒートマップ＆センサー"),

        ["ko"] = MakeTable(
            "AI 써멀 인텔리전스", "빠른 설정 ▾", "스튜디오 ▸",
            "CPU 온도", "GPU 온도", "CPU 부하", "GPU 부하", "CPU 팬", "메모리", "시스템 건강", "프로필",
            "대시보드", "팬 제어", "센서", "RGB 조명", "작업 관리", "네트워크", "전원", "클리너", "도구함", "벤치마크", "알림", "설정",
            "오토파일럿", "저소음", "균형", "강력 냉각", "게임 모드 AI", "AI 써멀 코치", "AEDI 쿨링 지문", "AEDI 자가 진단",
            "무엇을 하시겠습니까? — 스마트 원클릭 캐러셀", "전체 27개 스튜디오 ▸",
            "AI 코파일럿 · 검색 및 텔레메트리", "• 항목을 클릭하면 즉시 자동 실행됩니다:", "↔ 탭 간 빠른 연동", "• 실시간 펄스", "클라우드 동기화", "Google 로그인",
            "기어 메뉴 · 다국어 · 오버레이 · 오라", "유니버설 언어 및 지역", "Windows 시스템 언어를 자동 감지하며 재시작 없이 즉시 언어를 전환합니다.", "시스템 언어 사용",
            "엣지 오라 및 테두리 라인", "라인 속도", "안전 가드 작동", "자동 프로필", "전체 보드 RGB 동기화", "트레이로 닫기", "토스트 알림", "보관함 저장", "모든 설정 →",
            "업데이트", "지금 확인", "릴리스 노트", "자동으로 업데이트 확인", "경고 및 알림", "팝업 알림", "모양 및 접근성", "모션 줄이기",
            "네트워크 관리자 및 속도 제한기", "전원, 절전 및 배터리 허브", "시스템 클리너 및 최적화", "도구 및 유지보수 허브", "써멀 쿨링 벤치마크", "작업 및 프로세스 관리자", "유니버설 RGB 스튜디오", "팬 및 펌프 채널", "써멀 히트맵 및 센서"),
    };
}
