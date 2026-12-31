using KleeneStar.Atlas.WebAtlas;
using KleeneStar.Core;
using KleeneStar.Model.Settings;
using WebExpress.WebCore;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebComponent;
using WebExpress.WebCore.WebPlugin;

namespace KleeneStar.Atlas
{
    /// <summary>
    /// Plugin entry point of the import from Atlassian Jira and Confluence (Server and Data
    /// Center from version 8): projects and spaces become workspaces, with their structure,
    /// contents, comments, attachments and relations.
    /// </summary>
    [Name("kleenestar.atlas:plugin.name")]
    [Description("kleenestar.atlas:plugin.description")]
    [Icon("/assets/img/kleenestar.atlas.svg")]
    [Application<KleeneStarApplication>()]
    [Dependency("webexpress.webapp")]
    [Dependency("kleenestar.core")]
    public sealed class KleeneStarPlugin : IPlugin
    {
        /// <summary>
        /// Initializes a new instance of the class. Invoked by WebExpress via reflection.
        /// </summary>
        /// <param name="pluginContext">The plugin context, for the settings.</param>
        /// <param name="httpServerContext">The server context, for the log.</param>
        /// <param name="componentHub">The component hub the plugin's manager is resolved from.</param>
        public KleeneStarPlugin(IPluginContext pluginContext, IHttpServerContext httpServerContext, IComponentHub componentHub)
        {
            AtlasHub.Settings = AtlasSettings.From(pluginContext?.Settings);
            AtlasHub.Database = DatabaseSettings.From(componentHub?.PluginManager?.GetPlugin("kleenestar.core")?.Settings);
            AtlasHub.Log = httpServerContext?.Log;
            AtlasHub.ComponentHub = componentHub;
        }

        /// <summary>
        /// Starts the plugin; it works on request only.
        /// </summary>
        public void Run()
        {
        }

        /// <summary>
        /// Releases the plugin.
        /// </summary>
        public void Dispose()
        {
        }
    }
}
