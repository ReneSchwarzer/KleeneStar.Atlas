using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Linq;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// The product a connection leads to.
    /// </summary>
    public enum AtlasProduct
    {
        /// <summary>Jira Software, Jira Service Management or Jira Core.</summary>
        Jira,

        /// <summary>Confluence.</summary>
        Confluence
    }

    /// <summary>
    /// An Atlassian installation the operator connected.
    /// </summary>
    /// <remarks>
    /// The name of the connection is part of the identity of everything imported through it:
    /// renaming it makes a later run import everything a second time.
    /// </remarks>
    public sealed class AtlasConnection
    {
        /// <summary>
        /// Gets the name, the key of the settings entry.
        /// </summary>
        public string Name { get; internal set; }

        /// <summary>
        /// Gets or sets the product.
        /// </summary>
        public AtlasProduct Product { get; set; }

        /// <summary>
        /// Gets or sets the base address, with the context path when there is one.
        /// </summary>
        public string Url { get; set; }

        /// <summary>
        /// Gets or sets the personal access token. Keep it in an environment variable.
        /// </summary>
        public string AccessToken { get; set; }

        /// <summary>
        /// Gets or sets the user name for installations without personal access tokens.
        /// </summary>
        public string UserName { get; set; }

        /// <summary>
        /// Gets or sets the password to <see cref="UserName"/>. Keep it in an environment variable.
        /// </summary>
        public string Password { get; set; }

        /// <summary>
        /// Gets or sets the ZIP file of a backup - an export of a space of Confluence, a backup of
        /// Jira - or the folder such files are put into. The operator names it here; no page
        /// takes a path of the server.
        /// </summary>
        public string Backup { get; set; }

        /// <summary>
        /// Gets or sets the time zone of the server a backup comes from, for example
        /// <c>Europe/Berlin</c>. The times in a backup carry none.
        /// </summary>
        public string TimeZone { get; set; }

        /// <summary>
        /// Gets the base address ending with a slash, or <see langword="null"/> when it is none.
        /// </summary>
        public Uri BaseUri => Uri.TryCreate((Url ?? string.Empty).Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri : null;

        /// <summary>
        /// Gets a value indicating whether the connection names a backup.
        /// </summary>
        public bool HasBackup => !string.IsNullOrWhiteSpace(Backup);

        /// <summary>
        /// Gets a value indicating whether the connection has an address and credentials.
        /// </summary>
        public bool IsConfigured => BaseUri is not null
            && (!string.IsNullOrWhiteSpace(AccessToken) || (!string.IsNullOrWhiteSpace(UserName) && !string.IsNullOrEmpty(Password)));
    }

    /// <summary>
    /// The settings of the Atlassian import, read from <c>Plugins:kleenestar.import.atlas</c>.
    /// </summary>
    public sealed class AtlasSettings
    {
        /// <summary>
        /// Gets or sets the installations, by name.
        /// </summary>
        public Dictionary<string, AtlasConnection> Connections { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets or sets which KleeneStar account (user name or e-mail address) stands for which
        /// Atlassian user name, where the two differ.
        /// </summary>
        public Dictionary<string, string> Users { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets or sets the largest attachment taken, in megabytes.
        /// </summary>
        public int MaxAttachmentMegabytes { get; set; } = 25;

        /// <summary>
        /// Gets or sets how many entries one request asks for.
        /// </summary>
        public int PageSize { get; set; } = 50;

        /// <summary>
        /// Gets or sets the pause between two requests in milliseconds, to spare a productive server.
        /// </summary>
        public int DelayMilliseconds { get; set; }

        /// <summary>
        /// Gets the connections that can be used, by name.
        /// </summary>
        public IReadOnlyList<AtlasConnection> Usable => [.. Connections.Values.Where(x => x is not null && (x.IsConfigured || x.HasBackup)).OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)];

        /// <summary>
        /// Reads the settings from the plugin settings.
        /// </summary>
        /// <param name="pluginSettings">The plugin settings, or null.</param>
        /// <returns>The settings; the defaults where a value is missing.</returns>
        public static AtlasSettings From(IConfiguration pluginSettings)
        {
            var settings = new AtlasSettings();

            pluginSettings?.Bind(settings);
            settings.Name();

            return settings;
        }

        /// <summary>
        /// Gives every connection the name it is listed under.
        /// </summary>
        /// <returns>The settings.</returns>
        internal AtlasSettings Name()
        {
            foreach (var (name, connection) in Connections.Where(x => x.Value is not null))
            {
                connection.Name = name;
            }

            return this;
        }
    }
}
