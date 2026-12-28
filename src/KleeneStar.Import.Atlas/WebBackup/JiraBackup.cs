using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Import.Atlas.WebMarkup;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// Reads a project from the XML backup of Jira.
    /// </summary>
    /// <remarks>
    /// The backup holds the tables of the whole installation. They are read twice: the first time
    /// for what all projects share and to find the issues, the second time for what belongs to
    /// the issues of this project, since their comments may come before them.
    /// </remarks>
    internal sealed class JiraBackup : IJiraSource
    {
        private const string EpicLink = "Epic-Story Link";

        /// <summary>The tables that say what the backup is.</summary>
        private static readonly string[] _origin = ["Project:id key originalkey name description projecttype", "OSPropertyEntry:id propertyKey", "OSPropertyString:id value"];

        /// <summary>The tables all projects share. The users are read without their credentials.</summary>
        private static readonly string[] _shared =
        [
            .. _origin,
            "Issue:id key number project",
            "IssueType:id name description style",
            "Status:id name description statuscategory",
            "Priority:id name description sequence",
            "Resolution:id name",
            "Component:id name",
            "Version:id name",
            "CustomField:id name customfieldtypekey",
            "CustomFieldOption:id value",
            "IssueLinkType:id linkname inward outward style",
            "SchemeIssueSecurityLevels:id name",
            "Workflow:id name descriptor",
            "WorkflowSchemeEntity:id scheme workflow issuetype",
            "NodeAssociation:sourceNodeId sourceNodeEntity sinkNodeId sinkNodeEntity associationType",
            "ApplicationUser:id userKey lowerUserName",
            "User:id userName lowerUserName displayName emailAddress active"
        ];

        /// <summary>The tables of the issues, with the column that names the issue first.</summary>
        private static readonly string[] _owned =
        [
            "Issue:id key number project type summary description environment priority resolution status created updated duedate resolutiondate reporter assignee creator security timeoriginalestimate timeestimate timespent",
            "Action:issue id type author body level rolelevel created",
            "FileAttachment:issue id mimetype filename created filesize author",
            "CustomFieldValue:issue id customfield parentkey stringvalue numbervalue textvalue datevalue",
            "Label:issue id label fieldid",
            "NodeAssociation:sourceNodeId sourceNodeEntity sinkNodeId sinkNodeEntity associationType",
            "RemoteIssueLink:issueid id url title",
            "IssueLink:source destination id linktype",
            "EntityProperty:entityId entityName key propertyKey value"
        ];

        private readonly BackupArchive _archive;
        private readonly AtlasSettings _settings;
        private readonly AtlasJob _job;
        private readonly BackupRow _project;
        private readonly JiraFiles _files;
        private readonly Dictionary<string, Dictionary<string, BackupRow>> _rows = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<BackupRow>> _children = [];
        private readonly Dictionary<string, (string Project, int Number)> _numbers = [];
        private readonly Dictionary<string, BackupRow> _keys = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, BackupRow> _accounts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, JiraWorkflow> _workflows = [];
        private readonly Dictionary<string, bool> _internal = [];
        private readonly Dictionary<string, string> _sprints = [];
        private readonly WikiMarkup _markup;

        /// <summary>
        /// Initializes a new instance of the class and reads the backup.
        /// </summary>
        /// <param name="path">The path of the ZIP file.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="settings">The settings.</param>
        /// <param name="job">The import.</param>
        /// <exception cref="AtlasException">The file is no backup that can be read.</exception>
        public JiraBackup(string path, AtlasConnection connection, AtlasSettings settings, AtlasJob job)
        {
            _settings = settings;
            _job = job;
            _archive = new BackupArchive(path, job.Token);

            try
            {
                _archive.SetZone(connection.TimeZone, null);
                job.Note("timezone", _archive.Name, _archive.ZoneName);

                var scheme = ReadShared();
                var address = Check(_archive, Table("OSPropertyEntry").Values, Table("OSPropertyString"));

                _project = Table("Project").Values.FirstOrDefault(x => string.Equals(x["key"], job.Options.Key, StringComparison.OrdinalIgnoreCase))
                    ?? throw new AtlasException("notfound", _archive.Name, job.Options.Key);
                Site = new AtlasSite(new AtlasConnection { Url = address }.BaseUri ?? connection.BaseUri);

                foreach (var user in Table("ApplicationUser").Values.Where(x => x["userKey"] is not null))
                {
                    _keys.TryAdd(user["userKey"], user);
                }

                // the same name may exist in several directories; the active account counts
                foreach (var user in Table("User").Values.Where(x => x["lowerUserName"] is not null).OrderByDescending(x => x["active"] == "1"))
                {
                    _accounts.TryAdd(user["lowerUserName"], user);
                }

                ReadOwned();
                ReadSprints();
                ReadWorkflows(scheme.GetValueOrDefault(_project.Id));

                _files = new JiraFiles(_archive, _project["key"], _project["originalkey"]);

                var projects = Table("Project").Values.Select(x => x["key"]).ToHashSet(StringComparer.Ordinal);

                _markup = new WikiMarkup(x => Person(x)?["displayName"]?.ToString(), projects.Contains);
            }
            catch
            {
                _archive.Dispose();

                throw;
            }
        }

        /// <summary>
        /// Gets the address of the installation as the backup names it.
        /// </summary>
        public AtlasSite Site { get; }

        /// <summary>
        /// Gets a value indicating whether the source holds the contents of files at all.
        /// </summary>
        public bool HasFiles => _files.Count > 0;

        /// <summary>
        /// Lists the projects in a backup.
        /// </summary>
        /// <param name="archive">The backup.</param>
        /// <returns>Keys and names.</returns>
        /// <exception cref="AtlasException">The file is no backup that can be read.</exception>
        public static IReadOnlyList<(string Key, string Name)> List(BackupArchive archive)
        {
            using var xml = Open(archive, _origin);
            var projects = new List<(string, string)>();
            var entries = new List<BackupRow>();
            var values = new Dictionary<string, BackupRow>();

            while (xml.Next() is { } row)
            {
                switch (row.Table)
                {
                    case "Project" when row["key"] is { } key:
                        projects.Add((key, row["name"] ?? key));
                        break;
                    case "OSPropertyEntry" when row["propertyKey"]?.StartsWith("jira.", StringComparison.Ordinal) == true:
                        entries.Add(row);
                        break;
                    case "OSPropertyString" when row.Id is not null:
                        values[row.Id] = row;
                        break;
                }
            }

            Check(archive, entries, values);

            return projects;
        }

        /// <summary>
        /// Returns the project.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The project.</returns>
        public JsonElement Project(string key)
        {
            return Element(new JsonObject
            {
                ["key"] = _project["key"],
                ["name"] = _project["name"],
                ["description"] = _project["description"],
                ["projectTypeKey"] = _project["projecttype"]
            });
        }

        /// <summary>
        /// Lists the issue types the project uses, with the statuses of their workflow.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The types.</returns>
        public JsonElement Types(string projectKey)
        {
            return JsonSerializer.SerializeToElement(new JsonArray
            ([
                .. Issues().Where(x => x["type"] is not null).GroupBy(x => x["type"]).Select(x => new JsonObject
                {
                    ["id"] = x.Key,
                    ["name"] = Name("IssueType", x.Key),
                    ["statuses"] = new JsonArray([.. (Workflow(x.Key)?.Statuses ?? []).Concat(x.Select(y => y["status"])).Where(y => y is not null).Distinct().Select(Status)])
                })
            ]));
        }

        /// <summary>
        /// Lists the priorities.
        /// </summary>
        /// <returns>The priorities in their order.</returns>
        public JsonElement Priorities()
        {
            return JsonSerializer.SerializeToElement(new JsonArray
            ([
                .. Table("Priority").Values
                    .OrderBy(x => int.TryParse(x["sequence"], out var place) ? place : int.MaxValue)
                    .Select(x => new JsonObject { ["id"] = x.Id, ["name"] = x["name"], ["description"] = x["description"] })
            ]));
        }

        /// <summary>
        /// Lists the fields. Those of Jira itself have the names its English interface gives them.
        /// </summary>
        /// <returns>The definitions.</returns>
        public JsonElement Fields()
        {
            static JsonObject Field(string id, string name, string type, string items = null, string custom = null) => new()
            {
                ["id"] = id,
                ["name"] = name,
                ["schema"] = new JsonObject { ["type"] = type, ["items"] = items, ["custom"] = custom }
            };

            return JsonSerializer.SerializeToElement(new JsonArray
            ([
                Field("resolution", "Resolution", "resolution"),
                Field("resolutiondate", "Resolved", "datetime"),
                Field("duedate", "Due Date", "date"),
                Field("environment", "Environment", "string"),
                Field("components", "Component/s", "array", "component"),
                Field("versions", "Affects Version/s", "array", "version"),
                Field("fixVersions", "Fix Version/s", "array", "version"),
                .. Table("CustomField").Values.Select(x =>
                {
                    var (type, items) = Schema(x);

                    return Field("customfield_" + x.Id, x["name"], type, items, x["customfieldtypekey"]);
                })
            ]));
        }

        /// <summary>
        /// Returns the highest number an issue of the project has.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The number, 0 without an issue.</returns>
        public int Highest(string projectKey)
        {
            return _numbers.Values.Where(x => x.Project == _project.Id).Select(x => x.Number).DefaultIfEmpty().Max();
        }

        /// <summary>
        /// Reads the issues, the oldest first.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The issues, each with the number of all.</returns>
        public IEnumerable<(JsonElement Issue, long Total)> Issues(string projectKey)
        {
            var issues = Issues().OrderBy(x => _numbers[x.Id].Number).ToList();

            return issues.Select(x => (Issue(x), (long)issues.Count));
        }

        /// <summary>
        /// Returns the transitions that leave a status.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <param name="typeId">The issue type.</param>
        /// <param name="statusId">The status.</param>
        /// <returns>Names and target statuses, or <see langword="null"/> for the built-in workflow,
        /// which the backup does not describe.</returns>
        public IReadOnlyList<(string Name, string To)> Transitions(string projectKey, string typeId, string statusId)
        {
            return Workflow(typeId)?.Transitions(statusId);
        }

        /// <summary>
        /// Lists the web links of an issue.
        /// </summary>
        /// <param name="issueId">The issue.</param>
        /// <returns>The links.</returns>
        public IEnumerable<JsonElement> RemoteLinks(string issueId)
        {
            return Children(issueId, "RemoteIssueLink").Select(x => Element(new JsonObject { ["id"] = x.Id, ["object"] = new JsonObject { ["url"] = x["url"], ["title"] = x["title"] } }));
        }

        /// <summary>
        /// Lists the comments of an issue.
        /// </summary>
        /// <param name="issueId">The issue.</param>
        /// <returns>The comments.</returns>
        public IEnumerable<JsonElement> Comments(string issueId)
        {
            return Children(issueId, "Action").Where(x => x["type"] == "comment").Select(x =>
            {
                var comment = new JsonObject
                {
                    ["id"] = x.Id,
                    ["author"] = Person(x["author"]),
                    ["created"] = _archive.Moment(x["created"]),
                    ["renderedBody"] = x["body"]
                };

                if ((x["level"] ?? x["rolelevel"]) is { } circle)
                {
                    comment["visibility"] = new JsonObject { ["type"] = x["level"] is null ? "role" : "group", ["value"] = circle };
                }

                return Element(comment);
            });
        }

        /// <summary>
        /// Checks whether a comment of a service project is hidden from the customer. When the
        /// backup says so about no comment at all, each counts as hidden.
        /// </summary>
        /// <param name="comment">The comment.</param>
        /// <returns>True when only the team may read it.</returns>
        public bool IsInternal(JsonElement comment)
        {
            if (_internal.Count > 0)
            {
                return _internal.GetValueOrDefault(comment.Text("id"));
            }

            _job.Note("internal", _project["key"]);

            return true;
        }

        /// <summary>
        /// Checks whether the content of an attachment lies beside the backup.
        /// </summary>
        /// <param name="file">The attachment.</param>
        /// <returns>False when it is missing.</returns>
        public bool Has(JsonElement file)
        {
            return _files.Has(file.Text("id"));
        }

        /// <summary>
        /// Reads an attachment.
        /// </summary>
        /// <param name="file">The attachment.</param>
        /// <returns>The content, or <see langword="null"/> when it cannot be read.</returns>
        public byte[] Download(JsonElement file)
        {
            return _files.Read(file.Text("id"), Math.Max(1, _settings.MaxAttachmentMegabytes) * 1024L * 1024L);
        }

        /// <summary>
        /// Reads a text of an issue or comment, which the backup holds as wiki markup.
        /// </summary>
        /// <param name="text">The markup.</param>
        /// <returns>The nodes.</returns>
        public List<MarkupNode> Markup(string text)
        {
            return _markup.Parse(text);
        }

        /// <summary>
        /// Closes the backup.
        /// </summary>
        public void Dispose()
        {
            _archive.Dispose();
        }

        /// <summary>
        /// Refuses a backup of the cloud and of a version before 8, as far as it names either.
        /// </summary>
        /// <returns>The address of the installation, or <see langword="null"/>.</returns>
        private static string Check(BackupArchive archive, IEnumerable<BackupRow> entries, Dictionary<string, BackupRow> values)
        {
            var properties = entries
                .Where(x => x["propertyKey"] is not null && x.Id is not null && values.ContainsKey(x.Id))
                .GroupBy(x => x["propertyKey"])
                .ToDictionary(x => x.Key, x => values[x.First().Id]["value"]);
            var address = properties.GetValueOrDefault("jira.baseurl");

            if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Host.EndsWith(".atlassian.net", StringComparison.OrdinalIgnoreCase))
            {
                throw new AtlasException("cloud", archive.Name);
            }

            var version = properties.GetValueOrDefault("jira.version");
            var build = properties.GetValueOrDefault("jira.version.patched");

            // the number of the build starts with the version: 713000 is 7.13, 822006 is 8.22.6
            if ((int.TryParse(version?.Split('.')[0], out var major) && major < AtlasClient.MinimumVersion) || (int.TryParse(build, out var number) && number < AtlasClient.MinimumVersion * 100000))
            {
                throw new AtlasException("version", archive.Name, version ?? build);
            }

            return address;
        }

        private static BackupXml Open(BackupArchive archive, IEnumerable<string> tables)
        {
            var xml = archive.Open(tables);

            if (xml.Root == BackupXml.Jira)
            {
                return xml;
            }

            xml.Dispose();

            throw new AtlasException("backupkind", archive.Name, nameof(AtlasProduct.Jira));
        }

        /// <summary>
        /// Reads what all projects share, and which issue has which key.
        /// </summary>
        /// <returns>The workflow scheme by project.</returns>
        private Dictionary<string, string> ReadShared()
        {
            using var xml = Open(_archive, _shared);
            var schemes = new Dictionary<string, string>();

            while (xml.Next() is { } row)
            {
                _job.Advance(0.02 * xml.Share, "backup", _archive.Name, ((int)(50 * xml.Share)).ToString(CultureInfo.InvariantCulture));

                switch (row.Table)
                {
                    case "Issue":
                        if (row.Id is not null && row["project"] is not null && int.TryParse(row["number"] ?? row["key"]?.Split('-')[^1], out var number))
                        {
                            _numbers[row.Id] = (row["project"], number);
                        }

                        break;
                    case "NodeAssociation":
                        if (row["associationType"] == "ProjectScheme" && row["sourceNodeEntity"] == "Project" && row["sinkNodeEntity"] == "WorkflowScheme" && row["sourceNodeId"] is { } project)
                        {
                            schemes[project] = row["sinkNodeId"];
                        }

                        break;
                    default:
                        if (row.Id is not null)
                        {
                            Table(row.Table)[row.Id] = row;
                        }

                        break;
                }
            }

            return schemes;
        }

        /// <summary>
        /// Reads what belongs to the issues of the project.
        /// </summary>
        private void ReadOwned()
        {
            using var xml = Open(_archive, _owned);

            bool IsHere(string issue) => issue is not null && _numbers.TryGetValue(issue, out var place) && place.Project == _project.Id;

            void Add(string issue, BackupRow row)
            {
                if (!IsHere(issue))
                {
                    return;
                }

                if (!_children.TryGetValue(issue, out var list))
                {
                    _children[issue] = list = [];
                }

                list.Add(row);
            }

            while (xml.Next() is { } row)
            {
                _job.Advance(0.02 + 0.02 * xml.Share, "backup", _archive.Name, ((int)(50 + 50 * xml.Share)).ToString(CultureInfo.InvariantCulture));

                switch (row.Table)
                {
                    case "Issue":
                        if (IsHere(row.Id))
                        {
                            Table("Issue")[row.Id] = row;
                        }

                        break;
                    case "EntityProperty":
                        if ((row["key"] ?? row["propertyKey"]) == "sd.public.comment" && row["entityId"] is { } comment)
                        {
                            _internal[comment] = row["value"]?.Replace(" ", string.Empty).Contains("\"internal\":false", StringComparison.OrdinalIgnoreCase) != true;
                        }

                        break;
                    case "IssueLink":
                        Add(row["source"], row);

                        if (row["destination"] != row["source"])
                        {
                            Add(row["destination"], row);
                        }

                        break;
                    case "NodeAssociation":
                        if (row["sourceNodeEntity"] == "Issue")
                        {
                            Add(row["sourceNodeId"], row);
                        }

                        break;
                    default:
                        Add(row["issue"] ?? row["issueid"], row);
                        break;
                }
            }
        }

        /// <summary>
        /// Reads the names of the sprints, which the boards keep in tables of their own.
        /// </summary>
        private void ReadSprints()
        {
            if (_archive.Find("activeobjects.xml") is not { } entry)
            {
                return;
            }

            using var xml = new BackupTables(entry.Open(), _archive.Name, _job.Token);

            foreach (var row in xml.Read("AO_60DB71_SPRINT"))
            {
                if (row.Id is not null && row["NAME"] is { } name)
                {
                    _sprints[row.Id] = name;
                }
            }
        }

        /// <summary>
        /// Finds the workflow of every issue type: the scheme of the project names one per type
        /// and one for all others, listed as type 0.
        /// </summary>
        private void ReadWorkflows(string scheme)
        {
            var descriptors = Table("Workflow").Values.Where(x => x["name"] is not null).GroupBy(x => x["name"]).ToDictionary(x => x.Key, x => x.First()["descriptor"]);

            foreach (var entry in Table("WorkflowSchemeEntity").Values.Where(x => scheme is not null && x["scheme"] == scheme && x["workflow"] is not null))
            {
                _workflows[entry["issuetype"] ?? "0"] = JiraWorkflow.Parse(descriptors.GetValueOrDefault(entry["workflow"]));
            }
        }

        private JiraWorkflow Workflow(string type)
        {
            return _workflows.TryGetValue(type ?? "0", out var own) ? own : _workflows.GetValueOrDefault("0");
        }

        /// <summary>
        /// Returns an issue as the search of the REST interface would. An empty field is named with
        /// no value, so an update empties it here too.
        /// </summary>
        private JsonElement Issue(BackupRow row)
        {
            var children = _children.GetValueOrDefault(row.Id) ?? [];
            var rendered = new JsonObject { ["description"] = row["description"], ["environment"] = row["environment"] };
            var type = Table("IssueType").GetValueOrDefault(row["type"] ?? string.Empty);
            var labels = children.Where(x => x.Table == "Label").ToList();
            var fields = new JsonObject
            {
                ["summary"] = row["summary"],
                ["issuetype"] = new JsonObject { ["id"] = row["type"], ["name"] = type?["name"], ["description"] = type?["description"], ["subtask"] = type?["style"] == "jira_subtask" },
                ["status"] = Status(row["status"]),
                ["priority"] = Named("Priority", row["priority"]),
                ["resolution"] = Named("Resolution", row["resolution"]),
                ["security"] = Security(row["security"]),
                ["created"] = _archive.Moment(row["created"]),
                ["updated"] = _archive.Moment(row["updated"]),
                ["resolutiondate"] = _archive.Moment(row["resolutiondate"]),
                ["duedate"] = BackupArchive.Day(row["duedate"]),
                ["environment"] = row["environment"],
                ["reporter"] = Person(row["reporter"]),
                ["creator"] = Person(row["creator"]),
                ["assignee"] = Person(row["assignee"]),
                ["timeoriginalestimate"] = Number(row["timeoriginalestimate"]),
                ["timeestimate"] = Number(row["timeestimate"]),
                ["timespent"] = Number(row["timespent"]),
                ["components"] = Associated(children, "IssueComponent", "Component"),
                ["versions"] = Associated(children, "IssueVersion", "Version"),
                ["fixVersions"] = Associated(children, "IssueFixVersion", "Version"),
                ["labels"] = new JsonArray([.. labels.Where(x => x["fieldid"] is null).Select(x => (JsonNode)x["label"])]),
                ["comment"] = new JsonObject { ["total"] = children.Count(x => x.Table == "Action" && x["type"] == "comment") },
                ["attachment"] = new JsonArray
                ([
                    .. children.Where(x => x.Table == "FileAttachment").Select(x => new JsonObject
                    {
                        ["id"] = x.Id,
                        ["filename"] = x["filename"],
                        ["mimeType"] = x["mimetype"],
                        ["size"] = Number(x["filesize"]),
                        ["created"] = _archive.Moment(x["created"]),
                        ["author"] = Person(x["author"])
                    })
                ])
            };

            Links(row.Id, children, fields);

            var values = children.Where(x => x.Table == "CustomFieldValue").ToLookup(x => x["customfield"]);

            foreach (var field in Table("CustomField").Values)
            {
                var id = "customfield_" + field.Id;
                var (value, text) = Value(field, values[field.Id].ToList(), labels.Where(x => x["fieldid"] == field.Id));

                fields[id] = value;

                if (text is not null)
                {
                    rendered[id] = text;
                }
            }

            return Element(new JsonObject { ["id"] = row.Id, ["key"] = Key(row.Id), ["fields"] = fields, ["renderedFields"] = rendered });
        }

        /// <summary>
        /// Writes the links of an issue. The one from an issue to its sub-task and the one from an
        /// epic to its issue are links here as well, but name the parent.
        /// </summary>
        private void Links(string id, List<BackupRow> children, JsonObject fields)
        {
            var links = new JsonArray();

            foreach (var link in children.Where(x => x.Table == "IssueLink"))
            {
                var type = Table("IssueLinkType").GetValueOrDefault(link["linktype"] ?? string.Empty);
                var isSource = link["source"] == id;
                var otherId = isSource ? link["destination"] : link["source"];

                if (type is null || Key(otherId) is not { } key)
                {
                    continue;
                }

                var other = new JsonObject { ["id"] = otherId, ["key"] = key };

                if (type["style"] == "jira_subtask" || type["linkname"] == EpicLink)
                {
                    if (!isSource)
                    {
                        fields["parent"] = other;
                    }

                    continue;
                }

                links.Add(new JsonObject
                {
                    ["id"] = link.Id,
                    ["type"] = new JsonObject { ["name"] = type["linkname"], ["inward"] = type["inward"], ["outward"] = type["outward"] },
                    [isSource ? "outwardIssue" : "inwardIssue"] = other
                });
            }

            fields["issuelinks"] = links;
        }

        /// <summary>
        /// Returns the type of a custom field and of its entries.
        /// </summary>
        private static (string Type, string Items) Schema(BackupRow field)
        {
            return field["customfieldtypekey"]?.Split(':')[^1] switch
            {
                "datepicker" => ("date", null),
                "datetime" => ("datetime", null),
                "float" or "jsw-story-points" => ("number", null),
                "select" or "radiobuttons" => ("option", null),
                "multiselect" or "multicheckboxes" => ("array", "option"),
                "cascadingselect" => ("option-with-child", null),
                "userpicker" => ("user", null),
                "multiuserpicker" => ("array", "user"),
                "version" => ("version", null),
                "multiversion" => ("array", "version"),
                "labels" => ("array", "string"),
                "gh-sprint" => ("array", "string"),
                "textfield" or "textarea" or "url" or "readonlyfield" or "gh-epic-label" => ("string", null),
                _ => ("any", null)
            };
        }

        /// <summary>
        /// Returns the value of a custom field, and its markup when it is a text.
        /// </summary>
        private (JsonNode Value, string Text) Value(BackupRow field, List<BackupRow> rows, IEnumerable<BackupRow> labels)
        {
            var type = field["customfieldtypekey"]?.Split(':')[^1];

            if (type == "labels")
            {
                return (new JsonArray([.. labels.Select(x => (JsonNode)x["label"])]), null);
            }

            if (rows.Count == 0)
            {
                return default;
            }

            var first = rows[0];

            string Option(BackupRow row) => row["stringvalue"] is { } id ? Table("CustomFieldOption").GetValueOrDefault(id)?["value"] ?? id : null;

            // versions and projects are kept as numbers, "10000.0"
            string Reference(BackupRow row) => (row["numbervalue"] ?? row["stringvalue"])?.Split('.')[0];

            switch (type)
            {
                case "textarea":
                    var text = first["textvalue"] ?? first["stringvalue"];

                    return (text, text);
                case "datepicker":
                    return (BackupArchive.Day(first["datevalue"]), null);
                case "select" or "radiobuttons":
                    return (new JsonObject { ["value"] = Option(first) }, null);
                case "multiselect" or "multicheckboxes":
                    return (new JsonArray([.. rows.Select(x => new JsonObject { ["value"] = Option(x) })]), null);
                case "cascadingselect":
                    var parent = rows.FirstOrDefault(x => x["parentkey"] is null) ?? first;
                    var child = rows.FirstOrDefault(x => x["parentkey"] is not null);

                    return (new JsonObject { ["value"] = Option(parent), ["child"] = child is null ? null : new JsonObject { ["value"] = Option(child) } }, null);
                case "userpicker":
                    return (Person(first["stringvalue"]), null);
                case "multiuserpicker":
                    return (new JsonArray([.. rows.Select(x => Person(x["stringvalue"])).Where(x => x is not null)]), null);
                case "version":
                    return (Named("Version", Reference(first)), null);
                case "multiversion":
                    return (new JsonArray([.. rows.Select(x => Named("Version", Reference(x))).Where(x => x is not null)]), null);
                case "project":
                    return (Named("Project", Reference(first)), null);
                case "gh-sprint":
                    return (new JsonArray([.. rows.Select(x => x["stringvalue"]).Where(x => x is not null).Select(x => new JsonObject { ["name"] = _sprints.GetValueOrDefault(x, "Sprint " + x) })]), null);
            }

            if (first["numbervalue"] is not null)
            {
                return (Number(first["numbervalue"]), null);
            }

            if (first["datevalue"] is not null)
            {
                return (_archive.Moment(first["datevalue"]), null);
            }

            return rows.Count == 1
                ? (first["stringvalue"] ?? first["textvalue"], null)
                : (new JsonArray([.. rows.Select(x => (JsonNode)(x["stringvalue"] ?? x["textvalue"])).Where(x => x is not null)]), null);
        }

        private JsonArray Associated(List<BackupRow> children, string type, string table)
        {
            return new JsonArray([.. children.Where(x => x.Table == "NodeAssociation" && x["associationType"] == type).Select(x => Named(table, x["sinkNodeId"])).Where(x => x is not null)]);
        }

        private JsonObject Status(string id)
        {
            if (id is null)
            {
                return null;
            }

            var row = Table("Status").GetValueOrDefault(id);

            return new JsonObject
            {
                ["id"] = id,
                ["name"] = row?["name"] ?? id,
                ["description"] = row?["description"],
                ["statusCategory"] = new JsonObject { ["key"] = row?["statuscategory"] switch { "3" => "done", "4" => "indeterminate", _ => "new" } }
            };
        }

        /// <summary>
        /// Returns the security level. One the backup does not name still closes the issue.
        /// </summary>
        private JsonObject Security(string id)
        {
            return id is null or "-1" ? null : new JsonObject { ["id"] = id, ["name"] = Name("SchemeIssueSecurityLevels", id) ?? $"Jira {id}" };
        }

        private JsonObject Named(string table, string id)
        {
            return id is not null && Name(table, id) is { } name ? new JsonObject { ["id"] = id, ["name"] = name } : null;
        }

        /// <summary>
        /// Returns a person. The tables name them by a key, which differs from the user name after
        /// a renaming.
        /// </summary>
        private JsonObject Person(string key)
        {
            if (key is null)
            {
                return null;
            }

            var name = _keys.GetValueOrDefault(key)?["lowerUserName"] ?? key;
            var account = _accounts.GetValueOrDefault(name);

            return new JsonObject
            {
                ["key"] = key,
                ["name"] = account?["userName"] ?? name,
                ["displayName"] = account?["displayName"] ?? name,
                ["emailAddress"] = account?["emailAddress"]
            };
        }

        private IEnumerable<BackupRow> Issues()
        {
            return Table("Issue").Values;
        }

        private IEnumerable<BackupRow> Children(string issueId, string table)
        {
            return (_children.GetValueOrDefault(issueId) ?? []).Where(x => x.Table == table);
        }

        private string Key(string issueId)
        {
            return issueId is not null && _numbers.TryGetValue(issueId, out var place) && Table("Project").GetValueOrDefault(place.Project)?["key"] is { } project
                ? $"{project}-{place.Number}"
                : null;
        }

        private string Name(string table, string id)
        {
            return Table(table).GetValueOrDefault(id)?["name"];
        }

        private Dictionary<string, BackupRow> Table(string name)
        {
            if (!_rows.TryGetValue(name, out var table))
            {
                _rows[name] = table = [];
            }

            return table;
        }

        private static JsonNode Number(string text)
        {
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
                ? number
                : null;
        }

        private static JsonElement Element(JsonObject value)
        {
            return JsonSerializer.SerializeToElement(value);
        }
    }
}
