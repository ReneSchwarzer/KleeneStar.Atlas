using KleeneStar.Atlas.WebAtlas;
using KleeneStar.Atlas.WebManager;
using KleeneStar.Core;
using KleeneStar.Model;
using KleeneStar.Model.Settings;
using WebExpress.WebCore.WebComponent;
using WebExpress.WebCore.WebLog;

namespace KleeneStar.Atlas
{
    /// <summary>
    /// The plugin's manager and settings, reached like the core's on <see cref="CoreHub"/>.
    /// </summary>
    public static class AtlasHub
    {
        private static AtlasImportManager _importManager;

        /// <summary>
        /// Gets or sets the component hub; the core's when not set.
        /// </summary>
        public static IComponentHub ComponentHub { get; internal set; }

        /// <summary>
        /// Gets or sets the log, or <see langword="null"/>.
        /// </summary>
        public static ILog Log { get; internal set; }

        /// <summary>
        /// Gets the manager that lists the sources and runs the imports.
        /// </summary>
        public static IAtlasImportManager ImportManager => _importManager ??= (ComponentHub ?? CoreHub.ComponentHub)?.GetComponentManager<AtlasImportManager>();

        /// <summary>
        /// Gets or sets the settings; empty until the plugin read them.
        /// </summary>
        public static AtlasSettings Settings { get; set; } = new();

        /// <summary>
        /// Gets or sets the database of the installation, as the settings of the core name it.
        /// </summary>
        public static DatabaseSettings Database { get; internal set; } = new();

        /// <summary>
        /// Opens the database for what the managers of the core do not offer: the numbers and
        /// former keys an import takes over, and the time the originals were last changed.
        /// </summary>
        /// <remarks>
        /// The model keeps its own access internal and names no optional plugin, so this one
        /// uses the public factory.
        /// </remarks>
        /// <returns>The context, to be disposed by the caller.</returns>
        public static KleeneStarDbContext OpenDatabase()
        {
            return KleeneStarDbContextFactory.Create(Database);
        }
    }
}
