using System.Text;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.SubtitleCat.Parsing;

public sealed class SrtValidator
{
    private static readonly Regex TimeRange = new("^\\d{2}:\\d{2}:\\d{2},\\d{3} --> \\d{2}:\\d{2}:\\d{2},\\d{3}(?: .*)?$", RegexOptions.Compiled);

    public SrtValidationResult Validate(byte[] bytes, string? contentType, int maxBytes)
    {
        if (bytes.Length == 0 || bytes.Length > maxBytes)
        {
            return SrtValidationResult.Fail("SIZE_LIMIT");
        }

        if (!IsAcceptedContentType(contentType))
        {
            return SrtValidationResult.Fail("UNEXPECTED_CONTENT_TYPE");
        }

        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return SrtValidationResult.Fail("INVALID_UTF8");
        }
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var cueCount = 0;
        var index = 0;
        while (index < lines.Length)
        {
            if (string.IsNullOrWhiteSpace(lines[index]))
            {
                index++;
                continue;
            }

            if (index + 1 >= lines.Length ||
                !int.TryParse(lines[index].Trim(), out _) ||
                !TimeRange.IsMatch(lines[index + 1].Trim()))
            {
                return SrtValidationResult.Fail("INVALID_SRT_BLOCK");
            }

            var hasText = false;
            index += 2;
            while (index < lines.Length && !IsCueStart(lines, index))
            {
                if (!string.IsNullOrWhiteSpace(lines[index]))
                {
                    hasText = true;
                }

                index++;
            }

            if (!hasText)
            {
                return SrtValidationResult.Fail("INVALID_SRT_BLOCK");
            }

            cueCount++;
        }

        if (cueCount == 0)
        {
            return SrtValidationResult.Fail("NO_BLOCKS");
        }

        return SrtValidationResult.Ok(cueCount, text);
    }

    private static bool IsCueStart(string[] lines, int index) =>
        index + 1 < lines.Length &&
        int.TryParse(lines[index].Trim(), out _) &&
        TimeRange.IsMatch(lines[index + 1].Trim());

    private static bool IsAcceptedContentType(string? contentType) => string.IsNullOrWhiteSpace(contentType) ||
        contentType.Equals("application/octet-stream", StringComparison.OrdinalIgnoreCase) ||
        contentType.Equals("application/x-subrip", StringComparison.OrdinalIgnoreCase) ||
        contentType.Equals("text/plain", StringComparison.OrdinalIgnoreCase);
}

public sealed record SrtValidationResult(bool IsValid, string? Error, int CueCount, string? Text)
{
    public static SrtValidationResult Fail(string error) => new(false, error, 0, null);
    public static SrtValidationResult Ok(int cueCount, string text) => new(true, null, cueCount, text);
}
