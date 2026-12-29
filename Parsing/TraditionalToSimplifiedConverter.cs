using System.Reflection;
using System.Text;

namespace Jellyfin.Plugin.SubtitleCat.Parsing;

/// <summary>
/// Offline traditional-to-simplified Chinese conversion for subtitle cue text.
/// The embedded OpenCC-derived tables are loaded once. SRT indices, timestamps,
/// tags and line endings are untouched because only Chinese characters and
/// Chinese phrase spans are replaced.
/// </summary>
public static class TraditionalToSimplifiedConverter
{
    private static readonly Lazy<ConversionData> Data = new(Load);

    // OpenCC intentionally leaves 著 unchanged because it can be a noun
    // (for example 名著/著作). Those words are protected as phrases below;
    // remaining subtitle occurrences are usually the aspect particle.
    private static readonly string[] ProtectedWords =
    {
        "名著", "著作", "著名", "著者", "著述", "著书", "著書", "著录", "著錄",
        "著称", "著稱", "显著", "顯著", "昭著", "巨著", "鉅著", "合著", "专著",
        "專著", "论著", "論著", "译著", "譯著", "编著", "編著", "拙著", "新著",
        "旧著", "舊著", "遗著", "遺著", "著于", "著於"
    };

    public static string Convert(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var data = Data.Value;
        var result = new StringBuilder(text.Length);
        var i = 0;

        while (i < text.Length)
        {
            var matched = false;

            if (data.PhrasesByFirstChar.TryGetValue(text[i], out var phrases))
            {
                foreach (var (phrase, simplified) in phrases)
                {
                    if (string.CompareOrdinal(text, i, phrase, 0, phrase.Length) == 0)
                    {
                        result.Append(simplified);
                        i += phrase.Length;
                        matched = true;
                        break;
                    }
                }
            }

            if (matched)
            {
                continue;
            }

            var codePointLength = char.IsHighSurrogate(text[i]) && i + 1 < text.Length ? 2 : 1;
            var codePoint = codePointLength == 2 ? text.Substring(i, 2) : text[i].ToString();

            if (data.Characters.TryGetValue(codePoint, out var simplifiedChar))
            {
                result.Append(simplifiedChar);
            }
            else
            {
                result.Append(text, i, codePointLength);
            }

            i += codePointLength;
        }

        return result.ToString();
    }

    private static ConversionData Load()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith("TraditionalToSimplifiedData.tsv", StringComparison.OrdinalIgnoreCase));

        if (resourceName is null)
        {
            throw new InvalidOperationException("Embedded traditional-to-simplified dictionary was not found.");
        }

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            throw new InvalidOperationException("Embedded traditional-to-simplified dictionary could not be opened.");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        var characters = new Dictionary<string, string>(StringComparer.Ordinal);
        var phrases = new Dictionary<string, string>(StringComparer.Ordinal);

        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var parts = line.Split('\t');
            if (parts.Length != 3 || parts[1].Length == 0 || parts[2].Length == 0)
            {
                continue;
            }

            if (parts[0] == "C")
            {
                characters[parts[1]] = parts[2];
            }
            else if (parts[0] == "P")
            {
                phrases[parts[1]] = parts[2];
            }
        }

        foreach (var word in ProtectedWords)
        {
            phrases[word] = word;
        }

        // Subtitle-oriented aspect-particle heuristic after protected nouns.
        characters["著"] = "着";

        var byFirstChar = new Dictionary<char, List<KeyValuePair<string, string>>>();
        foreach (var pair in phrases)
        {
            if (!byFirstChar.TryGetValue(pair.Key[0], out var list))
            {
                list = new List<KeyValuePair<string, string>>();
                byFirstChar[pair.Key[0]] = list;
            }

            list.Add(pair);
        }

        foreach (var list in byFirstChar.Values)
        {
            list.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
        }

        return new ConversionData(characters, byFirstChar);
    }

    private sealed record ConversionData(
        Dictionary<string, string> Characters,
        Dictionary<char, List<KeyValuePair<string, string>>> PhrasesByFirstChar);
}
