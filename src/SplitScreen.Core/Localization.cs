using System.Text.Json;

namespace SplitScreen.Core;

/// <summary>
/// Langue de l'interface, choisie une fois au démarrage, avant tout affichage. Le code écrit le texte français, qui
/// sert de clé : <c>L.T("Écran entier")</c>, <c>L.F("Envoyer dans la zone {0}", n)</c>. Les traductions sont dans
/// <c>i18n/&lt;langue&gt;.json</c> (ressources intégrées) ; une clé absente retombe sur l'anglais, puis le français.
/// </summary>
public static class L
{
    public static readonly string[] Languages = ["fr", "en", "de", "es", "pt", "it", "ru", "ar", "hi", "zh"];

    /// <summary>Français par défaut : les tests et tout code lancé avant <see cref="Init"/> restent en français.</summary>
    public static string Language { get; private set; } = "fr";

    /// <summary>Langue écrite de droite à gauche (arabe).</summary>
    public static bool RightToLeft => Language == "ar";

    private static Dictionary<string, string> _current = new(), _english = new();

    public static string T(string fr) =>
        Language == "fr" ? fr : _current.GetValueOrDefault(fr) ?? _english.GetValueOrDefault(fr) ?? fr;

    public static string F(string frFormat, params object?[] args) => string.Format(T(frFormat), args);

    /// <summary>Réglage « language » : un code de <see cref="Languages"/>, sinon (auto) la langue d'affichage de
    /// Windows si elle est prise en charge, sinon l'anglais.</summary>
    public static string Resolve(string? setting, string uiLanguage)
    {
        var s = setting?.Trim().ToLowerInvariant();
        if (s is not null && Languages.Contains(s)) return s;
        var ui = uiLanguage.ToLowerInvariant();
        return Languages.Contains(ui) ? ui : "en";
    }

    public static void Init(string? setting) =>
        Use(Resolve(setting, System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName));

    public static void Use(string language)
    {
        Language = language;
        _english = language == "fr" ? new() : Load("en");
        _current = language is "fr" or "en" ? _english : Load(language);
    }

    /// <summary>Traductions d'une langue (texte français → traduction) ; vide si la ressource manque.</summary>
    public static Dictionary<string, string> Load(string language)
    {
        using var s = typeof(L).Assembly.GetManifestResourceStream($"SplitScreen.Core.i18n.{language}.json");
        return s is null ? new() : JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? new();
    }
}
