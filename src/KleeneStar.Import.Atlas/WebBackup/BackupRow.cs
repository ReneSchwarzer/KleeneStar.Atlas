using System;
using System.Collections.Generic;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// A record of a backup: a row of a table of Jira or an object of Confluence.
    /// </summary>
    internal sealed class BackupRow
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, List<string>> _lists;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="table">The table or class.</param>
        public BackupRow(string table)
        {
            Table = table;
        }

        /// <summary>
        /// Gets the table or class.
        /// </summary>
        public string Table { get; }

        /// <summary>
        /// Gets the id.
        /// </summary>
        public string Id => this["id"];

        /// <summary>
        /// Gets or sets a value; for a reference it is the id of the other record. An empty value
        /// counts as none.
        /// </summary>
        /// <param name="column">The column, in any case.</param>
        /// <returns>The value, or <see langword="null"/>.</returns>
        public string this[string column]
        {
            get => _values.GetValueOrDefault(column);
            set
            {
                if (string.IsNullOrEmpty(value))
                {
                    _values.Remove(column);
                }
                else
                {
                    _values[column] = value;
                }
            }
        }

        /// <summary>
        /// Returns the ids a collection names.
        /// </summary>
        /// <param name="name">The collection.</param>
        /// <returns>The ids.</returns>
        public IReadOnlyList<string> List(string name)
        {
            return _lists?.GetValueOrDefault(name) ?? [];
        }

        /// <summary>
        /// Adds an id to a collection.
        /// </summary>
        /// <param name="name">The collection.</param>
        /// <param name="id">The id.</param>
        public void Add(string name, string id)
        {
            _lists ??= new(StringComparer.OrdinalIgnoreCase);

            if (!_lists.TryGetValue(name, out var list))
            {
                _lists[name] = list = [];
            }

            list.Add(id);
        }
    }
}
