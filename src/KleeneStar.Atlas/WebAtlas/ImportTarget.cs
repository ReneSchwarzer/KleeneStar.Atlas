using KleeneStar.Core;
using KleeneStar.Core.WebManager;
using KleeneStar.Core.WebPermission;
using KleeneStar.Model;
using KleeneStar.Model.Entities;
using KleeneStar.Model.Forms;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using WebExpress.WebApp.WebRelation;
using WebExpress.WebIndex.Queries;
using WebExpress.WebUI.WebIcon;
using ObjectEntity = KleeneStar.Model.Entities.Object;

namespace KleeneStar.Atlas.WebAtlas
{
    /// <summary>
    /// The workspace an import writes into. Everything passes through the managers of the core, so
    /// the history, the audit log and the hierarchy rules hold for imported records as well.
    /// </summary>
    internal sealed partial class ImportTarget
    {
        /// <summary>The longest name the model stores.</summary>
        private const int NameLength = 64;

        private readonly AtlasConnection _connection;
        private readonly AtlasJob _job;
        private readonly Dictionary<Guid, ImportClass> _classes = [];
        private readonly Dictionary<Guid, DateTime> _stamps = [];
        private readonly HashSet<Guid> _levels = [];
        private readonly HashSet<string> _relationTypes = new(StringComparer.Ordinal);
        private readonly HashSet<string> _reserved = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The longest title the database takes, or null when it does not mind.</summary>
        private readonly int? _summaryLength;

        private int _next;

        /// <summary>
        /// Gets or sets how a new workspace is given to the administrators alone. A test has no
        /// policy registry, so it stands in here.
        /// </summary>
        internal static Func<Guid, bool> Close { get; set; } = id =>
            CoreHub.PermissionManager.Assign(PermissionScope.Workspace, id.ToString(), Model.Entities.Group.AdministratorsId, WorkspacePermissionDefaults.AdminPolicy) is not null;

        /// <summary>
        /// Gets the workspace.
        /// </summary>
        public Workspace Workspace { get; private set; }

        /// <summary>
        /// Opens the workspace of an import, or creates it.
        /// </summary>
        /// <param name="connection">The connection.</param>
        /// <param name="job">The import.</param>
        /// <param name="key">The key of the project or space.</param>
        /// <param name="name">Its name.</param>
        /// <param name="description">Its description as plain text.</param>
        public ImportTarget(AtlasConnection connection, AtlasJob job, string key, string name, string description)
        {
            _connection = connection;
            _job = job;
            Workspace = job.Options.WorkspaceId is { } id
                ? CoreHub.WorkspaceManager.GetWorkspace(id) ?? throw new AtlasException("workspace")
                : Create(key, name, description);

            if (Workspace.Abstract)
            {
                throw new AtlasException("abstract", Workspace.Name);
            }

            if (Workspace.State == WorkspaceState.Archived)
            {
                throw new AtlasException("archived", Workspace.Name);
            }

            job.WorkspaceId = Workspace.Id;
            _next = Number(CoreHub.ObjectManager.NextObjectKey(Workspace.Id));

            using var db = AtlasHub.OpenDatabase();

            // SQLite and the in-memory store keep a longer title than the column announces
            _summaryLength = db.Database.IsRelational() && db.Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) != true
                ? db.Model.FindEntityType(typeof(ObjectEntity))?.FindProperty(nameof(ObjectEntity.Summary))?.GetMaxLength()
                : null;
        }

        /// <summary>
        /// Returns the id of a record of the source.
        /// </summary>
        /// <param name="kind">What it is.</param>
        /// <param name="parts">What identifies it.</param>
        /// <returns>The id.</returns>
        public Guid IdOf(string kind, params string[] parts)
        {
            return AtlasId.Of(_connection.Name, kind, parts);
        }

        /// <summary>
        /// Keeps the numbers up to one free for the keys the originals bring along. The highest one
        /// is recorded as given out: whatever else is created while the import runs, such as the
        /// home page the server adds at its start, gets a number behind it.
        /// </summary>
        /// <param name="number">The highest number in use there.</param>
        public void ReserveNumbers(int number)
        {
            _next = Math.Max(_next, number + 1);

            if (number < 1)
            {
                return;
            }

            using var db = AtlasHub.OpenDatabase();
            var key = $"{Workspace.Key}-{number}";

            if (!db.IssuedObjectKeys.Any(x => x.Key == key))
            {
                db.IssuedObjectKeys.Add(new IssuedObjectKey { Key = key, Created = DateTime.UtcNow });
                db.SaveChanges();
            }
        }

        /// <summary>
        /// Returns the next free key of the workspace.
        /// </summary>
        /// <returns>The key.</returns>
        public string NextKey()
        {
            string key;

            do
            {
                key = $"{Workspace.Key}-{_next++}";
            }
            while (!IsFree(key));

            _reserved.Add(key);

            return key;
        }

        /// <summary>
        /// Returns an object written by this or an earlier run.
        /// </summary>
        /// <param name="id">The derived id.</param>
        /// <returns>The object, or <see langword="null"/>.</returns>
        public static ObjectEntity Get(Guid id)
        {
            return CoreHub.ObjectManager.GetObject(id);
        }

        /// <summary>
        /// Returns the class of a type of the source and creates it when it is new.
        /// </summary>
        /// <param name="type">What identifies the type there.</param>
        /// <param name="kind">The object kind.</param>
        /// <param name="name">The name.</param>
        /// <param name="description">The description.</param>
        /// <param name="icon">The address of the icon.</param>
        /// <returns>The class.</returns>
        public ImportClass Class(string type, string kind, string name, string description, string icon)
        {
            var id = IdOf("class", Workspace.Id.ToString(), type);

            if (_classes.TryGetValue(id, out var known))
            {
                return known;
            }

            var existing = CoreHub.ClassManager.GetClass(id);

            if (existing is null)
            {
                var names = CoreHub.ClassManager.GetClasses(new Query<Class>().WhereEquals(x => x.WorkspaceId, Workspace.Id)).Select(x => x.Name);

                existing = new Class
                {
                    Id = id,
                    Name = Unique(name, names),
                    Description = description,
                    Icon = ImageIcon.FromString(icon),
                    Kind = kind,
                    WorkspaceId = Workspace.Id,
                    AccessModifier = AccessModifier.Public,
                    State = ClassState.Active,
                    Created = DateTime.UtcNow,
                    Updated = DateTime.UtcNow
                };
                CoreHub.ClassManager.Add(existing);
                known = new ImportClass { Class = CoreHub.ClassManager.GetClass(id), IsNew = true };
            }
            else
            {
                known = new ImportClass { Class = existing };
            }

            foreach (var field in ClassFields.All(id))
            {
                known.Fields[field.Id] = field;
            }

            return _classes[id] = known;
        }

        /// <summary>
        /// Returns the id a field of the source has in a class.
        /// </summary>
        /// <param name="class">The class.</param>
        /// <param name="key">What identifies the field there.</param>
        /// <returns>The id, whether the field exists or not.</returns>
        public Guid FieldId(ImportClass @class, string key)
        {
            return IdOf("field", @class.Class.Id.ToString(), key);
        }

        /// <summary>
        /// Returns a field of a class and creates it when it is new.
        /// </summary>
        /// <param name="class">The class.</param>
        /// <param name="key">What identifies the field in the source.</param>
        /// <param name="name">The name.</param>
        /// <param name="type">The type.</param>
        /// <param name="multiple">Whether it takes several values.</param>
        /// <param name="workflowId">The workflow of a status field.</param>
        /// <returns>The field.</returns>
        public Field Field(ImportClass @class, string key, string name, FieldType type, bool multiple = false, Guid? workflowId = null)
        {
            var id = FieldId(@class, key);

            if (@class.Fields.TryGetValue(id, out var field))
            {
                return field;
            }

            field = new Field
            {
                Id = id,
                Name = Unique(name, @class.Fields.Values.Select(x => x.Name)),
                FieldType = type,
                Cardinality = multiple ? FieldCardinality.Multiple : FieldCardinality.Single,
                CardinalityUnlimited = multiple,
                Options = [],
                ValidationRules = [],
                SelectedPriorityIds = [],
                WorkflowId = workflowId,
                AccessModifier = AccessModifier.Public,
                ClassId = @class.Class.Id,
                State = FieldState.Active,
                Created = DateTime.UtcNow,
                Updated = DateTime.UtcNow
            };

            CoreHub.FieldManager.Add(field);
            @class.Fields[id] = field;
            @class.Added.Add(field);

            return field;
        }

        /// <summary>
        /// Returns the stored form of the choices of a selection and adds those its field lacks.
        /// </summary>
        /// <param name="class">The class.</param>
        /// <param name="field">The field.</param>
        /// <param name="choices">The names chosen.</param>
        /// <returns>The value.</returns>
        public static string Choose(ImportClass @class, Field field, IEnumerable<string> choices)
        {
            // the semicolon separates the choices of a value
            var names = choices.Select(x => x.Replace(';', ',').Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();

            field.Options ??= [];

            foreach (var name in names.Where(x => !field.Options.Contains(x)))
            {
                field.Options.Add(name);
                @class.Grown.Add(field.Id);
            }

            return string.Join(';', names);
        }

        /// <summary>
        /// Creates the priorities of a class.
        /// </summary>
        /// <param name="class">The class.</param>
        /// <param name="priorities">The priorities with id, name and description, the highest first.</param>
        public void Priorities(ImportClass @class, IEnumerable<(string Id, string Name, string Description)> priorities)
        {
            var order = 0;

            foreach (var (key, name, description) in priorities)
            {
                CoreHub.PriorityManager.Add(new Priority
                {
                    Id = IdOf("priority", @class.Class.Id.ToString(), key),
                    Name = Cut(name, NameLength),
                    Description = description,
                    Order = order++,
                    ClassId = @class.Class.Id,
                    State = PriorityState.Active,
                    Created = DateTime.UtcNow,
                    Updated = DateTime.UtcNow
                });
            }
        }

        /// <summary>
        /// Creates the workflow of a class with its statuses and transitions.
        /// </summary>
        /// <param name="class">The class.</param>
        /// <param name="name">The name.</param>
        /// <param name="statuses">The statuses with id, name, description and category.</param>
        /// <param name="transitions">The transitions with their name and the ids of both ends.</param>
        /// <returns>The id of the workflow.</returns>
        public Guid Workflow
        (
            ImportClass @class,
            string name,
            IReadOnlyList<(string Id, string Name, string Description, string Category)> statuses,
            IEnumerable<(string Name, string From, string To)> transitions
        )
        {
            var classId = @class.Class.Id;
            var categories = CoreHub.StatusManager.GetStatusCategories(new Query<StatusCategory>()).ToList();
            var fallback = categories.FirstOrDefault(x => x.IsDefault) ?? categories.FirstOrDefault() ?? throw new AtlasException("categories");
            var workflow = new Workflow
            {
                Id = IdOf("workflow", classId.ToString()),
                Name = Cut(name, NameLength),
                ClassId = classId,
                State = WorkflowState.Active,
                WorkflowStatuses = [],
                Transitions = [],
                Created = DateTime.UtcNow,
                Updated = DateTime.UtcNow
            };
            var ids = new Dictionary<string, (Guid Id, string Name)>();
            var start = statuses.FirstOrDefault(x => x.Category == "ToDo").Id ?? statuses.FirstOrDefault().Id;

            foreach (var (key, title, description, category) in statuses)
            {
                var status = new Status
                {
                    Id = IdOf("status", classId.ToString(), key),
                    Name = Unique(title, ids.Values.Select(x => x.Name)),
                    Description = description,
                    CategoryId = (categories.FirstOrDefault(x => string.Equals(x.Name, category, StringComparison.OrdinalIgnoreCase)) ?? fallback).Id,
                    ClassId = classId,
                    State = StatusState.Active,
                    Created = DateTime.UtcNow,
                    Updated = DateTime.UtcNow
                };

                CoreHub.StatusManager.Add(status);
                workflow.WorkflowStatuses.Add(new WorkflowStatus
                {
                    WorkflowId = workflow.Id,
                    StatusId = status.Id,
                    X = 80 + ids.Count % 6 * 220,
                    Y = 180 + ids.Count / 6 * 160,
                    IsStart = key == start,
                    IsEnd = category == "Done"
                });
                ids[key] = (status.Id, status.Name);
                @class.Statuses.Add(status.Name);
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (title, from, to) in transitions)
            {
                if (from == to || !ids.TryGetValue(from, out var source) || !ids.TryGetValue(to, out var target))
                {
                    continue;
                }

                // the same transition may leave several statuses, its name is unique in the workflow
                var caption = names.Contains(Cut(title, NameLength)) ? Unique($"{Cut(title, 30)} ({Cut(source.Name, 30)})", names) : Cut(title, NameLength);

                names.Add(caption);
                workflow.Transitions.Add(new Transition
                {
                    Id = IdOf("transition", workflow.Id.ToString(), from, to, title),
                    Name = caption,
                    WorkflowId = workflow.Id,
                    SourceId = source.Id,
                    TargetId = target.Id,
                    State = TransitionState.Active,
                    Created = DateTime.UtcNow,
                    Updated = DateTime.UtcNow
                });
            }

            CoreHub.WorkflowManager.Add(workflow);

            return workflow.Id;
        }

        /// <summary>
        /// Reads the statuses of a workflow an earlier run created.
        /// </summary>
        /// <param name="class">The class.</param>
        public static void ReadStatuses(ImportClass @class)
        {
            var field = @class.Fields.Values.FirstOrDefault(x => x.FieldType == FieldType.Workflow && x.WorkflowId.HasValue);

            if (field is null || CoreHub.WorkflowManager.GetWorkflowWithStructure(field.WorkflowId.Value) is not { } workflow)
            {
                return;
            }

            foreach (var item in workflow.WorkflowStatuses ?? [])
            {
                @class.Statuses.Add((item.Status ?? CoreHub.StatusManager.GetStatus(item.StatusId))?.Name ?? string.Empty);
            }
        }

        /// <summary>
        /// Returns the security level a restricted object gets. It names no group, so it is closed
        /// for everybody until an administrator opens it: who the groups of the source are here is
        /// not the import's to guess.
        /// </summary>
        /// <param name="class">The class.</param>
        /// <param name="key">What identifies the restriction in the source.</param>
        /// <param name="name">The name.</param>
        /// <returns>The id of the level.</returns>
        public Guid Level(ImportClass @class, string key, string name)
        {
            var id = IdOf("level", @class.Class.Id.ToString(), key);

            if (_levels.Add(id) && CoreHub.SecurityLevelManager.GetSecurityLevel(id) is null)
            {
                var names = CoreHub.SecurityLevelManager.GetSecurityLevels(new Query<SecurityLevel>().WhereEquals(x => x.ClassId, @class.Class.Id)).Select(x => x.Name);

                CoreHub.SecurityLevelManager.Add(new SecurityLevel
                {
                    Id = id,
                    Name = Unique(name, names),
                    ClassId = @class.Class.Id,
                    PermittedGroupIds = [],
                    State = SecurityLevelState.Active,
                    Created = DateTime.UtcNow,
                    Updated = DateTime.UtcNow
                });
                _job.Note("level", name, @class.Class.Name);
            }

            return id;
        }

        /// <summary>
        /// Writes an object: creates it, brings it up to date or leaves it, as the import is asked to.
        /// </summary>
        /// <param name="item">The object.</param>
        /// <returns>True when the object is in the workspace afterwards.</returns>
        public bool Write(ImportObject item)
        {
            var existing = Get(item.Id);

            if (existing is null)
            {
                Add(item);
                _job.Count(AtlasCount.Created);

                return true;
            }

            if (existing.WorkspaceId != Workspace.Id)
            {
                _job.Note("elsewhere", item.OriginalKey ?? item.Summary, existing.Key);
                _job.Count(AtlasCount.Skipped);

                return false;
            }

            // an earlier run may have ended before the parent was there
            if (item.ParentId is { } parentId)
            {
                Attach(existing.Id, parentId);
                existing = Get(item.Id);
            }

            if (!_job.Options.Update)
            {
                _job.Count(AtlasCount.Unchanged);

                return true;
            }

            if (existing.ClassId != item.Class.Class.Id)
            {
                _job.Note("class", existing.Key, item.Class.Class.Name);
                _job.Count(AtlasCount.Skipped);

                return true;
            }

            _job.Count(Update(existing, item) ? AtlasCount.Updated : AtlasCount.Unchanged);

            return true;
        }

        /// <summary>
        /// Puts an object below its parent when both are here.
        /// </summary>
        /// <param name="id">The object.</param>
        /// <param name="parentId">The parent.</param>
        public void Attach(Guid id, Guid parentId)
        {
            if (Get(id) is not { } child || Get(parentId) is not { } parent || child.ParentId == parentId
                || (child.ParentId is not null && !_job.Options.Update))
            {
                return;
            }

            if (child.WorkspaceId != parent.WorkspaceId)
            {
                _job.Note("parent", child.Key, parent.Key);

                return;
            }

            try
            {
                CoreHub.ObjectManager.SetParent(id, parentId);
            }
            catch (InvalidOperationException)
            {
                // a hierarchy rule: too deep, or a circle in the source
                _job.Note("parent", child.Key, parent.Key);
            }
        }

        /// <summary>
        /// Adds a comment, unless it is there already.
        /// </summary>
        /// <param name="comment">The comment.</param>
        public void Add(Comment comment)
        {
            if (CoreHub.CommentManager.GetComment(comment.Id) is null)
            {
                CoreHub.CommentManager.Add(comment);
                _job.Count(AtlasCount.Comments);
            }
        }

        /// <summary>
        /// Checks whether a file is still to be fetched.
        /// </summary>
        /// <param name="id">The derived id.</param>
        /// <returns>True when it is not stored.</returns>
        public static bool Lacks(Guid id)
        {
            using var db = AtlasHub.OpenDatabase();

            return !db.Attachments.AsNoTracking().Any(x => x.Id == id);
        }

        /// <summary>
        /// Adds a file.
        /// </summary>
        /// <param name="attachment">The file.</param>
        public void Add(Attachment attachment)
        {
            if (CoreHub.AttachmentManager.Add(attachment))
            {
                _job.Count(AtlasCount.Attachments);
            }
        }

        /// <summary>
        /// Adds the labels of an object as tags.
        /// </summary>
        /// <param name="id">The object.</param>
        /// <param name="labels">The labels.</param>
        public static void Tag(Guid id, IEnumerable<string> labels)
        {
            var known = CoreHub.ObjectTagManager.GetTags(id).Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var label in labels.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => Cut(x, NameLength)))
            {
                if (known.Add(label))
                {
                    CoreHub.ObjectTagManager.Add(id, label, null);
                }
            }
        }

        /// <summary>
        /// Relates two objects.
        /// </summary>
        /// <param name="id">The derived id of the relation.</param>
        /// <param name="type">The key of the relation type.</param>
        /// <param name="sourceId">The source.</param>
        /// <param name="targetId">The target.</param>
        public void Relate(Guid id, string type, Guid sourceId, Guid targetId)
        {
            if (CoreHub.ObjectRelationManager.GetRelation(id) is not null
                || CoreHub.ObjectRelationManager.GetRelations(sourceId).Any(x => x.TypeKey == type && x.SourceObjectId == sourceId && x.TargetObjectId == targetId))
            {
                return;
            }

            CoreHub.ObjectRelationManager.Add(new ObjectRelation
            {
                Id = id,
                System = RelationSystem.Object,
                TypeKey = type,
                SourceObjectId = sourceId,
                TargetObjectId = targetId,
                CreatedById = _job.OwnerId,
                Created = DateTime.UtcNow
            });
            _job.Count(AtlasCount.Relations);
        }

        /// <summary>
        /// Adds a link to a web address.
        /// </summary>
        /// <param name="id">The derived id of the link.</param>
        /// <param name="objectId">The object.</param>
        /// <param name="address">The address.</param>
        /// <param name="title">The caption.</param>
        public void Relate(Guid id, Guid objectId, string address, string title)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
                || uri.AbsoluteUri.Length > 2048
                || CoreHub.ObjectRelationManager.GetRelation(id) is not null)
            {
                return;
            }

            CoreHub.ObjectRelationManager.Add(new ObjectRelation
            {
                Id = id,
                System = RelationSystem.Web,
                TypeKey = RelationType.WebLink,
                SourceObjectId = objectId,
                TargetUri = uri.AbsoluteUri,
                TargetTitle = Cut(string.IsNullOrWhiteSpace(title) ? uri.AbsoluteUri : title, 256),
                CreatedById = _job.OwnerId,
                Created = DateTime.UtcNow
            });
            _job.Count(AtlasCount.Relations);
        }

        /// <summary>
        /// Returns the relation type of a link type and creates it when there is none.
        /// </summary>
        /// <param name="name">The name of the link type.</param>
        /// <param name="outward">What the source does to the target.</param>
        /// <param name="inward">The same, seen from the target.</param>
        /// <returns>The key.</returns>
        public string RelationTypeOf(string name, string outward, string inward)
        {
            // the one link type of Jira that the application itself understands
            if (string.Equals(outward, "blocks", StringComparison.OrdinalIgnoreCase))
            {
                return RelationType.Blocks;
            }

            var slug = Slug().Replace((name ?? outward ?? "link").ToLowerInvariant(), "-").Trim('-');
            var key = Cut("jira-" + (slug.Length > 0 ? slug : AtlasId.Of(_connection.Name, "linktype", name ?? string.Empty).ToString("N")[..12]), NameLength);

            if (_relationTypes.Add(key) && CoreHub.ObjectRelationTypeManager.GetRelationType(key) is null)
            {
                CoreHub.ObjectRelationTypeManager.Store(new ObjectRelationType
                {
                    Key = key,
                    Label = Cut(outward ?? name, 256),
                    InverseLabel = Cut(inward ?? outward ?? name, 256),
                    Symmetric = string.Equals(outward, inward, StringComparison.OrdinalIgnoreCase),
                    System = RelationSystem.Object,
                    TargetClasses = [],
                    Cardinality = RelationCardinality.ManyToMany,
                    Effect = RelationEffect.None,
                    Active = true,
                    Order = 100
                });
            }

            return key;
        }

        /// <summary>
        /// Makes a document the home page of the workspace.
        /// </summary>
        /// <param name="id">The document.</param>
        public void SetHome(Guid id)
        {
            var workspace = CoreHub.WorkspaceManager.GetWorkspace(Workspace.Id);

            workspace.HomeId = id;
            workspace.Updated = DateTime.UtcNow;
            CoreHub.WorkspaceManager.Update(workspace);
            Workspace = workspace;
        }

        /// <summary>
        /// Writes down what grew while the objects were read: the choices of the selections. It
        /// also runs when an import ends early, so no value is left without its choice.
        /// </summary>
        public void Flush()
        {
            foreach (var @class in _classes.Values)
            {
                foreach (var id in @class.Grown)
                {
                    var field = CoreHub.FieldManager.GetField(id);

                    if (field is null)
                    {
                        continue;
                    }

                    field.Options = [.. (field.Options ?? []).Union(@class.Fields[id].Options)];
                    field.Updated = DateTime.UtcNow;
                    CoreHub.FieldManager.Update(field);
                }

                @class.Grown.Clear();
            }

            Stamp();
        }

        /// <summary>
        /// Completes the workspace: lays the new fields out in the forms, adds the views of an
        /// import with issues and a home page where there is none.
        /// </summary>
        /// <param name="issues">Whether the import brought issues.</param>
        public void Complete(bool issues)
        {
            foreach (var @class in _classes.Values.Where(x => x.Added.Count > 0))
            {
                Lay(@class);
            }

            if (issues && !CoreHub.ObjectViewManager.GetViewsForWorkspace(Workspace.Id, ObjectKind.Issue).Any())
            {
                var order = 0;

                foreach (var (name, type) in new[] { ("Issues", ObjectViewType.Issues), ("Dashboard", ObjectViewType.Dashboard), ("Scrum", ObjectViewType.ScrumSprint) })
                {
                    CoreHub.ObjectViewManager.AddObjectView(new ObjectView
                    {
                        Id = Guid.NewGuid(),
                        Name = name,
                        Kind = ObjectKind.Issue,
                        ViewType = type,
                        Order = order++,
                        State = ObjectViewState.Active,
                        WorkspaceId = Workspace.Id,
                        Created = DateTime.UtcNow,
                        Updated = DateTime.UtcNow
                    });
                }
            }

            // only now: an earlier home page would have taken the key of the first issue
            CoreHub.WorkspaceManager.EnsureHome(Workspace.Id, _job.OwnerId, Culture());
        }

        /// <summary>
        /// Shortens a text.
        /// </summary>
        /// <param name="text">The text. May be null.</param>
        /// <param name="length">The longest length.</param>
        /// <returns>The text on one line, ending with an ellipsis when it was cut.</returns>
        public static string Cut(string text, int length)
        {
            var line = Regex.Replace(text ?? string.Empty, @"\s+", " ").Trim();

            return line.Length <= length ? line : line[..(length - 1)].TrimEnd() + "…";
        }

        /// <summary>
        /// Creates the workspace of a project or space, closed for everybody but the administrators.
        /// </summary>
        private Workspace Create(string key, string name, string description)
        {
            var id = IdOf("workspace", key);

            if (CoreHub.WorkspaceManager.GetWorkspace(id) is { } existing)
            {
                return existing;
            }

            // the key of a personal space (~name) or a long one does not fit
            var code = NoKey().Replace(key, string.Empty).ToUpperInvariant();

            code = code[..Math.Min(10, code.Length)];

            if (code.Length < 2 || WorkspaceManager.ReservedWorkspaceKeys.Contains(code.ToLowerInvariant()))
            {
                throw new AtlasException("key", key);
            }

            if (CoreHub.WorkspaceManager.GetWorkspaceByKey(code) is { } other)
            {
                throw new AtlasException("taken", code, other.Name);
            }

            // before the workspace: from its first moment on nobody else can read it. Without a
            // grant it would be open to everybody, so an import that cannot close it ends here
            if (!Close(id))
            {
                throw new AtlasException("grant");
            }

            CoreHub.WorkspaceManager.Add(new Workspace
            {
                Id = id,
                Key = code,
                Name = Unique(name, CoreHub.WorkspaceManager.GetWorkspaces(new Query<Workspace>()).Select(x => x.Name)),
                Description = description,
                Icon = Icon(id),
                State = WorkspaceState.Active,
                AccessModifier = WorkspaceAccessModifier.Public,
                CreatorId = _job.OwnerId,
                Created = DateTime.UtcNow,
                Updated = DateTime.UtcNow
            });

            return CoreHub.WorkspaceManager.GetWorkspace(id);
        }

        /// <summary>
        /// Creates an object with its values in one commit.
        /// </summary>
        private void Add(ImportObject item)
        {
            var keeps = item.OriginalKey is { } original
                && original.StartsWith(Workspace.Key + "-", StringComparison.OrdinalIgnoreCase)
                && IsFree(original);
            var key = keeps ? item.OriginalKey : item.ReservedKey ?? NextKey();
            var created = item.Created ?? DateTime.UtcNow;
            var @object = new ObjectEntity
            {
                Id = item.Id,
                Key = key,
                WorkspaceId = Workspace.Id,
                ClassId = item.Class.Class.Id,
                Kind = item.Class.Class.Kind,
                Icon = item.Class.Class.Icon,
                State = WorkspaceState.Active,
                Summary = Title(item, out var description),
                Description = description,
                ParentId = item.ParentId is { } parent && Get(parent)?.WorkspaceId == Workspace.Id ? parent : null,
                SecurityLevelId = item.SecurityLevelId,
                CreatorId = item.CreatorId,
                AssigneeId = item.AssigneeId,
                Created = created,
                Updated = item.Updated ?? created
            };

            using (CoreHub.CommitManager.BeginCommit(item.Id, CommitType.Created, _job.OwnerId))
            {
                try
                {
                    CoreHub.ObjectManager.Add(@object);
                }
                catch (InvalidOperationException) when (@object.ParentId is not null)
                {
                    // deeper than the hierarchy allows: the object stands on its own
                    @object.ParentId = null;
                    CoreHub.ObjectManager.Add(@object);
                    _job.Note("parent", key, item.OriginalKey ?? item.Summary);
                }

                foreach (var (fieldId, value) in item.Values.Where(x => !string.IsNullOrEmpty(x.Value)))
                {
                    WriteValue(item.Id, fieldId, value);
                }

                WorkflowStart.Apply(@object);
            }

            if (!keeps && item.OriginalKey is not null)
            {
                // links and searches with the former key still find it
                if (IsFree(item.OriginalKey))
                {
                    AddFormerKey(item.OriginalKey, item.Id);
                }
                else
                {
                    _job.Note("key", item.OriginalKey, key);
                }
            }

            _stamps[item.Id] = item.Updated ?? created;
        }

        /// <summary>
        /// Records a former key of an object, unless it is there already.
        /// </summary>
        private static void AddFormerKey(string key, Guid objectId)
        {
            using var db = AtlasHub.OpenDatabase();

            if (!db.ObjectKeyAliases.Any(x => x.Key == key))
            {
                db.ObjectKeyAliases.Add(new ObjectKeyAlias { Key = key, ObjectId = objectId, Created = DateTime.UtcNow });
                db.SaveChanges();
            }
        }

        /// <summary>
        /// Brings an object up to date.
        /// </summary>
        private bool Update(ObjectEntity existing, ImportObject item)
        {
            var summary = Title(item, out var description);
            var current = CoreHub.ValueManager.GetData([existing.Id], [.. item.Values.Keys]);
            var changed = item.Values
                .Where(x => !string.Equals(current.GetValueOrDefault((existing.Id, x.Key)) ?? string.Empty, x.Value ?? string.Empty, StringComparison.Ordinal))
                .ToList();

            // a restriction is taken over, but never lifted: that is for an administrator to decide
            var level = existing.SecurityLevelId ?? item.SecurityLevelId;

            if (changed.Count == 0
                && existing.Summary == summary
                && (existing.Description ?? string.Empty) == (description ?? string.Empty)
                && existing.AssigneeId == item.AssigneeId
                && existing.SecurityLevelId == level)
            {
                return false;
            }

            using var scope = CoreHub.CommitManager.BeginCommit(existing.Id, CommitType.Updated, _job.OwnerId);

            foreach (var (fieldId, value) in changed)
            {
                WriteValue(existing.Id, fieldId, value ?? string.Empty);
            }

            existing.Summary = summary;
            existing.Description = description;
            existing.AssigneeId = item.AssigneeId;
            existing.SecurityLevelId = level;
            existing.UpdaterId = _job.OwnerId;
            existing.Updated = DateTime.UtcNow;

            // the navigation properties of a read would override the ids just set
            existing.Assignee = null;
            existing.Updater = null;
            existing.SecurityLevel = null;
            CoreHub.ObjectManager.Update(existing);

            return true;
        }

        /// <summary>
        /// Returns the title the database can hold; a longer one also leads the text.
        /// </summary>
        private string Title(ImportObject item, out string description)
        {
            var title = Cut(string.IsNullOrWhiteSpace(item.Summary) ? item.OriginalKey ?? "?" : item.Summary, 255);

            description = item.Description;

            if (_summaryLength is not { } length || title.Length <= length)
            {
                return title;
            }

            _job.Note("title", item.OriginalKey ?? title);
            description = WebMarkup.MarkupConverter.Prepend(title, description);

            return Cut(title, length);
        }

        private static void WriteValue(Guid objectId, Guid fieldId, string data)
        {
            var existing = CoreHub.ValueManager.GetValue(objectId, fieldId);

            if (existing is null)
            {
                if (data.Length > 0)
                {
                    CoreHub.ValueManager.Add(new Value { ObjectId = objectId, FieldId = fieldId, Data = data, Created = DateTime.UtcNow, Updated = DateTime.UtcNow });
                }

                return;
            }

            existing.Data = data;
            existing.Updated = DateTime.UtcNow;
            CoreHub.ValueManager.Update(existing);
        }

        /// <summary>
        /// Puts the time of the last change of the originals back, which every write replaces by
        /// the current one. Without it a list ordered by it would show the import, not the work.
        /// </summary>
        private void Stamp()
        {
            using var db = AtlasHub.OpenDatabase();

            if (_stamps.Count == 0 || !db.Database.IsRelational())
            {
                return;
            }

            using (var transaction = db.Database.BeginTransaction())
            {
                foreach (var (id, updated) in _stamps)
                {
                    db.Objects.Where(x => x.Id == id).ExecuteUpdate(x => x.SetProperty(y => y.Updated, updated));
                }

                transaction.Commit();
            }

            _stamps.Clear();
            EntityVersions.Advance([typeof(ObjectEntity)]);
        }

        /// <summary>
        /// Lays the fields of a new class out in its three forms. Forms somebody already arranged
        /// are left alone.
        /// </summary>
        private void Lay(ImportClass @class)
        {
            foreach (var form in CoreHub.FormManager.GetForms(new Query<Form>().WhereEquals(x => x.ClassId, @class.Class.Id)).ToList())
            {
                var stored = CoreHub.FormManager.GetFormWithStructure(form.Id);

                if (stored?.Tabs?.Any(x => x.Elements?.Count > 0) == true)
                {
                    _job.Note("forms", @class.Class.Name, string.Join(", ", @class.Added.Select(x => x.Name)));

                    continue;
                }

                // a state is never entered when an object is created
                var fields = @class.Added.Where(x => form.FormType != FormType.Create || x.FieldType != FieldType.Workflow);

                CoreHub.FormManager.SaveFormStructure(form.Id, new FormStructureSnapshot
                {
                    FormName = form.Name,
                    FormDescription = form.Description,
                    Tabs = [new TabSnapshot { Name = @class.Class.Name, Children = [.. fields.Select(x => new FieldRefSnapshot { FieldId = x.Id })] }]
                }, stored?.Version ?? form.Version);
            }
        }

        /// <summary>
        /// Returns a name nothing else has, naming the product and then counting.
        /// </summary>
        private string Unique(string name, IEnumerable<string> taken)
        {
            var names = taken.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var result = Cut(string.IsNullOrWhiteSpace(name) ? "?" : name, NameLength);

            for (var number = 1; names.Contains(result); number++)
            {
                var suffix = number == 1 ? $" ({_connection.Product})" : $" ({_connection.Product} {number})";

                result = Cut(name, NameLength - suffix.Length) + suffix;
            }

            return result;
        }

        private bool IsFree(string key)
        {
            return !_reserved.Contains(key) && CoreHub.ObjectManager.GetObjectByKey(key) is null;
        }

        private CultureInfo Culture()
        {
            var language = CoreHub.IdentityManager.GetIdentity(_job.OwnerId)?.Language;

            try
            {
                return string.IsNullOrWhiteSpace(language) ? CultureInfo.CurrentCulture : CultureInfo.GetCultureInfo(language);
            }
            catch (CultureNotFoundException)
            {
                return CultureInfo.CurrentCulture;
            }
        }

        private static ImageIcon Icon(Guid id)
        {
            try
            {
                return CoreHub.GenerateIcon(id);
            }
            catch (Exception)
            {
                // the picture is decoration; without a data directory there is none
                return null;
            }
        }

        private static int Number(string key)
        {
            return int.TryParse(key?.Split('-')[^1], out var number) ? number : 1;
        }

        [GeneratedRegex("[^a-zA-Z0-9-]")]
        private static partial Regex NoKey();

        [GeneratedRegex("[^a-z0-9]+")]
        private static partial Regex Slug();
    }
}
