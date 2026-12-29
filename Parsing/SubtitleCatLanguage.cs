namespace Jellyfin.Plugin.SubtitleCat.Parsing;

public static class SubtitleCatLanguage
{
    private static readonly IReadOnlyDictionary<string, (string Site, string ThreeLetter)> Aliases =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["zh"] = ("chi", "zho"),
            ["zh-cn"] = ("chi", "zho"),
            ["zh-hans"] = ("chi", "zho"),
            ["zh-tw"] = ("zht", "zho"),
            ["zh-hant"] = ("zht", "zho"),
            ["zh-hk"] = ("zht", "zho"),
            ["chi"] = ("chi", "zho"),
            ["zho"] = ("chi", "zho"),
            ["zht"] = ("zht", "zho"),
            ["eng"] = ("eng", "eng"),
            ["en"] = ("eng", "eng"),
            ["ja"] = ("jpn", "jpn"),
            ["jpn"] = ("jpn", "jpn"),
            ["ko"] = ("kor", "kor"),
            ["kor"] = ("kor", "kor"),
        };

    public static (string SiteCode, string ThreeLetterCode) Normalize(string? language)
    {
        if (!string.IsNullOrWhiteSpace(language) && Aliases.TryGetValue(language.Trim().Replace('_', '-'), out var mapped))
        {
            return mapped;
        }

        // Never turn an unknown language (including "orig") into English.
        var token = language?.Trim().Replace('_', '-').ToLowerInvariant() ?? string.Empty;
        return (token, token);
    }

    public static string DisplayName(string? language)
    {
        var normalized = language?.Trim().ToLowerInvariant();
        return normalized switch
        {
            "chi" or "zho" or "zh" or "zh-cn" or "zh-hans" => "Chinese (Simplified)",
            "zht" or "zh-tw" or "zh-hant" or "zh-hk" => "Chinese (Traditional)",
            "jpn" or "ja" => "Japanese",
            "kor" or "ko" => "Korean",
            "eng" or "en" => "English",
            _ => language?.Trim() ?? string.Empty,
        };
    }

    public static bool Matches(string? requested, string? discovered)
    {
        var requestedCode = Normalize(requested).SiteCode;
        var discoveredCode = Normalize(discovered).SiteCode;
        return requestedCode.Length != 0 && discoveredCode.Length != 0 &&
            string.Equals(requestedCode, discoveredCode, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a language token belongs to the Chinese family.</summary>
    public static bool IsChinese(string? language)
    {
        var code = Normalize(language).SiteCode;
        return code is "chi" or "zht";
    }

    /// <summary>Whether the token explicitly requests traditional Chinese script.</summary>
    public static bool IsTraditionalScript(string? language) =>
        Normalize(language).SiteCode == "zht";

    /// <summary>
    /// Search requests for generic or simplified Chinese also accept traditional
    /// candidates. Exact script matching remains available for download selection.
    /// </summary>
    public static bool MatchesSearch(string? requested, string? discovered)
    {
        if (IsChinese(requested) && IsChinese(discovered))
        {
            return true;
        }

        return Matches(requested, discovered);
    }

    /// <summary>Generic/simplified Chinese requests may use traditional-to-simplified fallback.</summary>
    public static bool ShouldConvertTraditionalToSimplified(string? requested) =>
        IsChinese(requested) && !IsTraditionalScript(requested);
}
