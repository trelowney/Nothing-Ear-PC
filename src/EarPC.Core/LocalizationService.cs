using System.Globalization;

namespace EarPC.Bluetooth;

/// <summary>
/// Lightweight key-based localization catalog, English unless another language is chosen,
/// with English fallback for notifications, tray menus, and update status copy.
/// </summary>
public static class LocalizationService
{
    public static readonly string[] SupportedLanguages = ["en", "cs", "es", "fr", "de"];

    public static readonly IReadOnlyDictionary<string, string> LanguageNames = new Dictionary<string, string>
    {
        ["en"] = "English", ["cs"] = "Čeština", ["es"] = "Español", ["fr"] = "Français", ["de"] = "Deutsch"
    };

    private static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Catalog =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["low_battery_title"] = "Low battery: {0}",
                ["low_battery_body"] = "{0} battery is at {1}%.",
                ["update_checking"] = "Checking for updates…",
                ["update_available"] = "Update available: v{0}",
                ["update_up_to_date"] = "Up to date (v{0})",
                ["update_failed"] = "Update check failed: {0}",
                ["tray_disconnected"] = "Disconnected",
                ["tray_open_panel"] = "Open Tray Panel",
                ["tray_show_app"] = "Show Nothing Ear (PC)",
                ["tray_bluetooth_settings"] = "Bluetooth Settings",
                ["tray_quit"] = "Quit Nothing Ear (PC)"
            },
            ["cs"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["low_battery_title"] = "Slabá baterie: {0}",
                ["low_battery_body"] = "{0}: zbývá {1} %.",
                ["update_checking"] = "Hledám aktualizace…",
                ["update_available"] = "Je k dispozici aktualizace: v{0}",
                ["update_up_to_date"] = "Aktuální verze (v{0})",
                ["update_failed"] = "Kontrola aktualizací selhala: {0}",
                ["tray_disconnected"] = "Odpojeno",
                ["tray_open_panel"] = "Otevřít panel",
                ["tray_show_app"] = "Zobrazit Nothing Ear (PC)",
                ["tray_bluetooth_settings"] = "Nastavení Bluetooth",
                ["tray_quit"] = "Ukončit Nothing Ear (PC)"
            },
            ["es"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["low_battery_title"] = "Batería baja: {0}",
                ["low_battery_body"] = "La batería de {0} está al {1}%.",
                ["update_checking"] = "Buscando actualizaciones…",
                ["update_available"] = "Actualización disponible: v{0}",
                ["update_up_to_date"] = "Actualizado (v{0})",
                ["update_failed"] = "Error al buscar actualizaciones: {0}",
                ["tray_disconnected"] = "Desconectado",
                ["tray_open_panel"] = "Abrir panel de bandeja",
                ["tray_show_app"] = "Mostrar Nothing Ear (PC)",
                ["tray_bluetooth_settings"] = "Configuración de Bluetooth",
                ["tray_quit"] = "Salir de Nothing Ear (PC)"
            },
            ["fr"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["low_battery_title"] = "Batterie faible : {0}",
                ["low_battery_body"] = "La batterie {0} est à {1} %.",
                ["update_checking"] = "Recherche de mises à jour…",
                ["update_available"] = "Mise à jour disponible : v{0}",
                ["update_up_to_date"] = "À jour (v{0})",
                ["update_failed"] = "Échec de vérification : {0}",
                ["tray_disconnected"] = "Déconnecté",
                ["tray_open_panel"] = "Ouvrir le panneau",
                ["tray_show_app"] = "Afficher Nothing Ear (PC)",
                ["tray_bluetooth_settings"] = "Paramètres Bluetooth",
                ["tray_quit"] = "Quitter Nothing Ear (PC)"
            },
            ["de"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["low_battery_title"] = "Akku schwach: {0}",
                ["low_battery_body"] = "Der Akku ({0}) liegt bei {1} %.",
                ["update_checking"] = "Suche nach Updates…",
                ["update_available"] = "Update verfügbar: v{0}",
                ["update_up_to_date"] = "Aktuell (v{0})",
                ["update_failed"] = "Update-Prüfung fehlgeschlagen: {0}",
                ["tray_disconnected"] = "Getrennt",
                ["tray_open_panel"] = "Tray-Panel öffnen",
                ["tray_show_app"] = "Nothing Ear (PC) anzeigen",
                ["tray_bluetooth_settings"] = "Bluetooth-Einstellungen",
                ["tray_quit"] = "Nothing Ear (PC) beenden"
            }
        };

    public static string ResolveLanguage(string? setting)
    {
        if (!string.IsNullOrWhiteSpace(setting) &&
            Catalog.ContainsKey(setting.Trim()))
        {
            return setting.Trim().ToLowerInvariant();
        }

        // English regardless of the Windows language, also for the "auto" value saved by older versions.
        return "en";
    }

    public static string Get(string key, string? languageSetting = null, params object[] args)
    {
        var lang = ResolveLanguage(languageSetting);
        if (!Catalog.TryGetValue(lang, out var table) || !table.TryGetValue(key, out var template))
        {
            if (!Catalog["en"].TryGetValue(key, out template))
            {
                return key;
            }
        }

        return args.Length > 0 ? string.Format(CultureInfo.CurrentCulture, template, args) : template;
    }
}
