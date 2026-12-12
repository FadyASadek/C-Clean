namespace Cclean.Portable;

public enum PortableLanguage
{
    English,
    Arabic
}

public static class PortableLanguageParser
{
    public static string ToCode(PortableLanguage language) =>
        language == PortableLanguage.Arabic ? "ar" : "en";

    public static PortableLanguage Resolve(string? savedLanguageCode, string? systemUiLanguageCode) =>
        ParseOrNull(savedLanguageCode)
        ?? ParseOrNull(systemUiLanguageCode)
        ?? PortableLanguage.English;

    private static PortableLanguage? ParseOrNull(string? languageCode)
    {
        string normalizedCode = languageCode?.Trim() ?? string.Empty;
        if (MatchesLanguageTag(normalizedCode, "ar"))
        {
            return PortableLanguage.Arabic;
        }

        if (MatchesLanguageTag(normalizedCode, "en"))
        {
            return PortableLanguage.English;
        }

        return null;
    }

    private static bool MatchesLanguageTag(string candidate, string twoLetterCode) =>
        string.Equals(candidate, twoLetterCode, StringComparison.OrdinalIgnoreCase)
        || (candidate.Length > 2
            && candidate.StartsWith(twoLetterCode, StringComparison.OrdinalIgnoreCase)
            && (candidate[2] == '-' || candidate[2] == '_'));
}
