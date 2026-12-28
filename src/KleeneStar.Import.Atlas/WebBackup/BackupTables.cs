using KleeneStar.Import.Atlas.WebAtlas;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Xml;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// Reads the tables plugins of Jira keep for themselves (<c>activeobjects.xml</c>): the names
    /// of the columns first, then the rows with one element per column.
    /// </summary>
    internal sealed class BackupTables : IDisposable
    {
        private readonly XmlReader _reader;
        private readonly string _file;
        private readonly CancellationToken _token;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="stream">The content, which this reader closes.</param>
        /// <param name="file">The name of the backup, for messages.</param>
        /// <param name="token">What ends the reading early.</param>
        public BackupTables(Stream stream, string file, CancellationToken token)
        {
            _file = file;
            _token = token;
            _reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CheckCharacters = false, CloseInput = true });
        }

        /// <summary>
        /// Reads the rows of a table.
        /// </summary>
        /// <param name="table">The table.</param>
        /// <returns>The rows.</returns>
        /// <exception cref="AtlasException">The file is damaged.</exception>
        public IReadOnlyList<BackupRow> Read(string table)
        {
            var rows = new List<BackupRow>();

            try
            {
                while (_reader.ReadToFollowing("data"))
                {
                    _token.ThrowIfCancellationRequested();

                    if (string.Equals(_reader.GetAttribute("tableName"), table, StringComparison.OrdinalIgnoreCase))
                    {
                        using var data = _reader.ReadSubtree();

                        Data(data, table, rows);
                    }
                }
            }
            catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException)
            {
                throw new AtlasException("damaged", _file, ex.Message);
            }

            return rows;
        }

        /// <summary>
        /// Closes the file.
        /// </summary>
        public void Dispose()
        {
            _reader.Dispose();
        }

        private static void Data(XmlReader data, string table, List<BackupRow> rows)
        {
            var columns = new List<string>();

            while (data.Read())
            {
                if (data.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (data.LocalName == "column")
                {
                    columns.Add(data.GetAttribute("name"));
                }
                else if (data.LocalName == "row")
                {
                    var row = new BackupRow(table);
                    using var cells = data.ReadSubtree();
                    var index = 0;

                    cells.Read();
                    cells.Read();

                    while (!cells.EOF && index < columns.Count)
                    {
                        if (cells.NodeType != XmlNodeType.Element)
                        {
                            cells.Read();

                            continue;
                        }

                        row[columns[index++] ?? string.Empty] = cells.ReadElementContentAsString();
                    }

                    rows.Add(row);
                }
            }
        }
    }
}
