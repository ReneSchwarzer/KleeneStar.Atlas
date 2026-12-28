using System;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// The address of an installation, for telling its own links from those that lead elsewhere.
    /// </summary>
    internal sealed class AtlasSite
    {
        private readonly bool _known;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="address">The base address ending with a slash, or <see langword="null"/>
        /// when a backup does not tell it. Links from the root still count as its own then, but
        /// none is handed on.</param>
        public AtlasSite(Uri address)
        {
            _known = address is not null;
            BaseUri = address ?? new Uri("https://source.invalid/");
        }

        /// <summary>
        /// Gets the base address.
        /// </summary>
        public Uri BaseUri { get; }

        /// <summary>
        /// Returns the absolute form of an address of the installation.
        /// </summary>
        /// <param name="address">An absolute address, one from the root of the host (Jira's
        /// rendered texts) or one below the base address (Confluence's download links).</param>
        /// <returns>The address, or <see langword="null"/>.</returns>
        public Uri Resolve(string address)
        {
            if (string.IsNullOrWhiteSpace(address))
            {
                return null;
            }

            if (Uri.TryCreate(address, UriKind.Absolute, out var absolute) && absolute.Scheme != Uri.UriSchemeFile)
            {
                return absolute;
            }

            // "/wiki/download/…" already carries the context path, "/download/…" lacks it
            var context = BaseUri.AbsolutePath;
            var relative = address.StartsWith('/') && !address.StartsWith(context, StringComparison.OrdinalIgnoreCase)
                ? address.TrimStart('/')
                : address;

            return Uri.TryCreate(BaseUri, relative, out var uri) ? uri : null;
        }

        /// <summary>
        /// Checks whether an address belongs to the installation.
        /// </summary>
        /// <param name="uri">The address.</param>
        /// <returns>True when scheme, host and port are the installation's.</returns>
        public bool IsOwn(Uri uri)
        {
            return uri is not null && Uri.Compare(uri, BaseUri, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;
        }

        /// <summary>
        /// Returns an address of the installation for a reader.
        /// </summary>
        /// <param name="uri">The address.</param>
        /// <returns>The address, or <see langword="null"/> when nobody knows where the
        /// installation is.</returns>
        public string Address(Uri uri)
        {
            return _known ? uri?.AbsoluteUri : null;
        }
    }
}
