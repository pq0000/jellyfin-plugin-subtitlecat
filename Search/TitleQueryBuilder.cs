using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.SubtitleCat.Configuration;
using MediaBrowser.Controller.Subtitles;

namespace Jellyfin.Plugin.SubtitleCat.Search;

/// <summary>
/// Builds and scores title queries using only metadata exposed by Jellyfin's
/// subtitle provider contract. The host does not provide a per-search free-text
/// override to an <see cref="ISubtitleProvider"/>, so custom title selection is
/// configured through the plugin settings template.
/// </summary>
public sealed record TitleQueryResolution(
    string SelectedSource,
    string RawTitle,
    string CleanedTitle,
    string SearchQuery,
    IReadOnlyList<string> QueryVariants,
    IReadOnlyList<string> TitleTokens,
    string CompactTitle,
    bool UsedFallback,
    string? FallbackReason,
    string? ExtractedYear,
    string? SeasonEpisode)
{
    /// <summary>Structured log representation. No media path or credential is included.</summary>
    public string LogQuery => SearchQuery;
}

public static class TitleQueryBuilder
{
    public const string AutoSource = "Auto";
    public const string MetadataNameSource = "MetadataName";
    public const string FileNameSource = "FileName";
    public const string SeriesNameSource = "SeriesName";
    public const string CustomTemplateSource = "CustomTemplate";
    public const string RawFallbackSource = "RawFallback";

    private static readonly Regex SitePrefixRegex = new(
        @"^\s*(?:https?://)?(?:www\.)?[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z]{2,})+(?:[:/\\_-]+|\s+|[\[\【])",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex BracketedSitePrefixRegex = new(
        @"^\s*[\[\【][^\]\】]*(?:https?://|www\.|\.(?:com|net|org|cc|co|me|info|xyz|top|club|site|online|tv|movie))[^\]\】]*[\]\】]\s*[-_.]?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TokenRegex = new(@"[\p{L}\p{N}]+", RegexOptions.Compiled);
    private static readonly Regex YearRegex = new(@"\b(?:19|20)\d{2}\b", RegexOptions.Compiled);
    // Catalog code such as NSFS-524 / FOCS-259 in noisy file names like
    // "489155.com@NSFS-524-C". The hyphen is significant on the site:
    // "NSFS-524" hits, "NSFS524" does not (verified 2026-12-29).
    private static readonly Regex CatalogCodeRegex = new(
        @"(?<![A-Za-z0-9])(?<letters>[A-Za-z]{2,10})-(?<digits>\d{2,5})(?![0-9])",
        RegexOptions.Compiled);

    private static readonly Regex SeasonEpisodeRegex = new(
        @"\bS(?<season>\d{1,2})E(?<episode>\d{1,3})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly HashSet<string> TechnicalTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "480p", "576p", "720p", "1080p", "1440p", "2160p", "4k", "8k",
        "bluray", "blu", "ray", "bdrip", "brrip", "web", "dl", "webdl", "webrip",
        "hdrip", "dvdrip", "hdtv", "pdtv", "cam", "ts", "tc", "scr", "screener",
        "x264", "x265", "h264", "h265", "hevc", "avc", "mpeg2", "mpeg4",
        "hdr", "hdr10", "hdr10plus", "dolby", "vision", "dv", "atmos",
        "dts", "dts hd", "ac3", "eac3", "aac", "flac", "mp3", "ogg", "opus",
        "proper", "repack", "remux", "encode", "encoded"
    };

    private static readonly HashSet<string> LanguageTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "ch", "chs", "chi", "zh", "cn", "zho", "zhcn", "zh hans", "zhhans",
        "zh tw", "zhtw", "zh hant", "zhhant", "sub", "subs", "subtitle", "subtitles",
        "字幕", "中文", "简体", "簡體", "繁体", "繁體", "简中", "簡中", "繁中",
        "国语", "國語", "普通话", "普通話"
    };

    private static readonly HashSet<string> KnownReleaseGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        "rarbg", "yts", "yify", "tgx", "ettv", "eztv", "eztvre", "scene", "release",
        "group", "ntg", "fov", "dimension", "extreme", "glow", "horizon", "orbit"
    };

    public static TitleQueryResolution Resolve(SubtitleSearchRequest request, PluginConfiguration? configuration)
    {
        ArgumentNullException.ThrowIfNull(request);
        var config = configuration ?? new PluginConfiguration();

        // Catalog-code priority: a code in the file name (or metadata name)
        // is the exact site query; long metadata titles bury it and return
        // zero candidates. Custom templates keep full user control.
        if (!string.Equals((config.TitleSource ?? AutoSource).Trim(), CustomTemplateSource, StringComparison.OrdinalIgnoreCase))
        {
            var code = ExtractCatalogCode(GetFileName(request.MediaPath))
                       ?? ExtractCatalogCode(request.Name);
            if (code is not null)
            {
                var spaced = code.Replace("-", " ", StringComparison.Ordinal);
                return new TitleQueryResolution(
                    "CatalogCode",
                    code,
                    code,
                    code,
                    new[] { code, spaced },
                    new[] { code },
                    code.Replace("-", string.Empty, StringComparison.Ordinal),
                    false,
                    "catalog_code_priority",
                    null,
                    null);
            }
        }

        var candidates = BuildCandidates(request, config);

        var invalidReasons = new List<string>();
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate.Raw))
            {
                continue;
            }

            var cleaned = CleanTitle(candidate.Raw, config);
            if (cleaned.Valid)
            {
                var usedFallback = !string.Equals(candidate.Source, PreferredSource(config), StringComparison.OrdinalIgnoreCase)
                    || invalidReasons.Count > 0;
                var reason = usedFallback
                    ? (invalidReasons.Count == 0 ? "selected_source" : "previous_source_invalid:" + string.Join(";", invalidReasons))
                    : null;
                return CreateResolution(candidate.Source, candidate.Raw, cleaned, request, config, usedFallback, reason);
            }

            invalidReasons.Add($"{candidate.Source}:{cleaned.Reason ?? "invalid_title"}");
        }

        var fallback = candidates.FirstOrDefault(item => !string.IsNullOrWhiteSpace(item.Raw));
        var fallbackRaw = fallback.Raw ?? request.Name ?? string.Empty;
        var fallbackClean = CleanTitle(fallbackRaw, config);
        return CreateResolution(
            RawFallbackSource,
            fallbackRaw,
            fallbackClean,
            request,
            config,
            true,
            "no_valid_configured_title_source");
    }

    public static double MatchScore(TitleQueryResolution? query, string? candidateName, SubtitleSearchRequest? request)
    {
        if (query is null || query.TitleTokens.Count == 0 || query.CompactTitle.Length == 0)
        {
            return 0;
        }

        var candidate = CleanTitle(candidateName, new PluginConfiguration());
        if (candidate.Tokens.Count == 0 || candidate.Compact.Length == 0)
        {
            return 0;
        }

        var matchedTokens = 0;
        foreach (var queryToken in query.TitleTokens)
        {
            if (candidate.Tokens.Any(candidateToken => TokenMatches(queryToken, candidateToken)))
            {
                matchedTokens++;
            }
        }

        var coverage = (double)matchedTokens / query.TitleTokens.Count;
        var compactScore = 0d;
        if (query.CompactTitle.Length >= 4)
        {
            if (candidate.Compact.Contains(query.CompactTitle, StringComparison.OrdinalIgnoreCase))
            {
                compactScore = 1d;
            }
            else if (candidate.Compact.Length >= 4 &&
                     query.CompactTitle.Contains(candidate.Compact, StringComparison.OrdinalIgnoreCase))
            {
                compactScore = 0.65d;
            }
        }

        var score = (coverage * 0.65d) + (compactScore * 0.35d);

        if (request?.ParentIndexNumber is >= 0 && request.IndexNumber is >= 0)
        {
            var expectedEpisode = FormatEpisode(request.ParentIndexNumber.Value, request.IndexNumber.Value);
            if (string.Equals(candidate.SeasonEpisode, expectedEpisode, StringComparison.OrdinalIgnoreCase) ||
                (candidate.RawTitle ?? string.Empty).Contains(expectedEpisode, StringComparison.OrdinalIgnoreCase))
            {
                score = Math.Min(1d, score + 0.15d);
            }
        }

        return Math.Clamp(score, 0d, 1d);
    }

    /// <summary>
    /// Detects cross-script title pairs (for example an English Jellyfin title
    /// and a Chinese site title). The site's language filter already accepted
    /// these rows, so relevance must not silently remove them merely because
    /// token overlap cannot compare English and Chinese characters.
    /// </summary>
    public static bool IsTitleComparable(TitleQueryResolution? query, string? candidateName)
    {
        if (query is null || query.TitleTokens.Count == 0 || string.IsNullOrWhiteSpace(candidateName))
        {
            return false;
        }

        var candidate = CleanTitle(candidateName, new PluginConfiguration());
        if (candidate.Tokens.Count == 0)
        {
            return false;
        }

        var queryHasLatin = query.TitleTokens.Any(token => token.Any(IsLatinLetter));
        var queryHasCjk = query.TitleTokens.Any(token => token.Any(IsCjkCharacter));
        var candidateHasLatin = candidate.Tokens.Any(token => token.Any(IsLatinLetter));
        var candidateHasCjk = candidate.Tokens.Any(token => token.Any(IsCjkCharacter));

        if (queryHasLatin && !candidateHasLatin && candidateHasCjk)
        {
            return false;
        }

        if (queryHasCjk && !candidateHasCjk && candidateHasLatin)
        {
            return false;
        }

        return true;
    }

    public static string RenderTemplate(string template, SubtitleSearchRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(template))
        {
            return string.Empty;
        }

        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Name"] = request.Name ?? string.Empty,
            ["Title"] = request.Name ?? string.Empty,
            ["OriginalTitle"] = string.Empty, // Not exposed by Jellyfin 12.0–12.4 subtitle request.
            ["FileName"] = GetFileName(request.MediaPath),
            ["MediaPath"] = request.MediaPath ?? string.Empty,
            ["SeriesName"] = request.SeriesName ?? string.Empty,
            ["Year"] = request.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["ProductionYear"] = request.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["Season"] = request.ParentIndexNumber?.ToString("00", CultureInfo.InvariantCulture) ?? string.Empty,
            ["Episode"] = request.IndexNumber?.ToString("00", CultureInfo.InvariantCulture) ?? string.Empty,
            ["SeasonEpisode"] = request.ParentIndexNumber is >= 0 && request.IndexNumber is >= 0
                ? FormatEpisode(request.ParentIndexNumber.Value, request.IndexNumber.Value)
                : string.Empty,
            ["Language"] = request.Language ?? string.Empty,
        };

        return Regex.Replace(template, @"\{(?<key>[A-Za-z]+)\}", match =>
            values.TryGetValue(match.Groups["key"].Value, out var value) ? value : string.Empty);
    }

    private static string? ExtractCatalogCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        // Strip site prefixes such as "489155.com@" / "tg999.com-".
        var cleaned = Regex.Replace(text, @"^\s*(?:[a-z0-9-]+\.)+[a-z]{2,}[@\-_\s]+", string.Empty, RegexOptions.IgnoreCase);
        var match = CatalogCodeRegex.Match(cleaned);
        if (!match.Success)
        {
            return null;
        }

        var letters = match.Groups["letters"].Value.ToUpperInvariant();
        // Avoid treating technical tokens / season markers as catalog codes.
        if (TechnicalTokens.Contains(letters) || letters is "S" or "E")
        {
            return null;
        }

        return letters + "-" + match.Groups["digits"].Value;
    }

    private static List<(string Source, string Raw)> BuildCandidates(
        SubtitleSearchRequest request,
        PluginConfiguration config)
    {
        var candidates = new List<(string Source, string Raw)>();
        void Add(string source, string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw) ||
                candidates.Any(existing => existing.Source == source &&
                                           string.Equals(existing.Raw, raw, StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            candidates.Add((source, raw));
        }

        var metadataName = request.Name;
        var fileName = GetFileName(request.MediaPath);
        var seriesName = request.SeriesName;
        var customQuery = RenderTemplate(config.CustomQueryTemplate, request);

        switch ((config.TitleSource ?? AutoSource).Trim())
        {
            case FileNameSource:
                Add(FileNameSource, fileName);
                Add(MetadataNameSource, metadataName);
                Add(SeriesNameSource, seriesName);
                break;
            case SeriesNameSource:
                Add(SeriesNameSource, seriesName);
                Add(MetadataNameSource, metadataName);
                Add(FileNameSource, fileName);
                break;
            case CustomTemplateSource:
                Add(CustomTemplateSource, customQuery);
                Add(MetadataNameSource, metadataName);
                Add(FileNameSource, fileName);
                Add(SeriesNameSource, seriesName);
                break;
            default:
                Add(MetadataNameSource, metadataName);
                Add(FileNameSource, fileName);
                Add(SeriesNameSource, seriesName);
                break;
        }

        return candidates;
    }

    private static string PreferredSource(PluginConfiguration config) =>
        (config.TitleSource ?? AutoSource).Trim() switch
        {
            FileNameSource => FileNameSource,
            SeriesNameSource => SeriesNameSource,
            CustomTemplateSource => CustomTemplateSource,
            _ => MetadataNameSource,
        };

    private static TitleQueryResolution CreateResolution(
        string source,
        string raw,
        CleanedTitle cleaned,
        SubtitleSearchRequest request,
        PluginConfiguration config,
        bool usedFallback,
        string? fallbackReason)
    {
        var year = request.ProductionYear?.ToString(CultureInfo.InvariantCulture) ?? cleaned.Year;
        var episode = request.ParentIndexNumber is >= 0 && request.IndexNumber is >= 0
            ? FormatEpisode(request.ParentIndexNumber.Value, request.IndexNumber.Value)
            : cleaned.SeasonEpisode;

        var suffixParts = new List<string>();
        if (config.AppendYearAndEpisode && !string.IsNullOrWhiteSpace(year))
        {
            suffixParts.Add(year);
        }

        if (config.AppendYearAndEpisode && !string.IsNullOrWhiteSpace(episode))
        {
            suffixParts.Add(episode);
        }

        var suffix = string.Join(" ", suffixParts);
        var variants = new List<string>();
        void AddVariant(string? title, bool includeSuffix = true)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return;
            }

            var activeSuffix = includeSuffix ? suffix : string.Empty;
            var query = string.Join(" ", new[] { title.Trim(), activeSuffix }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            if (!variants.Contains(query, StringComparer.OrdinalIgnoreCase))
            {
                variants.Add(query);
            }
        }

        if (cleaned.Valid)
        {
            // Send one title shape per request. Combining "super man" and
            // "superman" can make the site treat the query as a strict AND/phrase
            // search and return zero results.
            if (config.EnableCompactTitleAlias &&
                cleaned.Tokens.Count > 1 &&
                cleaned.Compact.Length >= 2)
            {
                AddVariant(cleaned.Compact);
            }

            AddVariant(cleaned.Cleaned);

            if (!string.IsNullOrWhiteSpace(suffix))
            {
                if (config.EnableCompactTitleAlias &&
                    cleaned.Tokens.Count > 1 &&
                    cleaned.Compact.Length >= 2)
                {
                    AddVariant(cleaned.Compact, false);
                }

                AddVariant(cleaned.Cleaned, false);
            }
        }
        else
        {
            AddVariant(raw.Trim());
        }

        var query = variants.FirstOrDefault() ?? string.Empty;
        return new TitleQueryResolution(
            source,
            raw,
            cleaned.Cleaned,
            query,
            variants,
            cleaned.Tokens,
            cleaned.Compact,
            usedFallback,
            fallbackReason,
            cleaned.Year,
            cleaned.SeasonEpisode);
    }

    private static CleanedTitle CleanTitle(string? raw, PluginConfiguration config)
    {
        var original = raw ?? string.Empty;
        var text = WebUtility.HtmlDecode(original)
            .Normalize(NormalizationForm.FormKC)
            .Trim();

        text = BracketedSitePrefixRegex.Replace(text, string.Empty);
        text = SitePrefixRegex.Replace(text, string.Empty);

        var yearMatch = YearRegex.Match(text);
        var year = yearMatch.Success ? yearMatch.Value : null;
        var episodeMatch = SeasonEpisodeRegex.Match(text);
        var seasonEpisode = episodeMatch.Success
            ? FormatEpisode(int.Parse(episodeMatch.Groups["season"].Value, CultureInfo.InvariantCulture),
                int.Parse(episodeMatch.Groups["episode"].Value, CultureInfo.InvariantCulture))
            : null;

        var tokenMatches = TokenRegex.Matches(text);
        var tokens = new List<string>();
        for (var i = 0; i < tokenMatches.Count; i++)
        {
            var token = tokenMatches[i].Value;
            var nextToken = i + 1 < tokenMatches.Count ? tokenMatches[i + 1].Value : null;

            if (config.RemoveYearNoiseFromQuery && yearMatch.Success && token == year)
            {
                continue;
            }

            if (TechnicalTokens.Contains(token) || KnownReleaseGroups.Contains(token))
            {
                continue;
            }

            if (IsLanguageToken(token) && IsLanguageMarkerPosition(i, tokenMatches.Count, nextToken))
            {
                continue;
            }

            if (IsTrailingReleaseGroup(token, nextToken, tokenMatches, i))
            {
                continue;
            }

            tokens.Add(token);
        }

        var compact = string.Concat(tokens).ToLowerInvariant();
        var hasCjk = compact.Any(IsCjkCharacter);
        var valid = tokens.Count > 0 && (hasCjk || compact.Length >= 2);
        var reason = !valid
            ? tokens.Count == 0
                ? "only_site_language_or_release_noise"
                : "cleaned_title_too_short"
            : null;

        return new CleanedTitle(
            original,
            string.Join(" ", tokens),
            tokens,
            compact,
            year,
            seasonEpisode,
            valid,
            reason);
    }

    private static bool IsLanguageToken(string token)
    {
        if (LanguageTokens.Contains(token))
        {
            return true;
        }

        // "zh-CN" / "zh_Hans" have already lost punctuation by tokenization, but
        // retain a small explicit set for hyphenated forms that were normalized.
        return token.Equals("zhcn", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("zhhans", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("zhtw", StringComparison.OrdinalIgnoreCase) ||
               token.Equals("zhhant", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLanguageMarkerPosition(int index, int count, string? nextToken)
    {
        if (index == count - 1)
        {
            return true;
        }

        // A standalone marker immediately before release/year noise is still a
        // marker, e.g. "Movie CH 1080p". A marker embedded in a word such as
        // "CHicago" never reaches this method as a separate token.
        return !string.IsNullOrEmpty(nextToken) &&
               (TechnicalTokens.Contains(nextToken) ||
                KnownReleaseGroups.Contains(nextToken) ||
                YearRegex.IsMatch(nextToken));
    }

    private static bool IsTrailingReleaseGroup(
        string token,
        string? nextToken,
        MatchCollection allTokens,
        int index)
    {
        if (index != allTokens.Count - 1 || !string.IsNullOrEmpty(nextToken))
        {
            return false;
        }

        if (KnownReleaseGroups.Contains(token) || TechnicalTokens.Contains(token))
        {
            return true;
        }

        if (token.Length is < 2 or > 24 || token.Any(IsCjkCharacter))
        {
            return false;
        }

        var previous = index > 0 ? allTokens[index - 1].Value : null;
        return !string.IsNullOrEmpty(previous) &&
               (TechnicalTokens.Contains(previous) || YearRegex.IsMatch(previous));
    }

    private static bool TokenMatches(string queryToken, string candidateToken)
    {
        if (string.Equals(queryToken, candidateToken, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Fuzzy substring matching is intentionally limited to longer Latin
        // tokens. Short tokens such as "man" still benefit from compact-title
        // containment, while "ch" cannot match inside "Chicago".
        if (queryToken.Length >= 3 &&
            candidateToken.Contains(queryToken, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return candidateToken.Length >= 4 &&
               queryToken.Contains(candidateToken, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsCjkCharacter(char value) =>
        value is >= '\u4E00' and <= '\u9FFF' or
        >= '\u3400' and <= '\u4DBF' or
        >= '\uF900' and <= '\uFAFF';

    private static bool IsLatinLetter(char value) =>
        char.IsLetter(value) && value < 128;

    private static string FormatEpisode(int season, int episode) =>
        $"S{season.ToString("00", CultureInfo.InvariantCulture)}E{episode.ToString("00", CultureInfo.InvariantCulture)}";

    private static string GetFileName(string? mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath))
        {
            return string.Empty;
        }

        try
        {
            return Path.GetFileNameWithoutExtension(mediaPath);
        }
        catch (ArgumentException)
        {
            return mediaPath;
        }
    }

    private sealed record CleanedTitle(
        string RawTitle,
        string Cleaned,
        List<string> Tokens,
        string Compact,
        string? Year,
        string? SeasonEpisode,
        bool Valid,
        string? Reason);
}
