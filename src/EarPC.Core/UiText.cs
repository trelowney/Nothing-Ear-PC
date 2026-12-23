using System.Reflection;
using System.Text.Json;

namespace EarPC.Bluetooth;

/// <summary>
/// Translates interface text using the English wording as the key. Unknown text is returned unchanged.
/// </summary>
public static class UiText
{
    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    public static IReadOnlyDictionary<string, string> Strings { get; private set; } = Empty;
    public static string LanguageSetting { get; private set; } = "auto";

    public static void Initialize(string? languageSetting)
    {
        LanguageSetting = languageSetting ?? "auto";
        Strings = Load(LocalizationService.ResolveLanguage(LanguageSetting));
    }

    public static string T(string english) => Strings.GetValueOrDefault(english, english);

    public static string T(string english, params object[] args) => string.Format(T(english), args);

    public static IReadOnlyDictionary<string, string> Load(string language)
    {
        Assembly asm = typeof(UiText).Assembly;
        using Stream? stream = asm.GetManifestResourceStream($"ui-strings/{language}.json");
        return stream is null ? Empty : JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? Empty;
    }
}
