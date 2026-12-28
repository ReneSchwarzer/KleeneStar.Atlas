using KleeneStar.Core;
using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Import.Atlas.WebManager;
using WebExpress.WebCore.WebComponent;
using WebExpress.WebCore.WebLog;

namespace KleeneStar.Import.Atlas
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
    }
}
