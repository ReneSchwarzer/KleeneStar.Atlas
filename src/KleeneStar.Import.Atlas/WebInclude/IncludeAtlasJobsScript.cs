using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebInclude;

namespace KleeneStar.Import.Atlas.WebInclude
{
    /// <summary>
    /// Loads the script that shows the running imports on the settings page.
    /// </summary>
    [Asset("/assets/js/kleenestar.importatlas.jobs.js")]
    [Scope<global::KleeneStar.Import.Atlas.WWW.Settings.Atlas.Index>]
    public sealed class IncludeAtlasJobsScript : IInclude
    {
    }
}
