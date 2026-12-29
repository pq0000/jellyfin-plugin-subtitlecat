using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Jellyfin.Plugin.SubtitleCat.Models;
using Jellyfin.Plugin.SubtitleCat.Infrastructure;

namespace Jellyfin.Plugin.SubtitleCat.Parsing;

public sealed class SubtitleCatParser
{
    private static readonly Regex SearchLinkRegex = new(
        "<a\\b[^>]*href=[\\\"'](?<href>[^\\\"']+)[\\\"'][^>]*>(?<text>.*?)</a>(?<after>.*?)(?:<td|<a|$)",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex DetailLinkRegex = new(
        "<a\\b[^>]*href=[\\\"'](?<href>[^\\\"']+)[\\\"'][^>]*>(?<text>.*?)</a>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex SrtNameRegex = new(
        "^.+?-(?<lang>orig|zh-cn|zh-tw|[a-z]{2,5})\\.srt$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DetailPathRegex = new("^/subs/(?<id>[a-z0-9_-]+)/(?<slug>[^/?#]+)\\.html$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public IReadOnlyList<SubtitleCatSearchResult> ParseSearch(string html, Uri baseUri, string? requestedLanguage)
    {
        var results = new List<SubtitleCatSearchResult>();
        foreach (Match match in SearchLinkRegex.Matches(html))
        {
            var href = WebUtility.HtmlDecode(match.Groups["href"].Value.Trim());
            var path = ToAbsolute(baseUri, href);
            if (path is null || !SubtitleCatUriPolicy.IsSameOrigin(baseUri, path) || !DetailPathRegex.IsMatch(path.AbsolutePath))
            {
                continue;
            }

            var text = CleanText(match.Groups["text"].Value);
            if (text.Length == 0)
            {
                continue;
            }

            var languageText = CleanText(match.Groups["text"].Value + " " + match.Groups["after"].Value);
            var language = InferLanguage(languageText);
            if (!string.IsNullOrWhiteSpace(requestedLanguage) && !SubtitleCatLanguage.Matches(requestedLanguage, language))
            {
                continue;
            }

            var downloads = FindMetric(text, "download|views|скач");
            var rating = FindDecimalMetric(text, "rating|score|stars");
            results.Add(new SubtitleCatSearchResult(
                path.ToString(), text, language, SubtitleCatLanguage.Normalize(language).ThreeLetterCode,
                InferSeasonEpisode(text), Score(downloads, rating), downloads, rating));
        }

        return results
            .GroupBy(item => item.DetailUrl, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderByDescending(item => item.Score).First())
            .OrderByDescending(item => item.Score)
            .ToArray();
    }

    public SubtitleCatDetail ParseDetail(string html, Uri detailUri)
    {
        var links = new List<SubtitleCatDownloadLink>();
        foreach (Match match in DetailLinkRegex.Matches(html))
        {
            var uri = ToAbsolute(detailUri, WebUtility.HtmlDecode(match.Groups["href"].Value));
            if (uri is null || !SubtitleCatUriPolicy.IsSameOrigin(detailUri, uri))
            {
                continue;
            }

            var fileName = Path.GetFileName(uri.AbsolutePath);
            var languageMatch = SrtNameRegex.Match(fileName);
            if (!languageMatch.Success)
            {
                continue;
            }

            var token = languageMatch.Groups["lang"].Value;
            links.Add(new SubtitleCatDownloadLink(uri.ToString(), token, token.Equals("orig", StringComparison.OrdinalIgnoreCase)));
        }

        var title = CleanText(Regex.Match(html, "<title\\b[^>]*>(?<title>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline).Groups["title"].Value);
        return new SubtitleCatDetail(detailUri.ToString(), title.Length == 0 ? detailUri.AbsolutePath : title, links.DistinctBy(link => link.Url, StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private static Uri? ToAbsolute(Uri baseUri, string href)
    {
        if (href.StartsWith("//", StringComparison.Ordinal))
        {
            href = baseUri.Scheme + ":" + href;
        }

        return Uri.TryCreate(baseUri, href, out var result) ? result : null;
    }

    private static string CleanText(string value) => WebUtility.HtmlDecode(Regex.Replace(value, "<[^>]+>", " "))
        .Replace('\u00a0', ' ').Trim();

    private static string InferLanguage(string text)
    {
        if (Regex.IsMatch(text, "繁體|繁体|Chinese.*Trad", RegexOptions.IgnoreCase)) return "zht";
        if (Regex.IsMatch(text, "中文|简体|Chinese.*Simpl", RegexOptions.IgnoreCase)) return "chi";
        if (Regex.IsMatch(text, "日本|Japanese", RegexOptions.IgnoreCase)) return "jpn";
        if (Regex.IsMatch(text, "한국|Korean", RegexOptions.IgnoreCase)) return "kor";
        if (Regex.IsMatch(text, "English", RegexOptions.IgnoreCase)) return "eng";
        return "und";
    }

    private static int FindMetric(string text, string keywords)
    {
        var match = Regex.Match(text, $"(?:{keywords})[^0-9]{{0,12}}(?<n>[0-9][0-9.,]*)", RegexOptions.IgnoreCase);
        if (!match.Success) return 0;
        return int.TryParse(match.Groups["n"].Value.Replace(",", string.Empty).Replace(".", string.Empty), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : 0;
    }

    private static double Score(int downloads, double rating) => Math.Min(1, downloads / 100000d) * 0.7 + Math.Clamp(rating / 5d, 0, 1) * 0.3;

    private static double FindDecimalMetric(string text, string keywords)
    {
        var match = Regex.Match(text, $"(?:{keywords})[^0-9]{{0,12}}(?<n>[0-9][0-9.,]*)", RegexOptions.IgnoreCase);
        if (!match.Success) return 0;
        return double.TryParse(match.Groups["n"].Value.Replace(",", string.Empty), NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? result : 0;
    }

    private static string? InferSeasonEpisode(string text)
    {
        var match = Regex.Match(text, "S(?<season>\\d{1,2})E(?<episode>\\d{1,3})", RegexOptions.IgnoreCase);
        return match.Success ? $"S{int.Parse(match.Groups["season"].Value):00}E{int.Parse(match.Groups["episode"].Value):00}" : null;
    }
}
