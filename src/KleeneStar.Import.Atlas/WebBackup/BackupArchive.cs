using KleeneStar.Import.Atlas.WebAtlas;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// The ZIP file of a backup.
    /// </summary>
    internal sealed class BackupArchive : IDisposable
    {
        private static readonly string[] _moments = ["yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd"];

        private readonly ZipArchive _zip;
        private readonly CancellationToken _token;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="path">The path of the file.</param>
        /// <param name="token">What ends the reading early.</param>
        /// <exception cref="AtlasException">The file cannot be opened.</exception>
        public BackupArchive(string path, CancellationToken token)
        {
            Name = Path.GetFileName(path);
            Folder = Path.GetDirectoryName(path);
            _token = token;

            try
            {
                _zip = ZipFile.OpenRead(path);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                throw new AtlasException("damaged", Name, ex.Message);
            }
        }

        /// <summary>
        /// Gets the name of the file.
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// Gets the folder the file lies in.
        /// </summary>
        public string Folder { get; }

        /// <summary>
        /// Gets the files in it.
        /// </summary>
        public IEnumerable<ZipArchiveEntry> Entries => _zip.Entries;

        /// <summary>
        /// Gets the zone the times of the backup are in; they carry none.
        /// </summary>
        public TimeZoneInfo Zone { get; private set; } = TimeZoneInfo.Local;

        /// <summary>
        /// Gets the name of the zone as the settings take it, on Windows too.
        /// </summary>
        public string ZoneName => TimeZoneInfo.TryConvertWindowsIdToIanaId(Zone.Id, out var name) ? name : Zone.Id;

        /// <summary>
        /// Returns a file by its exact name.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns>The file, or <see langword="null"/>.</returns>
        public ZipArchiveEntry Find(string name)
        {
            return _zip.Entries.FirstOrDefault(x => string.Equals(x.FullName, name, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Opens the records.
        /// </summary>
        /// <param name="tables">The columns to read by table.</param>
        /// <returns>The reader.</returns>
        /// <exception cref="AtlasException">The file is no backup.</exception>
        public BackupXml Open(params IEnumerable<string> tables)
        {
            var entry = Find("entities.xml") ?? throw new AtlasException("nobackup", Name);

            return new BackupXml(entry.Open(), entry.Length, Name, tables, _token);
        }

        /// <summary>
        /// Reads a file of the archive.
        /// </summary>
        /// <param name="entry">The file.</param>
        /// <param name="limit">The largest size taken.</param>
        /// <returns>The content, or <see langword="null"/> when it is larger or damaged.</returns>
        public static byte[] Read(ZipArchiveEntry entry, long limit)
        {
            try
            {
                using var stream = entry.Open();

                return Read(stream, limit);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException)
            {
                return null;
            }
        }

        /// <summary>
        /// Reads a stream up to a limit; the size an archive tells may be wrong.
        /// </summary>
        /// <param name="stream">The stream.</param>
        /// <param name="limit">The largest size taken.</param>
        /// <returns>The content, or <see langword="null"/> when it is larger.</returns>
        public static byte[] Read(Stream stream, long limit)
        {
            using var content = new MemoryStream();
            var buffer = new byte[81920];
            int read;

            while ((read = stream.Read(buffer)) > 0)
            {
                if (content.Length + read > limit)
                {
                    return null;
                }

                content.Write(buffer, 0, read);
            }

            return content.ToArray();
        }

        /// <summary>
        /// Reads a file of names and values as Java writes it.
        /// </summary>
        /// <param name="name">The name of the file.</param>
        /// <returns>The values, none when there is no such file.</returns>
        public Dictionary<string, string> Properties(string name)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (Find(name) is not { } entry || Read(entry, 1024 * 1024) is not { } content)
            {
                return result;
            }

            foreach (var line in System.Text.Encoding.Latin1.GetString(content).Split('\n').Select(x => x.Trim()))
            {
                var split = line.IndexOf('=');

                if (split > 0 && line[0] is not ('#' or '!'))
                {
                    result[line[..split].Trim()] = line[(split + 1)..].Trim().Replace("\\:", ":").Replace("\\=", "=").Replace("\\\\", "\\");
                }
            }

            return result;
        }

        /// <summary>
        /// Sets the zone of the times: the one of the settings, else the one the backup names,
        /// else the one of this server.
        /// </summary>
        /// <param name="configured">The zone of the settings, or <see langword="null"/>.</param>
        /// <param name="named">The zone the backup names, or <see langword="null"/>.</param>
        /// <exception cref="AtlasException">The zone of the settings is unknown.</exception>
        public void SetZone(string configured, string named)
        {
            if (!string.IsNullOrWhiteSpace(configured))
            {
                Zone = TimeZoneInfo.TryFindSystemTimeZoneById(configured.Trim(), out var zone) ? zone : throw new AtlasException("timezone", configured);
            }
            else if (!string.IsNullOrWhiteSpace(named) && TimeZoneInfo.TryFindSystemTimeZoneById(named, out var own))
            {
                Zone = own;
            }
        }

        /// <summary>
        /// Returns a time of the backup as the REST interface would write it.
        /// </summary>
        /// <param name="text">The time without a zone.</param>
        /// <returns>The time in UTC, or <see langword="null"/>.</returns>
        public string Moment(string text)
        {
            if (!DateTime.TryParseExact(text, _moments, CultureInfo.InvariantCulture, DateTimeStyles.None, out var moment))
            {
                return null;
            }

            // the hour a change of the clocks leaves out may still occur; it takes the offset before
            return (moment - Zone.GetUtcOffset(moment)).ToString("yyyy-MM-dd'T'HH:mm:ss.FFF'Z'", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Returns the day of a time that stands for a day only.
        /// </summary>
        /// <param name="text">The time.</param>
        /// <returns>The day, or <see langword="null"/>.</returns>
        public static string Day(string text)
        {
            return text is { Length: >= 10 } ? text[..10] : null;
        }

        /// <summary>
        /// Closes the file.
        /// </summary>
        public void Dispose()
        {
            _zip.Dispose();
        }
    }
}
