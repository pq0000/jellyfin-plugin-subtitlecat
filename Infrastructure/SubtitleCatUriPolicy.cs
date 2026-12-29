namespace Jellyfin.Plugin.SubtitleCat.Infrastructure;

/// <summary>Only the explicitly configured HTTP(S) origin may receive requests.</summary>
public static class SubtitleCatUriPolicy
{
    public static Uri RequireDetailTarget(Uri origin, string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
        {
            throw new InvalidDataException("SubtitleCat identifier URL is invalid.");
        }

        RequireSameOrigin(origin, uri);
        if (!System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
            @"^/subs/[a-z0-9_-]+/[^/]+\.html$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
        {
            throw new InvalidDataException("SubtitleCat identifier must reference a detail page.");
        }

        return uri;
    }

    public static Uri ParseOrigin(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0)
        {
            throw new ArgumentException("BaseUrl must be an HTTP(S) origin without credentials, path, query or fragment.", nameof(value));
        }

        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/");
    }

    public static bool IsSameOrigin(Uri origin, Uri target) =>
        origin.IsAbsoluteUri && target.IsAbsoluteUri &&
        target.Scheme is "http" or "https" &&
        target.UserInfo.Length == 0 && target.Fragment.Length == 0 &&
        string.Equals(origin.Scheme, target.Scheme, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(origin.IdnHost, target.IdnHost, StringComparison.OrdinalIgnoreCase) &&
        origin.Port == target.Port;

    public static Uri RequireSameOrigin(Uri origin, Uri target)
    {
        if (!IsSameOrigin(origin, target))
        {
            throw new InvalidDataException("SubtitleCat target must remain on the configured HTTP(S) origin.");
        }

        return target;
    }
}
