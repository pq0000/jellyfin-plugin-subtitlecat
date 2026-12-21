using System.Text;
using Jellyfin.Plugin.SubtitleCat.Configuration;
using Jellyfin.Plugin.SubtitleCat.Infrastructure;
using Jellyfin.Plugin.SubtitleCat.Parsing;

namespace Jellyfin.Plugin.SubtitleCat;

public sealed class SubtitleCatDownloader
{
    private readonly SubtitleCatHttpClient http;
    private readonly SubtitleCatParser parser;
    private readonly SrtValidator validator;
    private readonly PluginConfiguration configuration;

    public SubtitleCatDownloader(SubtitleCatHttpClient http, SubtitleCatParser parser, SrtValidator validator, PluginConfiguration configuration)
    {
        this.http = http;
        this.parser = parser;
        this.validator = validator;
        this.configuration = configuration;
    }

    public async Task<Stream> DownloadAsync(string id, CancellationToken cancellationToken)
    {
        var subtitleId = Models.SubtitleCatSubtitleId.Decode(id);
        var origin = SubtitleCatUriPolicy.ParseOrigin(configuration.BaseUrl);
        var detailUri = SubtitleCatUriPolicy.RequireDetailTarget(origin, subtitleId.DetailUrl);
        var detailHtml = await http.GetStringAsync(detailUri, cancellationToken).ConfigureAwait(false);
        var detail = parser.ParseDetail(detailHtml, detailUri);
        var desired = Models.SubtitleCatDownloadSelection.Select(detail, subtitleId);

        var target = SubtitleCatUriPolicy.RequireSameOrigin(origin, new Uri(desired.Url, UriKind.Absolute));
        var payload = await http.GetBytesAsync(target, configuration.MaxSubtitleBytes, cancellationToken).ConfigureAwait(false);
        var validation = validator.Validate(payload.Bytes, payload.ContentType, configuration.MaxSubtitleBytes);
        if (!validation.IsValid || validation.Text is null)
        {
            throw new InvalidDataException($"SubtitleCat SRT validation failed: {validation.Error}");
        }

        return new MemoryStream(Encoding.UTF8.GetBytes(validation.Text), writable: false);
    }

}
