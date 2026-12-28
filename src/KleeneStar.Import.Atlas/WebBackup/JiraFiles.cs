using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// The attachments of a project. The backup of Jira does not hold them: they are the folder
    /// <c>data/attachments</c> of its home directory, copied beside the backup or into it.
    /// </summary>
    internal sealed partial class JiraFiles
    {
        private readonly Dictionary<string, Func<long, byte[]>> _files = [];

        /// <summary>
        /// Initializes a new instance of the class. A file is named after the id of the attachment,
        /// the folders between it and the project differ between the versions of Jira.
        /// </summary>
        /// <param name="archive">The backup.</param>
        /// <param name="projectKeys">The key of the project and the one it was created with, which
        /// names its folder.</param>
        public JiraFiles(BackupArchive archive, params IEnumerable<string> projectKeys)
        {
            // a key becomes part of a path
            var keys = projectKeys.Where(x => x is not null && ProjectKey().IsMatch(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var entry in archive.Entries)
            {
                if (EntryPath().Match(entry.FullName) is { Success: true } match && keys.Contains(match.Groups[1].Value))
                {
                    Add(entry.FullName, limit => BackupArchive.Read(entry, limit));
                }
            }

            foreach (var folder in new[] { "attachments", Path.Combine("data", "attachments") }.SelectMany(x => keys.Select(y => Path.Combine(archive.Folder, x, y))).Where(Directory.Exists))
            {
                foreach (var path in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
                {
                    Add(path, limit => ReadFile(path, limit));
                }
            }
        }

        /// <summary>
        /// Gets the number of files.
        /// </summary>
        public int Count => _files.Count;

        /// <summary>
        /// Checks whether a file is there.
        /// </summary>
        /// <param name="id">The id of the attachment.</param>
        /// <returns>True when it is.</returns>
        public bool Has(string id)
        {
            return id is not null && _files.ContainsKey(id);
        }

        /// <summary>
        /// Reads a file.
        /// </summary>
        /// <param name="id">The id of the attachment.</param>
        /// <param name="limit">The largest size taken.</param>
        /// <returns>The content, or <see langword="null"/>.</returns>
        public byte[] Read(string id, long limit)
        {
            return id is not null && _files.TryGetValue(id, out var read) ? read(limit) : null;
        }

        private void Add(string path, Func<long, byte[]> read)
        {
            var parts = path.Split('/', '\\');

            // the previews lie beside the files under the same number
            if (FileName().Match(parts[^1]) is { Success: true } match && !parts.Contains("thumbs", StringComparer.OrdinalIgnoreCase))
            {
                _files.TryAdd(match.Groups[1].Value, read);
            }
        }

        private static byte[] ReadFile(string path, long limit)
        {
            try
            {
                using var stream = File.OpenRead(path);

                return BackupArchive.Read(stream, limit);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9_]*$")]
        private static partial Regex ProjectKey();

        [GeneratedRegex(@"^(?:data/)?attachments/([^/]+)/", RegexOptions.IgnoreCase)]
        private static partial Regex EntryPath();

        [GeneratedRegex(@"^(\d+)(?:_.*)?$")]
        private static partial Regex FileName();
    }
}
