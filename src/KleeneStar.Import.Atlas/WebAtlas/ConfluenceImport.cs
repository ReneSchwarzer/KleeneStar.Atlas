using KleeneStar.Core;
using KleeneStar.Core.WebManager;
using KleeneStar.Import.Atlas.WebMarkup;
using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Imports a Confluence space: its pages become documents in the same tree, its blog posts
    /// become posts, both with their labels, comments and files.
    /// </summary>
    internal sealed partial class ConfluenceImport
    {
        /// <summary>
        /// A page or blog post, as the list describes it.
        /// </summary>
        private sealed record Page(string Id, Guid ObjectId, bool Blog, string Title, IReadOnlyList<string> Ancestors, bool? Restricted, JsonElement Item)
        {
            /// <summary>
            /// Gets or sets the key the object has or will have.
            /// </summary>
            public string Key { get; set; }
        }

        private readonly IConfluenceSource _source;
        private readonly AtlasConnection _connection;
        private readonly AtlasSettings _settings;
        private readonly AtlasJob _job;

        private readonly Dictionary<string, Page> _pages = [];
        private readonly Dictionary<string, Page> _titles = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<JsonElement>> _files = [];
        private readonly Dictionary<string, string> _names = [];

        private AtlasPeople _people;
        private ImportTarget _target;
        private string _spaceKey;
        private string _homeId;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="source">The running Confluence or the export.</param>
        /// <param name="connection">The connection.</param>
        /// <param name="settings">The settings.</param>
        /// <param name="job">The import.</param>
        public ConfluenceImport(IConfluenceSource source, AtlasConnection connection, AtlasSettings settings, AtlasJob job)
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

            var space = _source.Space(_job.Options.Key);

            _spaceKey = space.Text("key") ?? _job.Options.Key;

            // the list comes first: links between pages need the keys of all of them, and nothing
            // is created for a space that cannot be read
            var items = Contents("page").Concat(Contents("blogpost")).ToList();

            _people = new AtlasPeople(_settings, _job);
            _target = new ImportTarget(_connection, _job, _spaceKey, space.Text("name"), space.Text("description", "plain", "value"));
            Index(items);
            Home(space.Text("homepage", "id"));

            try
            {
                var done = 0;

                // a page is written after the one above it
                foreach (var page in _pages.Values.OrderBy(x => x.Ancestors.Count).ToList())
                {
                    _job.Advance(0.1 + 0.85 * done / _pages.Count, "pages", page.Title, (done + 1).ToString(), _pages.Count.ToString());
                    done++;

                    try
                    {
                        Write(page);
                    }
                    catch (InvalidOperationException ex)
                    {
                        _job.Note("object", page.Title, ex.Message);
                        _job.Count(AtlasCount.Skipped);
                    }
                }
            }
            finally
            {
                _target.Flush();
            }

            _job.Advance(0.98, "finish");
            _target.Complete(issues: false);
        }

        /// <summary>
        /// Lists the published contents of a type.
        /// </summary>
        private IEnumerable<JsonElement> Contents(string type)
        {
            var count = 0;

            foreach (var item in _source.Contents(_spaceKey, type))
            {
                _job.Advance(0.05, "list", (++count).ToString());

                yield return item;
            }
        }

        /// <summary>
        /// Sets a key aside for every page, so that a text can link to one written later.
        /// </summary>
        private void Index(IEnumerable<JsonElement> items)
        {
            foreach (var item in items.Where(x => x.Text("id") is not null))
            {
                var id = item.Text("id");
                var page = new Page
                (
                    id,
                    _target.IdOf("content", id),
                    item.Text("type") == "blogpost",
                    item.Text("title") ?? "?",
                    [.. item.Entries("ancestors").Select(x => x.Text("id")).Where(x => x is not null)],
                    Restricted(item),
                    item
                );

                if (_pages.TryAdd(id, page))
                {
                    page.Key = ImportTarget.Get(page.ObjectId)?.Key ?? _target.NextKey();

                    if (!page.Blog || !_titles.ContainsKey(page.Title))
                    {
                        _titles[page.Title] = page;
                    }
                }
            }
        }

        /// <summary>
        /// Decides whether the start page of the space becomes the home page of the workspace:
        /// when it has none yet and everybody may read the page.
        /// </summary>
        private void Home(string id)
        {
            if (id is not null && _pages.TryGetValue(id, out var home) && !IsRestricted(home)
                && (_target.Workspace.HomeId is null || _target.Workspace.HomeId == home.ObjectId))
            {
                _homeId = id;
            }
        }

        /// <summary>
        /// Writes a page or post with everything attached to it.
        /// </summary>
        private void Write(Page page)
        {
            var @class = page.Blog
                ? _target.Class("blogpost", ObjectKind.Blog, "News", null, "/kleenestar/assets/icons/release.svg")
                : _target.Class("page", ObjectKind.Document, "Page", null, "/kleenestar/assets/icons/doc.svg");
            var converter = new MarkupConverter(new Resolver(this, page));
            var history = page.Item.At("history");
            var author = history.At("createdBy");
            var creator = _people.Find(author);
            var isHome = page.Id == _homeId;

            // the home page stands outside the tree, what was below it moves to the top
            var parentId = page.Ancestors.LastOrDefault(_pages.ContainsKey);
            var item = new ImportObject
            {
                Id = page.ObjectId,
                Class = @class,
                ReservedKey = page.Key,
                Summary = page.Title,
                Description = Convert(converter, page.Item, null, page.Title),
                ParentId = page.Blog || isHome || parentId is null || parentId == _homeId ? null : _pages[parentId].ObjectId,
                SecurityLevelId = IsRestricted(page) ? _target.Level(@class, "restricted", "Restricted (Confluence)") : null,
                CreatorId = creator?.Id,
                Created = history.Moment("createdDate"),
                Updated = page.Item.Moment("version", "when") ?? history.Moment("createdDate")
            };

            if (creator is null && author.Exists())
            {
                item.Values[_target.Field(@class, JiraFields.People, "Original people", FieldType.Text).Id] = $"Creator: {AtlasPeople.Name(author)}";
            }

            if (!_target.Write(item))
            {
                return;
            }

            if (isHome && _target.Workspace.HomeId is null)
            {
                _target.SetHome(page.ObjectId);
            }

            ImportTarget.Tag(page.ObjectId, page.Item.Entries("metadata", "labels", "results").Select(x => x.Text("name") ?? x.Text("label")));

            if (_job.Options.Attachments)
            {
                Attachments(page);
            }

            if (_job.Options.Comments)
            {
                Comments(page, converter, isHome);
            }
        }

        private void Attachments(Page page)
        {
            if (Files(page.Id).Count > 0 && !_source.HasFiles)
            {
                _job.Note("nofiles");

                return;
            }

            foreach (var file in Files(page.Id))
            {
                _job.Token.ThrowIfCancellationRequested();

                var id = FileId(file);
                var name = file.Text("title") ?? "file";

                if (!ImportTarget.Lacks(id))
                {
                    continue;
                }

                if (TooLarge(file) || _source.Download(file) is not { } content)
                {
                    _job.Note("file", name, page.Title);

                    continue;
                }

                _target.Add(new Attachment
                {
                    Id = id,
                    ObjectId = page.ObjectId,
                    FileName = name,
                    ContentType = ContentType(file),
                    Description = file.Text("metadata", "comment") ?? file.Text("extensions", "comment"),
                    Content = content,
                    UploaderId = _people.Find(file.At("version", "by"))?.Id,
                    Created = file.Moment("version", "when") ?? DateTime.UtcNow
                });
            }
        }

        private void Comments(Page page, MarkupConverter converter, bool isHome)
        {
            var comments = _source.Comments(page.Id)
                .Where(x => x.Text("id") is not null)
                .OrderBy(Written)
                .ToList();

            if (comments.Count == 0)
            {
                return;
            }

            if (isHome)
            {
                // a home page has no comments
                _job.Note("homecomments", comments.Count.ToString());

                return;
            }

            var ids = comments.Select(x => x.Text("id")).ToHashSet();
            var written = new HashSet<string>();

            foreach (var comment in comments)
            {
                var id = comment.Text("id");
                var by = comment.At("history", "createdBy").Exists() ? comment.At("history", "createdBy") : comment.At("version", "by");
                var author = _people.Find(by);
                var quote = comment.Text("extensions", "inlineProperties", "originalSelection");
                var lead = string.Join(" · ", new[]
                {
                    author is null ? JiraImport.Signature(by, Written(comment)) : null,
                    string.IsNullOrWhiteSpace(quote) ? null : $"„{ImportTarget.Cut(quote, 300)}“"
                }.Where(x => x is not null));
                var content = Convert(converter, comment, lead, page.Title);

                if (content.Length == 0)
                {
                    continue;
                }

                // a thread has one level here: an answer to an answer joins the first comment
                var root = comment.Entries("ancestors").Select(x => x.Text("id")).FirstOrDefault(ids.Contains);

                _target.Add(new Comment
                {
                    Id = _target.IdOf("comment", id),
                    ObjectId = page.ObjectId,
                    AuthorId = author?.Id ?? _job.OwnerId,
                    Content = content,
                    State = CommentState.Active,
                    Visibility = CommentVisibility.Public,
                    ParentCommentId = root is not null && written.Contains(root) ? _target.IdOf("comment", root) : null,
                    Created = Written(comment)
                });
                written.Add(id);
            }
        }

        /// <summary>
        /// Checks whether a page is closed for some: by itself or by a page above it. A page above
        /// that the account cannot see is closed for it, so it counts.
        /// </summary>
        private bool IsRestricted(Page page)
        {
            return page.Restricted != false || page.Ancestors.Any(x => !_pages.TryGetValue(x, out var above) || above.Restricted != false);
        }

        /// <summary>
        /// Reads the restrictions of a page.
        /// </summary>
        /// <returns><see langword="null"/> when the answer does not tell them.</returns>
        private bool? Restricted(JsonElement item)
        {
            var read = _source.Readers(item);

            int? Count(string name)
            {
                var list = read.At(name);

                return !list.Exists() ? null
                    : list.ValueKind == JsonValueKind.Array ? list.GetArrayLength()
                    : (int)Math.Max(list.Number("size"), list.Entries("results").Count());
            }

            var users = Count("user");
            var groups = Count("group");

            return users is null || groups is null ? users > 0 || groups > 0 ? true : null : users + groups > 0;
        }

        /// <summary>
        /// Returns the files of a page.
        /// </summary>
        private List<JsonElement> Files(string pageId)
        {
            if (!_files.TryGetValue(pageId, out var files))
            {
                _files[pageId] = files = [.. _source.Files(pageId).Where(x => x.Text("id") is not null)];
            }

            return files;
        }

        /// <summary>
        /// Returns the id of a file; a new version there is a new one here, and continues the chain.
        /// </summary>
        private Guid FileId(JsonElement file)
        {
            return _target.IdOf("file", file.Text("id"), file.Text("version", "number") ?? "1");
        }

        private bool TooLarge(JsonElement file)
        {
            return file.Number("extensions", "fileSize") > Math.Max(1, _settings.MaxAttachmentMegabytes) * 1024L * 1024L;
        }

        private static string ContentType(JsonElement file)
        {
            return file.Text("extensions", "mediaType") ?? file.Text("metadata", "mediaType") ?? "application/octet-stream";
        }

        private static DateTime Written(JsonElement comment)
        {
            return comment.Moment("history", "createdDate") ?? comment.Moment("version", "when") ?? DateTime.UtcNow;
        }

        private string Convert(MarkupConverter converter, JsonElement content, string lead, string title)
        {
            var document = converter.Convert(_source.Markup(content), lead, out var plain);

            if (plain)
            {
                _job.Note("plain", title);
            }

            return document;
        }

        [GeneratedRegex(@"/(?:display|spaces/viewspace\.action)/([^/?#]+)/([^/?#]+)")]
        private static partial Regex Display();

        [GeneratedRegex(@"[?&]pageId=(\d+)")]
        private static partial Regex PageId();

        [GeneratedRegex(@"/download/(?:attachments|thumbnails)/(\d+)/([^/?#]+)")]
        private static partial Regex Download();

        /// <summary>
        /// Finds what the texts of a page refer to.
        /// </summary>
        private sealed class Resolver(ConfluenceImport import, Page page) : IMarkupResolver
        {
            public string Link(string address)
            {
                var uri = import._source.Site.Resolve(address);

                if (!import._source.Site.IsOwn(uri))
                {
                    return address.StartsWith('#') ? null : address;
                }

                if (PageId().Match(uri.Query) is { Success: true } id && import._pages.TryGetValue(id.Groups[1].Value, out var target))
                {
                    return Address(target);
                }

                if (Display().Match(uri.AbsolutePath) is { Success: true } display)
                {
                    return Page(WebUtility.UrlDecode(display.Groups[2].Value), WebUtility.UrlDecode(display.Groups[1].Value));
                }

                return Stored(uri, false) ?? import._source.Site.Address(uri);
            }

            public string Picture(string address)
            {
                var uri = import._source.Site.Resolve(address);

                return import._source.Site.IsOwn(uri) ? Stored(uri, true) : uri?.AbsoluteUri;
            }

            public string File(string fileName, string title, string space, bool picture)
            {
                var owner = page;

                if (title is not null && (!IsHere(space) || !import._titles.TryGetValue(title, out owner)))
                {
                    return null;
                }

                return Stored(owner.Id, fileName, picture);
            }

            public string Page(string title, string space)
            {
                return IsHere(space) && import._titles.TryGetValue(title, out var target)
                    ? Address(target)
                    : import._source.Site.Address(new Uri(import._source.Site.BaseUri, $"display/{Uri.EscapeDataString(space ?? import._spaceKey)}/{Uri.EscapeDataString(title)}"));
            }

            public string Key(string title, string space)
            {
                return IsHere(space) && import._titles.TryGetValue(title, out var target) ? target.Key : null;
            }

            public string Issue(string key)
            {
                return CoreHub.ObjectManager.GetObjectByKey(key) is { } issue ? AtlasAddresses.Object(issue.Kind, issue.Key) : null;
            }

            public string Person(string key, string name)
            {
                var id = key ?? name ?? string.Empty;

                if (!import._names.TryGetValue(id, out var shown))
                {
                    import._names[id] = shown = import._source.Person(key, name) ?? name ?? "?";
                }

                return shown;
            }

            public void Unknown(string macro)
            {
                import._job.Note("macro", macro);
            }

            public void Changed(MarkupChange change, string subject)
            {
                // the tree of the page itself, named by its title or as the start page
                if (change == MarkupChange.Tree && (subject == page.Title || subject == "@home" && page.Id == import._homeId))
                {
                    return;
                }

                import._job.Note(change.ToString().ToLowerInvariant(), page.Title, subject);
            }

            private bool IsHere(string space)
            {
                return string.IsNullOrEmpty(space) || string.Equals(space, import._spaceKey, StringComparison.OrdinalIgnoreCase);
            }

            private static string Address(Page target)
            {
                return AtlasAddresses.Object(target.Blog ? ObjectKind.Blog : ObjectKind.Document, target.Key);
            }

            private string Stored(Uri uri, bool picture)
            {
                return Download().Match(uri.AbsolutePath) is { Success: true } file && import._pages.ContainsKey(file.Groups[1].Value)
                    ? Stored(file.Groups[1].Value, WebUtility.UrlDecode(file.Groups[2].Value), picture)
                    : null;
            }

            private string Stored(string pageId, string fileName, bool picture)
            {
                var file = import._job.Options.Attachments ? import.Files(pageId).FirstOrDefault(x => string.Equals(x.Text("title"), fileName, StringComparison.OrdinalIgnoreCase)) : default;

                return file.Exists() && !import.TooLarge(file) && import._source.Has(file) ? AtlasAddresses.File(import.FileId(file), picture) : null;
            }
        }
    }
}
