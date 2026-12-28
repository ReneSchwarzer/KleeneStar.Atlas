using KleeneStar.Core;
using System;
using WebExpress.WebCore.WebUri;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Builds the addresses imported texts refer to, as paths without a host.
    /// </summary>
    internal static class AtlasAddresses
    {
        /// <summary>
        /// Gets or sets how the address of an object is built from its kind and key.
        /// </summary>
        public static Func<string, string, string> Object { get; set; } = (kind, key) => Path(CoreHub.ObjectKindManager.ResolveDetailUri(kind, key));

        /// <summary>
        /// Gets or sets how the address of a file is built from its id and whether it is shown.
        /// </summary>
        public static Func<Guid, bool, string> File { get; set; } = (id, picture) => Path
        (
            (picture ? CoreHub.GetUri<global::KleeneStar.Core.WWW.Attachments.Preview>() : CoreHub.GetUri<global::KleeneStar.Core.WWW.Attachments.Download>())?
                .Add(new UriQuery("id", id.ToString()))
        );

        private static string Path(IUri uri)
        {
            var text = uri?.ToString();

            return Uri.TryCreate(text, UriKind.Absolute, out var absolute) && absolute.Scheme.StartsWith("http", StringComparison.Ordinal)
                ? absolute.PathAndQuery
                : text;
        }
    }
}
