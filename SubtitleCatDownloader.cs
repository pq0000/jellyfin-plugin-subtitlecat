using System.Text;
using Jellyfin.Plugin.SubtitleCat.Configuration;
using Jellyfin.Plugin.SubtitleCat.Infrastructure;
using Jellyfin.Plugin.SubtitleCat.Models;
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
        SubtitleCatDetail detail;
        try
        {
            detail = parser.ParseDetail(detailHtml, detailUri);
        }
        catch (ArgumentException)
        {
            throw new InvalidDataException("SubtitleCat detail page could not be parsed.");
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (UriFormatException)
        {
            throw new InvalidDataException("SubtitleCat detail page could not be parsed.");
        }

        var desired = subtitleId.GenerateTranslation
            ? detail.Downloads.FirstOrDefault(link => link.IsOriginal)
              ?? throw new InvalidDataException("SubtitleCat detail page has no original subtitle to translate.")
            : Models.SubtitleCatDownloadSelection.Select(detail, subtitleId);

        var target = SubtitleCatUriPolicy.RequireSameOrigin(origin, new Uri(desired.Url, UriKind.Absolute));
        var payload = await http.GetBytesAsync(target, configuration.MaxSubtitleBytes, cancellationToken).ConfigureAwait(false);
        var validation = validator.Validate(payload.Bytes, payload.ContentType, configuration.MaxSubtitleBytes);
        if (!validation.IsValid || validation.Text is null)
        {
            throw new InvalidDataException($"SubtitleCat SRT validation failed: {validation.Error}");
        }

        var subtitleText = validation.Text;
        if (subtitleId.GenerateTranslation)
        {
            subtitleText = await GoogleTranslator.TranslateSrtAsync(subtitleText, "zh-CN", cancellationToken)
                .ConfigureAwait(false);
        }
        if (subtitleId.ConvertTraditionalToSimplified)
        {
            subtitleText = TraditionalToSimplifiedConverter.Convert(subtitleText);
            var convertedValidation = validator.Validate(
                Encoding.UTF8.GetBytes(subtitleText),
                payload.ContentType,
                configuration.MaxSubtitleBytes);
            if (!convertedValidation.IsValid || convertedValidation.Text is null)
            {
                throw new InvalidDataException(
                    $"Converted SubtitleCat SRT validation failed: {convertedValidation.Error}");
            }

            subtitleText = convertedValidation.Text;
        }

        return new MemoryStream(Encoding.UTF8.GetBytes(subtitleText), writable: false);
    }

}
