using KleeneStar.Core;
using KleeneStar.Import.Atlas.WebMarkup;
using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Imports a Jira project: every issue type becomes a class with its workflow and priorities,
    /// every issue an object with its fields, labels, comments, files, parent and links.
    /// </summary>
    internal sealed partial class JiraImport
    {
        private readonly IJiraSource _source;
        private readonly AtlasConnection _connection;
        private readonly AtlasSettings _settings;
        private readonly AtlasJob _job;

        private readonly Dictionary<string, Guid> _issues = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Guid, string> _parents = [];
        private readonly Dictionary<string, (string Type, Guid SourceId, string Target)> _links = [];

        private AtlasPeople _people;
        private ImportTarget _target;
        private JiraFields _fields;
        private Dictionary<string, JsonElement> _types;
        private List<(string Id, string Name, string Description)> _priorities;
        private string _projectKey;
        private bool _serviceDesk;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="source">The running Jira or the backup.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="settings">The settings.</param>
        /// <param name="job">The import.</param>
        public JiraImport(IJiraSource source, AtlasConnection connection, AtlasSettings settings, AtlasJob job)
        {
            _source = source;
            _connection = connection;
            _settings = settings;
            _job = job;
        }

        /// <summary>
        /// Runs the import.
        /// </summary>
        public void Run()
        {
            _job.Advance(0, "structure");

            var project = _source.Project(_job.Options.Key);

            _projectKey = project.Text("key") ?? _job.Options.Key;
            _serviceDesk = project.Text("projectTypeKey") == "service_desk";
            _types = _source.Types(_projectKey).Entries().Where(x => x.Text("id") is not null).ToDictionary(x => x.Text("id"));
            _priorities = [.. _source.Priorities().Entries().Select(x => (x.Text("id"), x.Text("name"), x.Text("description")))];

            var definitions = _source.Fields();
            var highest = _source.Highest(_projectKey);

            // the target is opened last: nothing is created for a project that cannot be read
            _people = new AtlasPeople(_settings, _job);
            _target = new ImportTarget(_connection, _job, _projectKey, project.Text("name"), project.Text("description"));
            _target.ReserveNumbers(highest);
            _fields = new JiraFields(definitions, _target, _people, _job);

            try
            {
                Issues();
                Parents();
                Links();
            }
            finally
            {
                _target.Flush();
            }

            _job.Advance(0.98, "finish");
            _target.Complete(issues: true);
        }

        /// <summary>
        /// Reads the issues, the oldest first, and writes each at once.
        /// </summary>
        private void Issues()
        {
            var done = 0;

            foreach (var (issue, total) in _source.Issues(_projectKey))
            {
                var key = issue.Text("key");

                _job.Advance(0.02 + 0.88 * done / Math.Max(1, total), "issues", key, (done + 1).ToString(), total.ToString());
                done++;

                // an issue moved while the pages are read may come twice
                if (_issues.ContainsKey(key))
                {
                    continue;
                }

                try
                {
                    Issue(issue, key);
                }
                catch (InvalidOperationException ex)
                {
                    _job.Note("object", key, ex.Message);
                    _job.Count(AtlasCount.Skipped);
                }
            }
        }

        /// <summary>
        /// Writes an issue with everything attached to it.
        /// </summary>
        private void Issue(JsonElement issue, string key)
        {
            var id = issue.Text("id");
            var objectId = _target.IdOf("issue", id);
            var fields = issue.At("fields");
            var @class = Class(fields.At("issuetype"), fields.At("status"));
            var resolver = new Resolver(this, fields, key);
            var converter = new MarkupConverter(resolver);
            var security = fields.At("security");
            var item = new ImportObject
            {
                Id = objectId,
                Class = @class,
                OriginalKey = key,
                Summary = fields.Text("summary"),
                Description = Convert(converter, issue.Text("renderedFields", "description"), null, key),
                ParentId = Parent(objectId, fields),
                SecurityLevelId = security.Exists() ? _target.Level(@class, security.Text("id") ?? security.Text("name") ?? "?", security.Text("name") ?? "Jira") : null,
                CreatorId = _people.Find(fields.At("creator"))?.Id,
                AssigneeId = _people.FindActive(fields.At("assignee"))?.Id,
                Created = fields.Moment("created"),
                Updated = fields.Moment("updated")
            };

            _fields.Apply(issue, item, x => Convert(converter, x, null, key));

            if (fields.Text("priority", "name") is { Length: > 0 } priority)
            {
                item.Values[_target.Field(@class, "priority", "Priority", FieldType.Priority).Id] = ImportTarget.Cut(priority, 64);
            }

            Status(item, fields.At("status"));

            if (!_target.Write(item))
            {
                return;
            }

            _issues[key] = objectId;
            ImportTarget.Tag(objectId, fields.Entries("labels").Select(x => x.Text()));

            if (_job.Options.Attachments)
            {
                Attachments(objectId, key, fields);
            }

            if (_job.Options.Comments)
            {
                Comments(objectId, id, key, fields, converter);
            }

            foreach (var link in fields.Entries("issuelinks"))
            {
                Link(objectId, id, link);
            }

            RemoteLinks(objectId, id);
        }

        /// <summary>
        /// Sets the state. A status the workflow does not know - it was added there after the
        /// class was created - is reported, and the object keeps the state it has.
        /// </summary>
        private void Status(ImportObject item, JsonElement status)
        {
            var name = ImportTarget.Cut(status.Text("name"), 64);
            var known = item.Class.Statuses.FirstOrDefault(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));

            if (known is null)
            {
                _job.Note("status", name, item.Class.Class.Name);

                return;
            }

            item.Values[_target.FieldId(item.Class, "status")] = known;
        }

        /// <summary>
        /// Returns the class of an issue type. The first use in a workspace creates it, with the
        /// priorities and the workflow.
        /// </summary>
        private ImportClass Class(JsonElement type, JsonElement status)
        {
            var id = type.Text("id") ?? "0";
            var name = type.Text("name") ?? "Issue";
            var @class = _target.Class(id, ObjectKind.Issue, name, type.Text("description"), Icon(name, type.Text("subtask") == "true"));

            if (@class.Statuses.Count > 0)
            {
                return @class;
            }

            if (@class.Fields.ContainsKey(_target.FieldId(@class, "status")))
            {
                ImportTarget.ReadStatuses(@class);

                return @class;
            }

            var statuses = (_types.TryGetValue(id, out var known) ? known.Entries("statuses") : [])
                .Append(status)
                .Where(x => x.Text("id") is not null)
                .DistinctBy(x => x.Text("id"))
                .Select(x => (x.Text("id"), x.Text("name"), x.Text("description"), x.Text("statusCategory", "key") switch
                {
                    "done" => "Done",
                    "indeterminate" => "InProgress",
                    _ => "ToDo"
                }))
                .ToList();
            var workflow = _target.Workflow(@class, name, statuses, Transitions(id, name, statuses));

            _target.Field(@class, "status", "Status", FieldType.Workflow, workflowId: workflow);

            if (@class.IsNew)
            {
                _target.Priorities(@class, _priorities);
            }

            _target.Field(@class, "priority", "Priority", FieldType.Priority);

            return @class;
        }

        /// <summary>
        /// Finds the transitions of a workflow. From a status whose ways the source cannot tell,
        /// every way is open.
        /// </summary>
        private List<(string Name, string From, string To)> Transitions(string typeId, string typeName, List<(string Id, string Name, string Description, string Category)> statuses)
        {
            var transitions = new List<(string Name, string From, string To)>();

            foreach (var status in statuses)
            {
                _job.Advance(0.02, "workflow", typeName, status.Name);

                if (_source.Transitions(_projectKey, typeId, status.Id) is { } found)
                {
                    transitions.AddRange(found.Select(x => (x.Name, status.Id, x.To)));

                    continue;
                }

                _job.Note("workflow", typeName, status.Name);
                transitions.AddRange(statuses.Where(x => x.Id != status.Id).Select(x => (x.Name, status.Id, x.Id)));
            }

            return transitions;
        }

        /// <summary>
        /// Returns the parent of an issue when it is written already. Otherwise it is remembered:
        /// a sub-task is younger than its issue, an epic need not be.
        /// </summary>
        private Guid? Parent(Guid objectId, JsonElement fields)
        {
            if (fields.Text("parent", "id") is { } parentId)
            {
                var parent = _target.IdOf("issue", parentId);

                if (ImportTarget.Get(parent) is not null)
                {
                    return parent;
                }

                _parents[objectId] = fields.Text("parent", "key");

                return null;
            }

            foreach (var field in _fields.ParentFields)
            {
                var value = fields.At(field);
                var key = value.Text() ?? value.Text("data", "key") ?? value.Text("key");

                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                if (_issues.TryGetValue(key, out var epic))
                {
                    return epic;
                }

                _parents[objectId] = key;

                break;
            }

            return null;
        }

        /// <summary>
        /// Puts the issues whose parent came later below it.
        /// </summary>
        private void Parents()
        {
            foreach (var (child, key) in _parents)
            {
                _job.Advance(0.9, "relations");

                if ((_issues.TryGetValue(key, out var parent) ? parent : CoreHub.ObjectManager.GetObjectByKey(key)?.Id) is { } parentId)
                {
                    _target.Attach(child, parentId);
                }
                else
                {
                    _job.Note("parent", ImportTarget.Get(child)?.Key, key);
                }
            }
        }

        /// <summary>
        /// Remembers a link; both of its issues name it.
        /// </summary>
        private void Link(Guid objectId, string id, JsonElement link)
        {
            var outward = link.At("outwardIssue");
            var other = outward.Exists() ? outward : link.At("inwardIssue");

            if (link.Text("id") is not { } linkId || other.Text("id") is not { } otherId || _links.ContainsKey(linkId))
            {
                return;
            }

            var type = _target.RelationTypeOf(link.Text("type", "name"), link.Text("type", "outward"), link.Text("type", "inward"));

            _links[linkId] = outward.Exists() ? (type, objectId, otherId) : (type, _target.IdOf("issue", otherId), id);
        }

        /// <summary>
        /// Draws the links whose two ends are here. One into a project that is not imported yet
        /// follows with that project, which names it too.
        /// </summary>
        private void Links()
        {
            var open = 0;

            foreach (var (id, (type, source, target)) in _links)
            {
                _job.Advance(0.94, "relations");

                var targetId = _target.IdOf("issue", target);

                if (ImportTarget.Get(source) is null || ImportTarget.Get(targetId) is null)
                {
                    open++;

                    continue;
                }

                _target.Relate(_target.IdOf("link", id), type, source, targetId);
            }

            if (open > 0)
            {
                _job.Note("links", open.ToString());
            }
        }

        private void RemoteLinks(Guid objectId, string id)
        {
            foreach (var link in _source.RemoteLinks(id))
            {
                _target.Relate(_target.IdOf("remotelink", id, link.Text("id") ?? link.Text("object", "url") ?? string.Empty), objectId, link.Text("object", "url"), link.Text("object", "title"));
            }
        }

        private void Attachments(Guid objectId, string key, JsonElement fields)
        {
            if (fields.Entries("attachment").Any() && !_source.HasFiles)
            {
                _job.Note("nofiles");

                return;
            }

            // the oldest first: files of the same name follow each other as versions
            foreach (var file in fields.Entries("attachment").OrderBy(x => x.Moment("created")))
            {
                _job.Token.ThrowIfCancellationRequested();

                var id = _target.IdOf("attachment", file.Text("id") ?? string.Empty);
                var name = file.Text("filename") ?? "file";

                if (!ImportTarget.Lacks(id))
                {
                    continue;
                }

                if (TooLarge(file.Number("size")) || _source.Download(file) is not { } content)
                {
                    _job.Note("file", name, key);

                    continue;
                }

                _target.Add(new Attachment
                {
                    Id = id,
                    ObjectId = objectId,
                    FileName = name,
                    ContentType = file.Text("mimeType"),
                    Content = content,
                    UploaderId = _people.Find(file.At("author"))?.Id,
                    Created = file.Moment("created") ?? DateTime.UtcNow
                });
            }
        }

        private void Comments(Guid objectId, string id, string key, JsonElement fields, MarkupConverter converter)
        {
            // the search already tells whether there are any
            if (fields.At("comment", "total").Exists() && fields.Number("comment", "total") == 0)
            {
                return;
            }

            foreach (var comment in _source.Comments(id).OrderBy(x => x.Moment("created")))
            {
                var restricted = comment.At("visibility").Exists();

                if (restricted && !_job.Options.RestrictedComments)
                {
                    _job.Count(AtlasCount.Restricted);

                    continue;
                }

                var author = _people.Find(comment.At("author"));
                var created = comment.Moment("created") ?? DateTime.UtcNow;
                var content = Convert(converter, comment.Text("renderedBody"), author is null ? Signature(comment.At("author"), created) : null, key);

                if (content.Length == 0)
                {
                    continue;
                }

                _target.Add(new Comment
                {
                    Id = _target.IdOf("comment", comment.Text("id") ?? string.Empty),
                    ObjectId = objectId,
                    AuthorId = author?.Id ?? _job.OwnerId,
                    Content = content,
                    State = CommentState.Active,
                    Visibility = restricted || (_serviceDesk && _source.IsInternal(comment)) ? CommentVisibility.InternalTeam : CommentVisibility.Public,
                    Created = created
                });
            }
        }

        private string Convert(MarkupConverter converter, string text, string lead, string key)
        {
            var document = converter.Convert(_source.Markup(text), lead, out var plain);

            if (plain)
            {
                _job.Note("plain", key);
            }

            return document;
        }

        private bool TooLarge(long size)
        {
            return size > Math.Max(1, _settings.MaxAttachmentMegabytes) * 1024L * 1024L;
        }

        /// <summary>
        /// Returns the line that names the author of a comment without an account here.
        /// </summary>
        internal static string Signature(JsonElement author, DateTime created)
        {
            return $"{AtlasPeople.Name(author)}, {created:yyyy-MM-dd HH:mm} UTC";
        }

        private static string Icon(string name, bool subTask)
        {
            var icon = name.ToLowerInvariant() switch
            {
                "bug" or "fehler" => "bug",
                "story" or "new feature" or "feature" or "improvement" or "neue funktion" or "verbesserung" => "feature",
                "epic" => "roadmap",
                "incident" => "incident",
                "problem" => "problem",
                "change" => "change",
                "service request" => "service-request",
                _ => subTask ? "task" : "ticket"
            };

            return $"/kleenestar/assets/icons/{icon}.svg";
        }

        [GeneratedRegex(@"/browse/([A-Z][A-Z0-9_]*-\d+)(?:$|[?#])", RegexOptions.IgnoreCase)]
        private static partial Regex Browse();

        [GeneratedRegex(@"/secure/(?:attachment|thumbnail)/(\d+)/", RegexOptions.IgnoreCase)]
        private static partial Regex Secure();

        /// <summary>
        /// Finds what the texts of an issue refer to.
        /// </summary>
        private sealed class Resolver(JiraImport import, JsonElement fields, string issue) : IMarkupResolver
        {
            public string Link(string address)
            {
                var uri = import._source.Site.Resolve(address);

                if (!import._source.Site.IsOwn(uri))
                {
                    return address.StartsWith('#') ? null : address;
                }

                if (Browse().Match(uri.PathAndQuery) is { Success: true } issue && Issue(issue.Groups[1].Value.ToUpperInvariant()) is { } here)
                {
                    return here;
                }

                return Attachment(uri) is { } id ? AtlasAddresses.File(id, false) : import._source.Site.Address(uri);
            }

            public string Picture(string address)
            {
                var uri = import._source.Site.Resolve(address);

                // a picture of the source itself would ask the reader to sign in there
                return import._source.Site.IsOwn(uri) ? Attachment(uri) is { } id ? AtlasAddresses.File(id, true) : null : uri?.AbsoluteUri;
            }

            public string File(string fileName, string page, string space, bool picture)
            {
                // the latest of the files that share a name is the one the text shows
                var file = fields.Entries("attachment")
                    .Where(x => string.Equals(x.Text("filename"), fileName, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(x => x.Moment("created"))
                    .LastOrDefault();

                return Stored(file) is { } id ? AtlasAddresses.File(id, picture) : null;
            }

            public string Page(string title, string space)
            {
                return null;
            }

            public string Key(string title, string space)
            {
                return null;
            }

            public string Issue(string key)
            {
                // the issues of this project are here at the end of the run, whatever their turn
                return key.StartsWith(import._projectKey + "-", StringComparison.OrdinalIgnoreCase)
                    ? AtlasAddresses.Object(ObjectKind.Issue, key)
                    : CoreHub.ObjectManager.GetObjectByKey(key) is { } other ? AtlasAddresses.Object(other.Kind, other.Key) : null;
            }

            public string Person(string key, string name)
            {
                return name ?? key;
            }

            public void Unknown(string macro)
            {
                import._job.Note("macro", macro);
            }

            public void Changed(MarkupChange change, string subject)
            {
                import._job.Note(change.ToString().ToLowerInvariant(), issue, subject);
            }

            /// <summary>
            /// Returns the id of the file of this issue an address names, when it is imported.
            /// </summary>
            private Guid? Attachment(Uri uri)
            {
                var id = Secure().Match(uri.AbsolutePath).Groups[1].Value;

                return Stored(fields.Entries("attachment").FirstOrDefault(x => id.Length > 0 && x.Text("id") == id));
            }

            private Guid? Stored(JsonElement file)
            {
                return import._job.Options.Attachments && file.Exists() && !import.TooLarge(file.Number("size")) && import._source.Has(file)
                    ? import._target.IdOf("attachment", file.Text("id"))
                    : null;
            }
        }
    }
}
