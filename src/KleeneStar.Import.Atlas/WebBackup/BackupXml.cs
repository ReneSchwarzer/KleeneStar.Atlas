using KleeneStar.Import.Atlas.WebAtlas;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// Reads the records of a backup one after the other. These files reach several gigabytes, so
    /// nothing is kept, and only the tables and columns asked for are read at all: a backup
    /// also holds the password hashes of everybody.
    /// </summary>
    internal sealed class BackupXml : IDisposable
    {
        /// <summary>The root element of a backup of Jira.</summary>
        public const string Jira = "entity-engine-xml";

        /// <summary>The root element of an export of Confluence.</summary>
        public const string Confluence = "hibernate-generic";

        private readonly string _file;
        private readonly CleanReader _text;
        private readonly XmlReader _reader;
        private readonly IReadOnlyDictionary<string, HashSet<string>> _tables;
        private readonly long _length;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="stream">The content, which this reader closes.</param>
        /// <param name="length">Its length in bytes, for the share read.</param>
        /// <param name="file">The name of the backup, for messages.</param>
        /// <param name="tables">The columns to read by table, <c>Table: column column</c>.</param>
        /// <param name="token">What ends the reading early.</param>
        /// <exception cref="AtlasException">It is no XML.</exception>
        public BackupXml(Stream stream, long length, string file, IEnumerable<string> tables, CancellationToken token)
        {
            _file = file;
            _length = Math.Max(1, length);
            _text = new CleanReader(stream, token);
            _tables = tables
                .Select(x => x.Split(':', 2))
                .ToDictionary(x => x[0], x => x[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);

            // both products write characters XML does not know, for example as &#x1c;
            _reader = XmlReader.Create(_text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                CheckCharacters = false,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                CloseInput = true
            });

            Root = Guard(() =>
            {
                _reader.MoveToContent();

                var root = _reader.LocalName;

                _reader.Read();

                return root;
            });
        }

        /// <summary>
        /// Gets the name of the root element, which tells the product.
        /// </summary>
        public string Root { get; }

        /// <summary>
        /// Gets the share read, from 0 to 1.
        /// </summary>
        public double Share => Math.Min(1, (double)_text.Count / _length);

        /// <summary>
        /// Reads the next record of a table asked for.
        /// </summary>
        /// <returns>The record, or <see langword="null"/> at the end.</returns>
        /// <exception cref="AtlasException">The file is damaged.</exception>
        public BackupRow Next()
        {
            return Guard(() =>
            {
                while (!_reader.EOF)
                {
                    if (_reader.NodeType != XmlNodeType.Element)
                    {
                        _reader.Read();

                        continue;
                    }

                    var table = Root == Confluence ? _reader.GetAttribute("class") : _reader.LocalName;

                    if (table is null || !_tables.TryGetValue(table, out var columns))
                    {
                        _reader.Skip();

                        continue;
                    }

                    var row = new BackupRow(table);

                    if (Root == Confluence)
                    {
                        Object(row, columns);
                    }
                    else
                    {
                        Row(row, columns);
                    }

                    return row;
                }

                return null;
            });
        }

        /// <summary>
        /// Closes the file.
        /// </summary>
        public void Dispose()
        {
            _reader.Dispose();
        }

        /// <summary>
        /// Reads a row of Jira: short values are attributes, long ones elements.
        /// </summary>
        private void Row(BackupRow row, HashSet<string> columns)
        {
            while (_reader.MoveToNextAttribute())
            {
                if (columns.Contains(_reader.LocalName))
                {
                    row[_reader.LocalName] = Clean(_reader.Value);
                }
            }

            _reader.MoveToElement();
            Children(() =>
            {
                var name = _reader.LocalName;

                if (columns.Contains(name))
                {
                    row[name] = Text();
                }
                else
                {
                    _reader.Skip();
                }
            });
        }

        /// <summary>
        /// Reads an object of Confluence with its properties and collections.
        /// </summary>
        private void Object(BackupRow row, HashSet<string> columns)
        {
            Children(() =>
            {
                var name = _reader.GetAttribute("name");

                switch (_reader.LocalName)
                {
                    case "id":
                        row["id"] = Text();
                        break;
                    case "property" when columns.Contains(name ?? string.Empty):
                        row[name] = Text();
                        break;
                    case "collection" when columns.Contains(name ?? string.Empty):
                        Children(() =>
                        {
                            if (Text() is { Length: > 0 } id)
                            {
                                row.Add(name, id);
                            }
                        });
                        break;
                    default:
                        _reader.Skip();
                        break;
                }
            });
        }

        /// <summary>
        /// Calls an action at every element within the current one and moves behind it. The action
        /// has to move behind its element.
        /// </summary>
        private void Children(Action child)
        {
            if (_reader.IsEmptyElement)
            {
                _reader.Read();

                return;
            }

            _reader.Read();

            while (_reader.NodeType != XmlNodeType.EndElement && !_reader.EOF)
            {
                if (_reader.NodeType == XmlNodeType.Element)
                {
                    child();
                }
                else
                {
                    _reader.Read();
                }
            }

            _reader.Read();
        }

        /// <summary>
        /// Returns the text of the current element, or the id in it when it refers to another
        /// record, and moves behind it.
        /// </summary>
        private string Text()
        {
            if (_reader.IsEmptyElement)
            {
                _reader.Read();

                return null;
            }

            var text = new StringBuilder();
            string id = null;

            _reader.Read();

            while (_reader.NodeType != XmlNodeType.EndElement && !_reader.EOF)
            {
                if (_reader.NodeType == XmlNodeType.Element)
                {
                    if (_reader.LocalName == "id")
                    {
                        id = Text();
                    }
                    else
                    {
                        _reader.Skip();
                    }

                    continue;
                }

                if (_reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    text.Append(_reader.Value);
                }

                _reader.Read();
            }

            _reader.Read();

            return id ?? Clean(text.ToString());
        }

        /// <summary>
        /// Removes the characters nobody can read, which a character reference may bring in.
        /// </summary>
        private static string Clean(string text)
        {
            return text.Any(CleanReader.IsInvalid) ? string.Concat(text.Where(x => !CleanReader.IsInvalid(x))) : text;
        }

        private T Guard<T>(Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException)
            {
                throw new AtlasException("damaged", _file, ex.Message);
            }
        }

        /// <summary>
        /// Reads UTF-8 text and replaces the characters XML does not allow.
        /// </summary>
        private sealed class CleanReader(Stream stream, CancellationToken token) : TextReader
        {
            private readonly StreamReader _reader = new(stream, Encoding.UTF8, true, 65536);

            /// <summary>
            /// Gets the number of characters read, about the number of bytes.
            /// </summary>
            public long Count { get; private set; }

            public static bool IsInvalid(char character)
            {
                return character is < ' ' and not ('\t' or '\n' or '\r') or '\uFFFE' or '\uFFFF';
            }

            public override int Peek()
            {
                var next = _reader.Peek();

                return next >= 0 && IsInvalid((char)next) ? ' ' : next;
            }

            public override int Read()
            {
                var next = _reader.Read();

                Count++;

                return next >= 0 && IsInvalid((char)next) ? ' ' : next;
            }

            public override int Read(char[] buffer, int index, int count)
            {
                token.ThrowIfCancellationRequested();

                var read = _reader.Read(buffer, index, count);

                for (var i = index; i < index + read; i++)
                {
                    if (IsInvalid(buffer[i]))
                    {
                        buffer[i] = ' ';
                    }
                }

                Count += read;

                return read;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _reader.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
