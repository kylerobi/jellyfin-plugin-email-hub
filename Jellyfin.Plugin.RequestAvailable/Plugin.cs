using Jellyfin.Plugin.RequestAvailable.Configuration;
using Jellyfin.Plugin.RequestAvailable.Data;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.RequestAvailable;

/// <summary>Emails people when media they requested in Seerr becomes available on the server.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginGuid = "e78845b2-a6c7-4435-8fee-010c030069be";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        PrivateFile.Restrict(ConfigurationFilePath);
    }

    public static Plugin? Instance { get; private set; }

    /// <summary>The settings hold the mail password and Seerr key, so keep the file private however it was created.</summary>
    public override void SaveConfiguration(PluginConfiguration config)
    {
        base.SaveConfiguration(config);
        PrivateFile.Restrict(ConfigurationFilePath);
    }

    public override string Name => "Request Available";

    public override string Description => "Emails people when media they requested in Seerr becomes available, with a link to watch it.";

    public override Guid Id => Guid.Parse(PluginGuid);

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                DisplayName = "Request Available",
                EmbeddedResourcePath = $"{GetType().Namespace}.Web.configPage.html",
                EnableInMainMenu = true,
                MenuIcon = "mark_email_read"
            }
        };
    }
}
