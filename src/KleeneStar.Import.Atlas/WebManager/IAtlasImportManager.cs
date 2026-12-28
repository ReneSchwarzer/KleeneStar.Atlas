using KleeneStar.Import.Atlas.WebAtlas;
using System;
using System.Collections.Generic;
using WebExpress.WebCore.WebComponent;
using WebExpress.WebIndex;

namespace KleeneStar.Import.Atlas.WebManager
{
    /// <summary>
    /// A Jira project or Confluence space that can be imported.
    /// </summary>
    /// <param name="Id">The id, derived from connection and key.</param>
    /// <param name="Connection">The name of the connection.</param>
    /// <param name="Product">The product.</param>
    /// <param name="Key">The key.</param>
    /// <param name="Name">The name.</param>
    /// <param name="Backup">The name of the backup it is in, or <see langword="null"/> when the
    /// installation itself is read.</param>
    public sealed record AtlasSource(Guid Id, string Connection, AtlasProduct Product, string Key, string Name, string Backup = null) : IIndexItem;

    /// <summary>
    /// Lists what the connected installations offer and runs the imports, one after the other.
    /// </summary>
    public interface IAtlasImportManager : IComponentManager
    {
        /// <summary>
        /// Lists the projects and spaces of every connection and its backups. An installation is
        /// asked again after a few minutes, a backup is read again when the file changed.
        /// </summary>
        /// <returns>The sources by connection and name.</returns>
        IReadOnlyList<AtlasSource> GetSources();

        /// <summary>
        /// Returns a source.
        /// </summary>
        /// <param name="id">The id.</param>
        /// <returns>The source, or <see langword="null"/>.</returns>
        AtlasSource GetSource(Guid id);

        /// <summary>
        /// Asks an installation for its version, as a test of address and credentials.
        /// </summary>
        /// <param name="connection">The connection.</param>
        /// <returns>The version, or <see langword="null"/> when it does not tell.</returns>
        /// <exception cref="AtlasException">The installation cannot be read.</exception>
        string Test(AtlasConnection connection);

        /// <summary>
        /// Checks the backups of a connection.
        /// </summary>
        /// <param name="connection">The connection.</param>
        /// <returns>What to tell about each, and whether it can be used.</returns>
        IReadOnlyList<(bool Usable, AtlasNote Note)> TestBackups(AtlasConnection connection);

        /// <summary>
        /// Queues an import.
        /// </summary>
        /// <param name="options">What to import and where to.</param>
        /// <param name="ownerId">The account that acts for it.</param>
        /// <returns>The run.</returns>
        AtlasJob Start(AtlasImportOptions options, Guid ownerId);

        /// <summary>
        /// Runs an import at once, on the calling thread.
        /// </summary>
        /// <param name="job">The import.</param>
        void Run(AtlasJob job);

        /// <summary>
        /// Returns an import.
        /// </summary>
        /// <param name="id">The id.</param>
        /// <returns>The import, or <see langword="null"/>.</returns>
        AtlasJob GetJob(Guid id);

        /// <summary>
        /// Returns the imports since the last start, the latest first.
        /// </summary>
        /// <returns>The imports.</returns>
        IReadOnlyList<AtlasJob> GetJobs();
    }
}
