using Jellyfin.Plugin.SubtitleCat.Parsing;

namespace Jellyfin.Plugin.SubtitleCat.Models;

public static class SubtitleCatDownloadSelection
{
    public static SubtitleCatDownloadLink Select(SubtitleCatDetail detail, SubtitleCatSubtitleId id) =>
        detail.Downloads.FirstOrDefault(link => id.IsOriginal
            ? link.IsOriginal
            : !link.IsOriginal && SubtitleCatLanguage.Matches(id.Language, link.Language))
        ?? throw new InvalidDataException("SubtitleCat detail page has no exact requested subtitle variant.");
}
