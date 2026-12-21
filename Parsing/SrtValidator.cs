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
        var blocks = Regex.Split(text.Replace("\r\n", "\n"), "\n{2,}")
            .Where(block => !string.IsNullOrWhiteSpace(block)).ToArray();
        if (blocks.Length == 0)
        {
            return SrtValidationResult.Fail("NO_BLOCKS");
        }

        foreach (var block in blocks)
        {
            var lines = block.Split('\n');
            if (lines.Length < 3 || !int.TryParse(lines[0].Trim(), out _) || !TimeRange.IsMatch(lines[1].Trim()) || lines.Skip(2).All(string.IsNullOrWhiteSpace))
            {
                return SrtValidationResult.Fail("INVALID_SRT_BLOCK");
            }
        }

        return SrtValidationResult.Ok(blocks.Length, text);
    }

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
