using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Import.Atlas.WebMarkup;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// Reads a space from the XML export of Confluence.
    /// </summary>
    /// <remarks>
    /// The export holds the objects of Confluence as its database knows them, older versions and
    /// drafts included. Two objects that belong together name each other, but at times only one
    /// of the two does, so both directions are followed.
    /// </remarks>
    internal sealed partial class ConfluenceBackup : IConfluenceSource
    {
        private static readonly string[] _tables =
        [
            "Space:name key description homePage spaceStatus",
            "SpaceDescription:space bodyContents",
            "Page:" + Content + " parent children",
            "BlogPost:" + Content,
            "Comment:" + Content + " parent children",
            "Attachment:" + Content + " fileName fileSize contentType comment",
            "ContentProperty:name stringValue longValue content",
            "Labelling:label content",
            "Label:name namespace",
            "ConfluenceUserImpl:name lowerName email",
            "InternalUser:name lowerName displayName emailAddress",
            "ContentPermissionSet:type owningContent contentPermissions",
            "ContentPermission:owningSet type groupName userSubject userName"
        ];

        /// <summary>The columns pages, posts, comments and files share.</summary>
        private const string Content = "title version creationDate lastModificationDate contentStatus space creator creatorName lastModifier lastModifierName originalVersion originalVersionId versionComment containerContent content contentProperties labellings bodyContents contentPermissionSets";

        private readonly BackupArchive _archive;
        private readonly AtlasSettings _settings;
        private readonly Dictionary<string, Dictionary<string, BackupRow>> _rows = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Body, string Type)> _bodies = [];
        private readonly Dictionary<string, BackupRow> _users = [];
        private readonly Dictionary<string, BackupRow> _accounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string File, string Version), ZipArchiveEntry> _files = [];
        private readonly Dictionary<string, string> _parents = [];
        private readonly Dictionary<string, (int Users, int Groups)> _readers = [];
        private readonly BackupRow _space;
        private ILookup<string, BackupRow> _properties;
        private ILookup<string, BackupRow> _attachments;
        private ILookup<string, BackupRow> _comments;
        private ILookup<string, string> _labels;

        /// <summary>
        /// Initializes a new instance of the class and reads the export.
        /// </summary>
        /// <param name="path">The path of the ZIP file.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="settings">The settings.</param>
        /// <param name="job">The import.</param>
        /// <exception cref="AtlasException">The file is no export that can be read.</exception>
        public ConfluenceBackup(string path, AtlasConnection connection, AtlasSettings settings, AtlasJob job)
        {
            _settings = settings;
            _archive = new BackupArchive(path, job.Token);

            try
            {
                var descriptor = Check(_archive);

                _archive.SetZone(connection.TimeZone, descriptor.GetValueOrDefault("timezoneId"));
                job.Note("timezone", _archive.Name, _archive.ZoneName);
                Site = new AtlasSite(connection.BaseUri);

                using (var xml = Open(_archive, _tables))
                {
                    while (xml.Next() is { } row)
                    {
                        job.Advance(0.03 * xml.Share, "backup", _archive.Name, Percent(xml.Share / 2));

                        if (row.Id is not null)
                        {
                            Table(row.Table)[row.Id] = row;
                        }
                    }
                }

                _space = Table("Space").Values.FirstOrDefault(x => string.Equals(x["key"], job.Options.Key, StringComparison.OrdinalIgnoreCase))
                    ?? throw new AtlasException("notfound", _archive.Name, job.Options.Key);

                Connect();

                // the texts come last, those of older versions are most of the file
                var wanted = Table("Page").Values.Concat(Table("BlogPost").Values).Concat(Table("Comment").Values).Where(IsCurrent).Select(x => x.Id).ToHashSet();
                var owners = new[] { "Page", "BlogPost", "Comment", "SpaceDescription" }
                    .SelectMany(x => Table(x).Values)
                    .SelectMany(x => x.List("bodyContents").Select(y => (Body: y, Owner: x.Id)))
                    .DistinctBy(x => x.Body)
                    .ToDictionary(x => x.Body, x => x.Owner);

                if (_space["description"] is { } description)
                {
                    wanted.Add(description);
                }

                using var texts = Open(_archive, "BodyContent:body content bodyType");

                while (texts.Next() is { } row)
                {
                    job.Advance(0.03 + 0.02 * texts.Share, "backup", _archive.Name, Percent(0.5 + texts.Share / 2));

                    if ((row["content"] ?? owners.GetValueOrDefault(row.Id ?? string.Empty)) is { } owner && wanted.Contains(owner))
                    {
                        // the export takes the end of a CDATA section apart with a space; code may
                        // hold the same characters, so only an end is put together again
                        _bodies[owner] = (row["body"] is { } body ? SplitEnd().Replace(body, "]]>") : null, row["bodyType"]);
                    }
                }
            }
            catch
            {
                _archive.Dispose();

                throw;
            }
        }

        /// <summary>
        /// Gets the address of the installation. The export does not name it, the connection may.
        /// </summary>
        public AtlasSite Site { get; }

        /// <summary>
        /// Gets a value indicating whether the source holds the contents of files at all.
        /// </summary>
        public bool HasFiles => _archive.Entries.Any(x => x.Length > 0 && x.FullName.StartsWith("attachments/", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Lists the spaces in an export.
        /// </summary>
        /// <param name="archive">The export.</param>
        /// <returns>Keys and names.</returns>
        /// <exception cref="AtlasException">The file is no export that can be read.</exception>
        public static IReadOnlyList<(string Key, string Name)> List(BackupArchive archive)
        {
            Check(archive);

            using var xml = Open(archive, _tables[0]);
            var spaces = new List<(string, string)>();

            while (xml.Next() is { } space)
            {
                if (space["key"] is { } key && !string.Equals(space["spaceStatus"], "ARCHIVED", StringComparison.OrdinalIgnoreCase))
                {
                    spaces.Add((key, space["name"] ?? key));
                }
            }

            return spaces;
        }

        /// <summary>
        /// Returns the space.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The space.</returns>
        public JsonElement Space(string key)
        {
            var description = _space["description"] is { } id ? string.Concat(Nodes(id).Select(x => x.InnerText())).Trim() : null;

            return Element(new JsonObject
            {
                ["key"] = _space["key"],
                ["name"] = _space["name"],
                ["description"] = new JsonObject { ["plain"] = new JsonObject { ["value"] = description } },
                ["homepage"] = new JsonObject { ["id"] = _space["homePage"] }
            });
        }

        /// <summary>
        /// Lists the published contents of a type.
        /// </summary>
        /// <param name="spaceKey">The key of the space.</param>
        /// <param name="type"><c>page</c> or <c>blogpost</c>.</param>
        /// <returns>The contents without their texts.</returns>
        public IEnumerable<JsonElement> Contents(string spaceKey, string type)
        {
            return Table(type == "page" ? "Page" : "BlogPost").Values
                .Where(x => IsCurrent(x) && (x["space"] is null || x["space"] == _space.Id))
                .OrderBy(x => x["creationDate"], StringComparer.Ordinal)
                .Select(x => Element(new JsonObject
                {
                    ["id"] = x.Id,
                    ["type"] = type,
                    ["title"] = x["title"],
                    ["ancestors"] = Ancestors(x.Id),
                    ["history"] = History(x),
                    ["version"] = Version(x),
                    ["metadata"] = new JsonObject
                    {
                        ["labels"] = new JsonObject { ["results"] = new JsonArray([.. _labels[x.Id].Distinct().Select(y => new JsonObject { ["name"] = y })]) }
                    }
                }));
        }

        /// <summary>
        /// Reads the text of a page, blog post or comment.
        /// </summary>
        /// <param name="content">The content as listed.</param>
        /// <returns>The nodes.</returns>
        public List<MarkupNode> Markup(JsonElement content)
        {
            return Nodes(content.Text("id"));
        }

        /// <summary>
        /// Returns who may read a page.
        /// </summary>
        /// <param name="content">The content as listed.</param>
        /// <returns>How many users and groups the page names itself.</returns>
        public JsonElement Readers(JsonElement content)
        {
            var (users, groups) = _readers.GetValueOrDefault(content.Text("id"));

            return Element(new JsonObject { ["user"] = new JsonObject { ["size"] = users }, ["group"] = new JsonObject { ["size"] = groups } });
        }

        /// <summary>
        /// Lists the files of a page.
        /// </summary>
        /// <param name="pageId">The page.</param>
        /// <returns>The files in their latest version.</returns>
        public IEnumerable<JsonElement> Files(string pageId)
        {
            foreach (var file in _attachments[pageId])
            {
                var type = file["contentType"] ?? Property(file.Id, "MEDIA_TYPE");

                yield return Element(new JsonObject
                {
                    // the REST interface tells files from pages by this prefix; the derived id has
                    // to be the same
                    ["id"] = "att" + file.Id,
                    ["title"] = file["title"] ?? file["fileName"],
                    ["version"] = Version(file),
                    ["extensions"] = new JsonObject
                    {
                        ["mediaType"] = type,
                        ["fileSize"] = long.TryParse(file["fileSize"] ?? Property(file.Id, "FILESIZE"), out var size) ? size : 0,
                        ["comment"] = file["versionComment"] ?? file["comment"]
                    }
                });
            }
        }

        /// <summary>
        /// Lists the comments of a page, answers included.
        /// </summary>
        /// <param name="pageId">The page.</param>
        /// <returns>The comments.</returns>
        public IEnumerable<JsonElement> Comments(string pageId)
        {
            return _comments[pageId].Select(x => Element(new JsonObject
            {
                ["id"] = x.Id,
                ["ancestors"] = Ancestors(x.Id),
                ["history"] = History(x),
                ["version"] = Version(x),
                ["extensions"] = new JsonObject { ["inlineProperties"] = new JsonObject { ["originalSelection"] = Property(x.Id, "inline-original-selection") } }
            }));
        }

        /// <summary>
        /// Returns the name a person is shown by.
        /// </summary>
        /// <param name="key">The key of the person, or <see langword="null"/>.</param>
        /// <param name="name">The user name, or <see langword="null"/>.</param>
        /// <returns>The name, or <see langword="null"/> when nobody is known by it.</returns>
        public string Person(string key, string name)
        {
            return Person(key ?? name) is { } person ? person["displayName"]?.ToString() ?? person["username"]?.ToString() : null;
        }

        /// <summary>
        /// Checks whether the content of a file is in the export.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>False when the export was made without files.</returns>
        public bool Has(JsonElement file)
        {
            return Entry(file) is not null;
        }

        /// <summary>
        /// Reads a file.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>The content, or <see langword="null"/> when it cannot be read.</returns>
        public byte[] Download(JsonElement file)
        {
            return Entry(file) is { } entry ? BackupArchive.Read(entry, Math.Max(1, _settings.MaxAttachmentMegabytes) * 1024L * 1024L) : null;
        }

        /// <summary>
        /// Closes the export.
        /// </summary>
        public void Dispose()
        {
            _archive.Dispose();
        }

        /// <summary>
        /// Refuses an export of the cloud and of a version before 8, as far as it names either.
        /// </summary>
        private static Dictionary<string, string> Check(BackupArchive archive)
        {
            var descriptor = archive.Properties("exportDescriptor.properties");

            if (string.Equals(descriptor.GetValueOrDefault("source"), "cloud", StringComparison.OrdinalIgnoreCase))
            {
                throw new AtlasException("cloud", archive.Name);
            }

            var version = descriptor.GetValueOrDefault("createdByVersionNumber");

            if (int.TryParse(version?.Split('.')[0], out var major) && major < AtlasClient.MinimumVersion)
            {
                throw new AtlasException("version", archive.Name, version);
            }

            return descriptor;
        }

        private static BackupXml Open(BackupArchive archive, params string[] tables)
        {
            var xml = archive.Open(tables);

            if (xml.Root == BackupXml.Confluence)
            {
                return xml;
            }

            xml.Dispose();

            throw new AtlasException("backupkind", archive.Name, nameof(AtlasProduct.Confluence));
        }

        /// <summary>
        /// Brings together what belongs together, whichever of the two names the other.
        /// </summary>
        private void Connect()
        {
            foreach (var user in Table("ConfluenceUserImpl").Values)
            {
                _users[user.Id] = user;

                if (user["name"] is { } name)
                {
                    _users.TryAdd(name, user);
                }
            }

            foreach (var account in Table("InternalUser").Values.Where(x => (x["lowerName"] ?? x["name"]) is not null))
            {
                _accounts.TryAdd(account["lowerName"] ?? account["name"], account);
            }

            foreach (var table in new[] { "Page", "Comment" })
            {
                foreach (var row in Table(table).Values)
                {
                    if (row["parent"] is { } parent)
                    {
                        _parents[row.Id] = parent;
                    }

                    foreach (var child in row.List("children").Where(Table(table).ContainsKey))
                    {
                        _parents.TryAdd(child, row.Id);
                    }
                }
            }

            var contents = new[] { "Page", "BlogPost", "Comment", "Attachment" }.SelectMany(x => Table(x).Values).ToList();

            _properties = Owned("ContentProperty", "content", contents, "contentProperties");
            _labels = Owned("Labelling", "content", contents, "labellings")
                .SelectMany(x => x.Select(y => (Owner: x.Key, Label: Table("Label").GetValueOrDefault(y["label"] ?? string.Empty))))
                .Where(x => x.Label?["name"] is not null && x.Label["namespace"] is null or "global")
                .ToLookup(x => x.Owner, x => x.Label["name"]);
            _attachments = Table("Attachment").Values.Where(IsCurrent)
                .Where(x => (x["containerContent"] ?? x["content"]) is not null)
                .OrderBy(x => x["creationDate"], StringComparer.Ordinal)
                .ToLookup(x => x["containerContent"] ?? x["content"]);
            _comments = Table("Comment").Values.Where(IsCurrent)
                .Where(x => (x["containerContent"] ?? x["content"]) is not null)
                .ToLookup(x => x["containerContent"] ?? x["content"]);

            var permissions = Owned("ContentPermission", "owningSet", Table("ContentPermissionSet").Values, "contentPermissions");

            var owners = contents.SelectMany(x => x.List("contentPermissionSets").Select(y => (Set: y, Owner: x.Id))).ToLookup(x => x.Set, x => x.Owner);

            // a page names a set the export does not contain: nobody can tell for whom it is closed
            foreach (var owner in owners.Where(x => !Table("ContentPermissionSet").ContainsKey(x.Key)).SelectMany(x => x))
            {
                _readers[owner] = (1, 0);
            }

            foreach (var set in Table("ContentPermissionSet").Values.Where(x => !string.Equals(x["type"], "Edit", StringComparison.OrdinalIgnoreCase)))
            {
                if ((set["owningContent"] ?? owners[set.Id].FirstOrDefault()) is not { } content)
                {
                    continue;
                }

                var (users, groups) = _readers.GetValueOrDefault(content);

                // a permission the export names but does not contain still closes the page
                var named = Math.Max(permissions[set.Id].Count(), set.List("contentPermissions").Count);
                var group = permissions[set.Id].Count(x => x["groupName"] is not null);

                _readers[content] = (users + named - group, groups + group);
            }

            foreach (var entry in _archive.Entries)
            {
                if (AttachmentPath().Match(entry.FullName) is { Success: true } match)
                {
                    _files[(match.Groups[1].Value, match.Groups[2].Value)] = entry;
                }
            }
        }

        /// <summary>
        /// Returns the records of a table by the one they belong to.
        /// </summary>
        private ILookup<string, BackupRow> Owned(string table, string column, IEnumerable<BackupRow> owners, string collection)
        {
            var named = owners.SelectMany(x => x.List(collection).Select(y => (Id: y, Owner: x.Id))).ToLookup(x => x.Id, x => x.Owner);

            return Table(table).Values
                .Select(x => (Owner: x[column] ?? named[x.Id].FirstOrDefault(), Row: x))
                .Where(x => x.Owner is not null)
                .ToLookup(x => x.Owner, x => x.Row);
        }

        private Dictionary<string, BackupRow> Table(string name)
        {
            if (!_rows.TryGetValue(name, out var table))
            {
                _rows[name] = table = [];
            }

            return table;
        }

        private string Property(string id, string name)
        {
            var row = _properties[id].FirstOrDefault(x => string.Equals(x["name"], name, StringComparison.OrdinalIgnoreCase));

            return row?["stringValue"] ?? row?["longValue"];
        }

        /// <summary>
        /// Returns what stands above a page or comment, the top first.
        /// </summary>
        private JsonArray Ancestors(string id)
        {
            var above = new List<string>();

            while (_parents.TryGetValue(id, out id) && !above.Contains(id))
            {
                above.Insert(0, id);
            }

            return new JsonArray([.. above.Select(x => new JsonObject { ["id"] = x })]);
        }

        private JsonObject History(BackupRow row)
        {
            return new JsonObject
            {
                ["createdBy"] = Person(row["creator"] ?? row["creatorName"]),
                ["createdDate"] = _archive.Moment(row["creationDate"])
            };
        }

        private JsonObject Version(BackupRow row)
        {
            return new JsonObject
            {
                ["number"] = int.TryParse(row["version"], out var number) ? number : 1,
                ["when"] = _archive.Moment(row["lastModificationDate"]),
                ["by"] = Person(row["lastModifier"] ?? row["lastModifierName"])
            };
        }

        private JsonObject Person(string key)
        {
            if (key is null)
            {
                return null;
            }

            var user = _users.GetValueOrDefault(key);
            var name = user?["name"] ?? user?["lowerName"];
            var account = _accounts.GetValueOrDefault(name ?? key);

            return new JsonObject
            {
                ["userKey"] = key,
                ["username"] = name ?? account?["name"],
                ["displayName"] = account?["displayName"] ?? name,
                ["email"] = account?["emailAddress"] ?? user?["email"]
            };
        }

        /// <summary>
        /// Reads a stored text. Very old ones are still in the markup of the first versions.
        /// </summary>
        private List<MarkupNode> Nodes(string id)
        {
            var (body, type) = _bodies.GetValueOrDefault(id ?? string.Empty);

            return type == "0" ? new WikiMarkup().Parse(body) : MarkupNode.Parse(body);
        }

        /// <summary>
        /// Finds a file in the archive: <c>attachments/page/file/version</c>.
        /// </summary>
        private ZipArchiveEntry Entry(JsonElement file)
        {
            var id = file.Text("id")?["att".Length..] ?? string.Empty;
            var version = file.Text("version", "number") ?? "1";

            return Property(id, "FILESTORE_ID") is { } stored && _archive.Find("attachments/" + stored) is { } entry
                ? entry
                : _files.GetValueOrDefault((id, version));
        }

        /// <summary>
        /// Checks whether a content is neither a draft, nor deleted, nor an older version.
        /// </summary>
        private static bool IsCurrent(BackupRow row)
        {
            return row["contentStatus"] is null or "current" && row["originalVersion"] is null && row["originalVersionId"] is null;
        }

        private static string Percent(double share)
        {
            return ((int)(share * 100)).ToString(CultureInfo.InvariantCulture);
        }

        private static JsonElement Element(JsonObject value)
        {
            return JsonSerializer.SerializeToElement(value);
        }

        [GeneratedRegex(@"\]\] >(?=\s*(?:</|$)|<!\[CDATA\[)")]
        private static partial Regex SplitEnd();

        [GeneratedRegex(@"^attachments/\d+/(\d+)/(\d+)(?:\.[^/]*)?$", RegexOptions.IgnoreCase)]
        private static partial Regex AttachmentPath();
    }
}
