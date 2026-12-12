using System.Globalization;
using System.Resources;

namespace StreamNest.App.Services;

internal static class Strings
{
    private static readonly ResourceManager Resources = new("StreamNest.App.Resources.Text", typeof(Strings).Assembly);
    internal static readonly string[] Codes = ["en", "es", "fr", "de", "pt", "ru", "hi", "tr", "id", "th", "pl"];
    internal static readonly string[] Names = ["English", "Español", "Français", "Deutsch", "Português (Brasil)", "Русский", "हिन्दी", "Türkçe", "Bahasa Indonesia", "ไทย", "Polski"];
    internal static CultureInfo Regional => CultureInfo.CurrentCulture;
    internal static CultureInfo Culture { get; private set; } = CultureInfo.InvariantCulture;

    public static string Get(string key) => Resources.GetString(key, Culture) ?? throw new MissingManifestResourceException(key);

    public static void Apply(string language)
    {
        var code = string.IsNullOrEmpty(language) ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : language;
        Culture = CultureInfo.GetCultureInfo(Codes.Contains(code) ? code : "en");
        foreach (System.Collections.DictionaryEntry entry in Resources.GetResourceSet(Culture, true, true)!)
            Application.Current!.Resources[(string)entry.Key] = (string)entry.Value!;
    }
}
