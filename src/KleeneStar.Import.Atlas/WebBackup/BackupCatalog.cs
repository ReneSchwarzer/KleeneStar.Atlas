using KleeneStar.Import.Atlas.WebAtlas;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// What a backup holds.
    /// </summary>
    /// <param name="Entries">The projects or spaces.</param>
    /// <param name="Problem">Why it cannot be used, or <see langword="null"/>.</param>
    internal sealed record BackupInfo(IReadOnlyList<(string Key, string Name)> Entries, AtlasNote Problem = null);

    /// <summary>
    /// Finds the backups of a connection and lists what is in them. Only reading a file from its
    /// first to its last record tells, which takes minutes for a large one; so it happens once
    /// per state of the file, in the background.
    /// </summary>
    internal static class BackupCatalog
    {
        private static readonly ConcurrentDictionary<string, (DateTime Changed, long Length, Task<BackupInfo> Info)> _known = new(StringComparer.OrdinalIgnoreCase);

        private static readonly object _gate = new();

        /// <summary>
        /// Finds the backups of a connection.
        /// </summary>
        /// <param name="connection">The connection.</param>
        /// <returns>The paths, by name.</returns>
        public static IReadOnlyList<string> Files(AtlasConnection connection)
        {
            if (!connection.HasBackup)
            {
                return [];
            }

            var path = Path.GetFullPath(connection.Backup.Trim());

            try
            {
                return File.Exists(path) ? [path]
                    : Directory.Exists(path) ? [.. Directory.EnumerateFiles(path, "*.zip").Order(StringComparer.OrdinalIgnoreCase)]
                    : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        /// <summary>
        /// Lists what the backups of a connection hold.
        /// </summary>
        /// <param name="connection">The connection.</param>
        /// <param name="patience">How long to wait for files that are being read.</param>
        /// <returns>The backups by name; one that is still being read has no content.</returns>
        public static IReadOnlyList<(string File, BackupInfo Info)> Read(AtlasConnection connection, TimeSpan patience)
        {
            var files = Files(connection).Select(x => (File: Path.GetFileName(x), Info: Info(x, connection.Product))).ToList();

            Task.WaitAll([.. files.Select(x => x.Info)], patience);

            return [.. files.Select(x => (x.File, x.Info.IsCompletedSuccessfully ? x.Info.Result : null))];
        }

        /// <summary>
        /// Starts the reading of a file, unless its state is known.
        /// </summary>
        private static Task<BackupInfo> Info(string path, AtlasProduct product)
        {
            lock (_gate)
            {
                var file = new FileInfo(path);
                var state = file.Exists ? (file.LastWriteTimeUtc, file.Length) : default;

                if (_known.TryGetValue($"{product} {path}", out var known) && (known.Changed, known.Length) == state)
                {
                    return known.Info;
                }

                var info = Task.Factory.StartNew(() => Scan(path, product), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                _known[$"{product} {path}"] = (state.Item1, state.Item2, info);

                return info;
            }
        }

        private static BackupInfo Scan(string path, AtlasProduct product)
        {
            try
            {
                using var archive = new BackupArchive(path, CancellationToken.None);

                return new BackupInfo(product == AtlasProduct.Jira ? JiraBackup.List(archive) : ConfluenceBackup.List(archive));
            }
            catch (AtlasException ex)
            {
                return new BackupInfo([], ex.Problem);
            }
            catch (Exception ex)
            {
                AtlasHub.Log?.Exception(ex);

                return new BackupInfo([], new AtlasNote("problem.damaged", Path.GetFileName(path), ex.Message));
            }
        }
    }
}
