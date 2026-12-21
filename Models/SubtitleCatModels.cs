namespace Jellyfin.Plugin.SubtitleCat.Models;

public sealed record SubtitleCatSearchResult(
    string DetailUrl,
    string Name,
    string Language,
    string? ThreeLetterLanguage,
    string? SeasonEpisode,
    double Score,
    int Downloads,
    double Rating);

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
    bool IsOriginal)
{
    public string Encode()
    {
        var raw = $"{DetailUrl}\n{Language}\n{IsOriginal}";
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
        if (parts.Length != 3 || !bool.TryParse(parts[2], out var original))
        {
            throw new FormatException("SubtitleCat identifier has an invalid shape.");
        }

        return new SubtitleCatSubtitleId(parts[0], parts[1], original);
    }
}
