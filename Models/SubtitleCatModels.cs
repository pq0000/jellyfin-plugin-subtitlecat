namespace Jellyfin.Plugin.SubtitleCat.Models;

public sealed record SubtitleCatSearchResult(
    string DetailUrl,
    string Name,
    string Language,
    string? ThreeLetterLanguage,
    string? SeasonEpisode,
    double Score,
    int Downloads,
    double Rating,
    bool IsConverted = false,
    double Relevance = 0,
    bool GenerateTranslation = false);

public sealed record SubtitleCatDetail(
    string DetailUrl,
    string Name,
    IReadOnlyList<SubtitleCatDownloadLink> Downloads);

public sealed record SubtitleCatDownloadLink(
    string Url,
    string Language,
    bool IsOriginal,
    string Format = "srt");

public sealed record SubtitleCatSubtitleId(
    string DetailUrl,
    string Language,
    bool IsOriginal,
    bool ConvertTraditionalToSimplified = false,
    bool GenerateTranslation = false)
{
    public string Encode()
    {
        var raw = $"{DetailUrl}\n{Language}\n{IsOriginal}\n{ConvertTraditionalToSimplified}\n{GenerateTranslation}";
        return Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(raw))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static SubtitleCatSubtitleId Decode(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new FormatException("SubtitleCat identifier is empty.");
        }

        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += new string('=', (4 - padded.Length % 4) % 4);
        var parts = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded))
            .Split('\n');

        // The first three fields are the historical identifier shape. The fourth
        // field marks a derived traditional-to-simplified download.
        if (parts.Length is < 3 or > 5 || !bool.TryParse(parts[2], out var original))
        {
            throw new FormatException("SubtitleCat identifier has an invalid shape.");
        }

        var convert = false;
        if (parts.Length >= 4 && !bool.TryParse(parts[3], out convert))
        {
            throw new FormatException("SubtitleCat identifier has an invalid conversion flag.");
        }

        var generate = false;
        if (parts.Length == 5 && !bool.TryParse(parts[4], out generate))
        {
            throw new FormatException("SubtitleCat identifier has an invalid generation flag.");
        }

        return new SubtitleCatSubtitleId(parts[0], parts[1], original, convert, generate);
    }
}
