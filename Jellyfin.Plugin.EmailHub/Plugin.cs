using Jellyfin.Plugin.EmailHub.Configuration;
using Jellyfin.Plugin.EmailHub.Data;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.EmailHub;

/// <summary>The server's shared email, with emails about Seerr requests and issues.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public const string PluginGuid = "e78845b2-a6c7-4435-8fee-010c030069be";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        PrivateFile.Restrict(ConfigurationFilePath);
        if (string.IsNullOrEmpty(Configuration.SendKey))
        {
            Configuration.SendKey = NewKey();
            SaveConfiguration();
        }
    }

    public static string NewKey() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();

    public static Plugin? Instance { get; private set; }

    /// <summary>The settings hold the mail password and Seerr key, so keep the file private however it was created.</summary>
    public override void SaveConfiguration(PluginConfiguration config)
    {
        base.SaveConfiguration(config);
        PrivateFile.Restrict(ConfigurationFilePath);
    }

    public override string Name => "Email Hub";

    public override string Description => "One place for the server's email: SMTP settings, look and address lookup. Emails people when something they requested in Seerr is ready to watch or declined, or when something happens with an issue they reported there. Other Jellyfin plugins can send through it.";

    public override Guid Id => Guid.Parse(PluginGuid);

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return new[]
        {
            new PluginPageInfo
            {
                Name = Name,
                DisplayName = "Email Hub",
                EmbeddedResourcePath = $"{GetType().Namespace}.Web.configPage.html",
                EnableInMainMenu = true,
                MenuIcon = "forward_to_inbox"
            }
        };
    }
}
