using Jellyfin.Plugin.SubtitleCat.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.SubtitleCat;

public sealed class Plugin : BasePlugin<PluginConfiguration>, IPluginServiceRegistrator
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "SubtitleCat";

    public override Guid Id => Guid.Parse("c9b9e0f5-3a1d-4f5a-8b6e-2d7f8a9b0c1d");

    public void RegisterServices(IServiceCollection services, IServerApplicationHost host)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(host);

        services.AddSingleton<ISubtitleProvider, SubtitleCatProvider>();
    }
}
