using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebInclude;

namespace KleeneStar.Atlas.WebInclude
{
    /// <summary>
    /// Loads the script that shows the running imports on the settings page.
    /// </summary>
    [Asset("/assets/js/kleenestar.atlas.jobs.js")]
    [Scope<global::KleeneStar.Atlas.WWW.Settings.Atlas.Index>]
    public sealed class IncludeAtlasJobsScript : IInclude
    {
    }
}
