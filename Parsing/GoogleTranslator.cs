using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.SubtitleCat.Parsing;

/// <summary>
/// Reproduces subtitlecat.com's Translate button: the site translates in the
/// browser via Google Translate (gtx) in batches, then uploads the result.
/// Here generation stays local: download the original SRT, translate cue text
/// in batches, reassemble. Nothing is uploaded back to the site.
/// </summary>
public static class GoogleTranslator
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };
    private static readonly Regex CueRegex = new(
        @"(?<head>\d+\s*\r?\n\d{2}:\d{2}:\d{2},\d{3}\s*-->\s*\d{2}:\d{2}:\d{2},\d{3}[^\r\n]*\r?\n)(?<text>.*?)(?=\r?\n\s*\r?\n|\z)",
        RegexOptions.Singleline | RegexOptions.Compiled);

    public static async Task<string> TranslateSrtAsync(string srt, string targetLanguage, CancellationToken cancellationToken)
    {
        var matches = CueRegex.Matches(srt);
        if (matches.Count == 0)
        {
            throw new InvalidDataException("No SRT cues found to translate.");
        }

        var texts = matches.Select(m => m.Groups["text"].Value.Trim()).ToArray();
        var translated = new string[texts.Length];

        // Batch cue texts with a separator line, mirroring the site's batching.
        var batch = new List<int>();
        var batchChars = 0;
        async Task FlushAsync()
        {
            if (batch.Count == 0) return;
            var joined = string.Join("\n@@@\n", batch.Select(i => texts[i].Replace("\r", string.Empty)));
            var result = await TranslateTextAsync(joined, targetLanguage, cancellationToken).ConfigureAwait(false);
            var parts = result.Split(new[] { "@@@" }, StringSplitOptions.None);
            for (var k = 0; k < batch.Count; k++)
            {
                translated[batch[k]] = k < parts.Length && !string.IsNullOrWhiteSpace(parts[k])
                    ? parts[k].Trim()
                    : texts[batch[k]];
            }
            batch.Clear();
            batchChars = 0;
        }

        for (var i = 0; i < texts.Length; i++)
        {
            if (batchChars + texts[i].Length > 1500 && batch.Count > 0)
            {
                await FlushAsync().ConfigureAwait(false);
            }
            batch.Add(i);
            batchChars += texts[i].Length + 5;
        }
        await FlushAsync().ConfigureAwait(false);

        var sb = new StringBuilder();
        for (var i = 0; i < matches.Count; i++)
        {
            sb.Append(matches[i].Groups["head"].Value.Replace("\r\n", "\n"));
            sb.Append(translated[i]).Append("\n\n");
        }
        return sb.ToString();
    }

    private static async Task<string> TranslateTextAsync(string text, string targetLanguage, CancellationToken cancellationToken)
    {
        var url = "https://translate.googleapis.com/translate_a/single?client=gtx&sl=auto&tl="
                  + Uri.EscapeDataString(targetLanguage) + "&dt=t&q=" + Uri.EscapeDataString(text);
        using var response = await Client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        var sb = new StringBuilder();
        foreach (var segment in doc.RootElement[0].EnumerateArray())
        {
            if (segment.GetArrayLength() > 0 && segment[0].ValueKind == JsonValueKind.String)
            {
                sb.Append(segment[0].GetString());
            }
        }
        return sb.ToString();
    }
}
