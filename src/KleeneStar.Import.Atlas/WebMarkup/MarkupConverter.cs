using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WebExpress.WebUI.WebEditor;

namespace KleeneStar.Import.Atlas.WebMarkup
{
    /// <summary>
    /// Writes the HTML Jira renders and the storage format of Confluence as the document the
    /// prose editor stores.
    /// </summary>
    /// <remarks>
    /// Macros with a counterpart become its add-on (notices, code, status labels, contents, child
    /// pages, included pages), sections with columns become the rows and regions of the document. A
    /// macro without a counterpart keeps its text; one without a text leaves its name behind, so
    /// the reader sees that something stood there.
    /// </remarks>
    internal sealed partial class MarkupConverter
    {
        /// <summary>Deeper structures are written as text: the stored document has a depth limit.</summary>
        private const int MaxDepth = 32;

        /// <summary>The most regions of a row.</summary>
        private const int MaxColumns = 6;

        /// <summary>The deepest level the list of child pages shows.</summary>
        private const int MaxLevels = 6;

        /// <summary>The width a page is taken to have where columns mix pixels and shares.</summary>
        private const double PageWidth = 960;

        /// <summary>The shares of the columns of a page layout, in percent.</summary>
        private static readonly Dictionary<string, double[]> _layouts = new()
        {
            ["two_left_sidebar"] = [30, 70], ["two_right_sidebar"] = [70, 30], ["three_with_sidebars"] = [20, 60, 20]
        };

        private static readonly JsonSerializerOptions _options = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 256 };

        private static readonly HashSet<string> _headings = ["h1", "h2", "h3", "h4", "h5", "h6"];

        private static readonly HashSet<string> _transparent =
        [
            "div", "section", "article", "aside", "header", "footer", "main", "nav", "figure", "figcaption", "address", "details", "summary", "dl", "dt", "dd", "center", "form", "fieldset",
            "ac:layout", "ac:layout-section", "ac:layout-cell", "ac:rich-text-body", "ac:task-body"
        ];

        private static readonly HashSet<string> _dropped =
        [
            "script", "style", "template", "iframe", "object", "embed", "noscript", "head", "title", "meta", "link", "colgroup", "col", "svg", "math", "input", "select", "textarea", "button",
            "ac:placeholder", "ac:parameter"
        ];

        private static readonly Dictionary<string, string> _marks = new()
        {
            ["b"] = "bold", ["strong"] = "bold", ["i"] = "italic", ["em"] = "italic", ["cite"] = "italic", ["u"] = "underline", ["ins"] = "underline", ["s"] = "strikethrough",
            ["del"] = "strikethrough", ["strike"] = "strikethrough", ["code"] = "code", ["tt"] = "code", ["kbd"] = "code", ["sup"] = "superscript", ["sub"] = "subscript"
        };

        private static readonly HashSet<string> _inlineMacros = ["status", "jira", "jiraissues", "anchor", "view-file", "profile", "emoticon", "color"];

        private static readonly Dictionary<string, string> _notices = new()
        {
            ["info"] = "info", ["tip"] = "success", ["note"] = "warning", ["warning"] = "danger", ["panel"] = "secondary"
        };

        private static readonly Dictionary<string, string> _tones = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Green"] = "success", ["Yellow"] = "warning", ["Red"] = "danger", ["Blue"] = "info", ["Purple"] = "primary"
        };

        private static readonly Dictionary<string, string> _languages = new(StringComparer.OrdinalIgnoreCase)
        {
            ["bash"] = "bash", ["shell"] = "bash", ["sh"] = "bash", ["vb"] = "visualbasic", ["visualbasic"] = "visualbasic", ["cpp"] = "cpp", ["c++"] = "cpp", ["c"] = "cpp",
            ["c#"] = "csharp", ["csharp"] = "csharp", ["groovy"] = "groovy", ["java"] = "java", ["js"] = "javascript", ["jscript"] = "javascript", ["javascript"] = "javascript",
            ["actionscript"] = "javascript", ["json"] = "json", ["php"] = "php", ["powershell"] = "powershell", ["py"] = "python", ["python"] = "python", ["xml"] = "xml", ["html"] = "xml",
            ["html/xml"] = "xml", ["xhtml"] = "xml"
        };

        private readonly IMarkupResolver _resolver;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="resolver">Finds what the text refers to.</param>
        public MarkupConverter(IMarkupResolver resolver)
        {
            _resolver = resolver;
        }

        /// <summary>
        /// Writes markup as a stored document.
        /// </summary>
        /// <param name="markup">The markup. May be null.</param>
        /// <param name="lead">A sentence put before the text in italics, or <see langword="null"/>.</param>
        /// <param name="plain">Whether the text had to be stored without its formatting, because
        /// it exceeds what a document may hold.</param>
        /// <returns>The document, or an empty text when there is nothing in it.</returns>
        public string Convert(string markup, string lead, out bool plain)
        {
            return Convert(MarkupNode.Parse(markup), lead, out plain);
        }

        /// <summary>
        /// Writes parsed markup as a stored document.
        /// </summary>
        /// <param name="nodes">The nodes.</param>
        /// <param name="lead">A sentence put before the text in italics, or <see langword="null"/>.</param>
        /// <param name="plain">Whether the text had to be stored without its formatting, because
        /// it exceeds what a document may hold.</param>
        /// <returns>The document, or an empty text when there is nothing in it.</returns>
        public string Convert(IReadOnlyList<MarkupNode> nodes, string lead, out bool plain)
        {
            var blocks = Blocks(nodes, 0, true);

            plain = false;

            if (!string.IsNullOrEmpty(lead))
            {
                blocks.Insert(0, Node("p", [Run(lead, new() { ["italic"] = null })]));
            }

            if (blocks.Count == 0)
            {
                return string.Empty;
            }

            var document = Serialize(blocks);

            if (EditorState.IsState(document))
            {
                return document;
            }

            plain = true;

            var text = string.Concat(nodes.Select(x => x.InnerText()));

            return EditorState.FromText((lead + "\n" + (text.Length > 1000000 ? text[..1000000] : text)).Trim());
        }

        /// <summary>
        /// Puts a line before a stored document.
        /// </summary>
        /// <param name="line">The line.</param>
        /// <param name="document">The document, or an empty text.</param>
        /// <returns>The document with the line in bold at its top.</returns>
        public static string Prepend(string line, string document)
        {
            var lead = Node("p", [Run(line, new() { ["bold"] = null })]);

            if (string.IsNullOrEmpty(document) || !EditorState.IsState(document))
            {
                return Serialize([lead]);
            }

            var state = JsonNode.Parse(document, documentOptions: new JsonDocumentOptions { MaxDepth = 256 });

            state["doc"]["children"].AsArray().Insert(0, lead);

            return state.ToJsonString(_options);
        }

        /// <summary>
        /// Returns the blocks of a list of nodes; text between blocks becomes a paragraph.
        /// </summary>
        /// <param name="nodes">The nodes.</param>
        /// <param name="depth">The number of elements around them.</param>
        /// <param name="top">Whether the blocks stand on the level of the document, the only one
        /// with rows.</param>
        private List<JsonObject> Blocks(IEnumerable<MarkupNode> nodes, int depth, bool top = false)
        {
            var blocks = new List<JsonObject>();
            var line = new List<JsonObject>();

            void Flush()
            {
                if (Trim(line) is { Count: > 0 } content)
                {
                    blocks.Add(Node("p", content));
                }

                line = [];
            }

            foreach (var node in nodes)
            {
                if (!IsBlock(node))
                {
                    line.AddRange(Inline(node, [], false));

                    continue;
                }

                Flush();

                if (depth >= MaxDepth)
                {
                    var text = Collapse(node.InnerText()).Trim();

                    if (text.Length > 0)
                    {
                        blocks.Add(Node("p", [Run(text, [])]));
                    }

                    continue;
                }

                blocks.AddRange(Block(node, depth + 1, top));
            }

            Flush();

            return blocks;
        }

        /// <summary>
        /// Returns the blocks of a block element.
        /// </summary>
        private IEnumerable<JsonObject> Block(MarkupNode node, int depth, bool top)
        {
            var name = node.Name;

            if (_headings.Contains(name))
            {
                return Trim([.. node.Children.SelectMany(x => Inline(x, [], false))]) is { Count: > 0 } heading ? [Node(name, heading)] : [];
            }

            if (name == "ac:layout-section")
            {
                var cells = node.Children.Where(x => x.Name == "ac:layout-cell").ToList();
                var shares = _layouts.GetValueOrDefault(node["ac:type"] ?? string.Empty);

                return Columns(cells, shares?.Length == cells.Count ? shares : [.. cells.Select(_ => 1d)], depth, top);
            }

            if (_transparent.Contains(name))
            {
                return Blocks(node.Children, depth, top);
            }

            switch (name)
            {
                case "p":
                    // a paragraph holding a block (a macro, a picture's frame) is taken apart
                    return Blocks(node.Children, depth, top);
                case "hr":
                    return [Node("hr", [])];
                case "pre":
                    return Code(node.InnerText(), Regex.Match(node["class"] ?? string.Empty, @"code-(\S+)").Groups[1].Value);
                case "blockquote":
                    return Blocks(node.Children, depth) is { Count: > 0 } quote ? [Node("blockquote", quote)] : [];
                case "ul":
                case "ol":
                    return List(node, depth);
                case "table":
                case "tbody":
                case "thead":
                case "tfoot":
                case "tr":
                    return Table(node, depth);
                case "ac:task-list":
                    return Tasks(node, depth);
                default:
                    return Macro(node, depth, top);
            }
        }

        /// <summary>
        /// Returns columns as a row of regions. Where the document has no rows - within another
        /// column, a list, a table - and past the most regions of a row, the columns are put below
        /// each other and the report says so.
        /// </summary>
        /// <param name="columns">The columns.</param>
        /// <param name="shares">The shares of the width, one per column, in any unit.</param>
        /// <param name="depth">The number of elements around them.</param>
        /// <param name="top">Whether the columns stand on the level of the document.</param>
        private IEnumerable<JsonObject> Columns(IReadOnlyList<MarkupNode> columns, IReadOnlyList<double> shares, int depth, bool top)
        {
            if (columns.Count == 1)
            {
                return Blocks(columns[0].Children, depth, top);
            }

            var contents = columns.Select(x => Blocks(x.Children, depth)).ToList();

            if (contents.All(x => x.Count == 0))
            {
                return [];
            }

            if (!top || columns.Count > MaxColumns)
            {
                _resolver.Changed(MarkupChange.Layout, null);

                return contents.SelectMany(x => x);
            }

            return [Node("row", contents.Select((content, index) =>
            {
                var region = Node("region", content.Count > 0 ? content : [Node("p", [])]);

                region["attrs"]["weight"] = Math.Clamp((int)Math.Round(12 * shares[index] / shares.Sum(), MidpointRounding.AwayFromZero), 1, 12);

                return region;
            }))];
        }

        /// <summary>
        /// Returns the blocks of a section: its columns as a row, and what stands beside them before
        /// or after it.
        /// </summary>
        private IEnumerable<JsonObject> Section(IReadOnlyList<MarkupNode> nodes, int depth, bool top)
        {
            var columns = nodes.Where(IsColumn).ToList();
            var first = nodes.TakeWhile(x => !IsColumn(x)).ToList();
            var rest = nodes.Skip(first.Count).Where(x => !IsColumn(x));

            return
            [
                .. Blocks(first, depth, top),
                .. Columns([.. columns.Select(x => x.Child("ac:rich-text-body") ?? x)], Shares([.. columns.Select(x => Parameter(x, "width"))]), depth, top),
                .. Blocks(rest, depth, top)
            ];
        }

        private static bool IsColumn(MarkupNode node)
        {
            return node.Name is "ac:structured-macro" or "ac:macro" && string.Equals(node["ac:name"], "column", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Reads the widths of columns, percentages or pixels, as shares. Columns without a width
        /// divide what the others leave.
        /// </summary>
        /// <param name="widths">The widths as written, <see langword="null"/> where there is none.</param>
        /// <returns>The shares, one per column, each above zero.</returns>
        private static List<double> Shares(IReadOnlyList<string> widths)
        {
            var shares = widths.Select(width =>
            {
                var match = Width().Match(width ?? string.Empty);

                return match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var size) && size > 0
                    ? match.Groups[2].Value == "%" ? size : size / PageWidth * 100
                    : (double?)null;
            }).ToList();
            var known = shares.Where(x => x.HasValue).Sum(x => x.Value);
            var open = shares.Count(x => !x.HasValue);

            // widths that leave nothing count in relation to an even column
            var remaining = open == 0 ? 0 : known < 100 ? (100 - known) / open : 100d / shares.Count;

            return [.. shares.Select(x => x ?? remaining)];
        }

        /// <summary>
        /// Returns a list. Whatever stands between the entries becomes an entry of its own.
        /// </summary>
        private IEnumerable<JsonObject> List(MarkupNode node, int depth)
        {
            var entries = node.Children
                .Select(x => Blocks(x.Name == "li" ? x.Children : [x], depth))
                .Where(x => x.Count > 0)
                .Select(x => Node("li", x))
                .ToList();

            return entries.Count > 0 ? [Node(node.Name, entries)] : [];
        }

        /// <summary>
        /// Returns a task list as a list with check marks.
        /// </summary>
        private IEnumerable<JsonObject> Tasks(MarkupNode node, int depth)
        {
            var entries = new List<JsonObject>();

            foreach (var task in node.Children.Where(x => x.Name == "ac:task"))
            {
                var mark = task.Child("ac:task-status")?.InnerText().Trim() == "complete" ? "☑ " : "☐ ";
                var content = Blocks(task.Child("ac:task-body")?.Children ?? [], depth);

                if (content.FirstOrDefault() is { } first && first["type"].ToString() == "p")
                {
                    first["children"].AsArray().Insert(0, Run(mark, []));
                }
                else
                {
                    content.Insert(0, Node("p", [Run(mark, [])]));
                }

                entries.Add(Node("li", content));
            }

            return entries.Count > 0 ? [Node("ul", entries)] : [];
        }

        /// <summary>
        /// Returns a table with all its rows in one body.
        /// </summary>
        private IEnumerable<JsonObject> Table(MarkupNode node, int depth)
        {
            var rows = new List<JsonObject>();

            foreach (var row in Rows(node))
            {
                var cells = row.Children.Where(x => x.Name is "td" or "th").Select(cell =>
                {
                    var content = Blocks(cell.Children, depth);
                    var item = Node(cell.Name, content.Count > 0 ? content : [Node("p", [])]);

                    foreach (var span in new[] { "colspan", "rowspan" })
                    {
                        if (int.TryParse(cell[span], out var size) && size is > 1 and <= 1000)
                        {
                            item["attrs"][span] = size;
                        }
                    }

                    return item;
                }).ToList();

                if (cells.Count > 0)
                {
                    rows.Add(Node("tr", cells));
                }
            }

            return rows.Count > 0 ? [Node("table", [Node("tbody", rows)])] : [];
        }

        private static IEnumerable<MarkupNode> Rows(MarkupNode node)
        {
            return node.Name == "tr"
                ? [node]
                : node.Children.Where(x => x.Name is "tr" or "thead" or "tbody" or "tfoot").SelectMany(Rows);
        }

        /// <summary>
        /// Returns the blocks of a macro.
        /// </summary>
        private IEnumerable<JsonObject> Macro(MarkupNode node, int depth, bool top)
        {
            var name = node["ac:name"]?.ToLowerInvariant() ?? string.Empty;
            var title = Parameter(node, "title");
            var body = node.Child("ac:rich-text-body");

            if (_notices.TryGetValue(name, out var tone))
            {
                var content = Blocks(body?.Children ?? [], depth);

                return [Addon("callout", new JsonObject { ["tone"] = tone, ["title"] = title ?? string.Empty }, container: true, children: content.Count > 0 ? content : [Node("p", [])])];
            }

            switch (name)
            {
                case "code":
                case "noformat":
                    return Titled(title, Code(node.Child("ac:plain-text-body")?.InnerText() ?? string.Empty, Parameter(node, "language")));
                case "toc":
                    return [Addon("toc", [])];
                case "children":
                case "pagetree":
                    return [ChildPages(node, name)];
                case "section" when body?.Children.Any(IsColumn) == true:
                    return Section(body.Children, depth, top);
                case "gallery":
                    return [Addon("ks-attachments", [])];
                case "attachments":
                    // every page lists its files anyway
                    return [];
                case "viewpdf":
                case "viewdoc":
                case "viewxls":
                case "viewppt":
                case "multimedia":
                    return Paragraph(FileParameter(node, "name"));
                case "include":
                case "excerpt-include":
                    {
                        var page = node.Children.Where(x => x.Name == "ac:parameter").SelectMany(x => Find(x, "ri:page").Concat(Find(x, "ri:blog-post"))).FirstOrDefault();
                        var target = page?["ri:content-title"] ?? Parameter(node, string.Empty);

                        if (target is null)
                        {
                            return [];
                        }

                        if (_resolver.Key(target, page?["ri:space-key"]) is not { } key)
                        {
                            _resolver.Changed(MarkupChange.Include, target);

                            return Paragraph([Run(target, Linked([], _resolver.Page(target, page?["ri:space-key"])))]);
                        }

                        if (name == "excerpt-include")
                        {
                            _resolver.Changed(MarkupChange.Excerpt, target);
                        }

                        return [Addon("ks-include", new JsonObject { ["key"] = key })];
                    }
                case "drawio":
                case "inc-drawio":
                case "gliffy":
                    {
                        // both keep a picture of the diagram beside it
                        var diagram = Parameter(node, "diagramName") ?? Parameter(node, "name");
                        var picture = diagram is null ? null : _resolver.File(diagram + ".png", null, null, true);

                        if (picture is not null)
                        {
                            return Paragraph([Image(picture, diagram, null, null)]);
                        }

                        break;
                    }
            }

            if (body is not null)
            {
                if (name is not ("expand" or "excerpt" or "section" or "column" or "div" or "span" or "details" or "ui-expand" or "auihorizontalnav" or "center"))
                {
                    _resolver.Unknown(name);
                }

                return Titled(title, Blocks(body.Children, depth, top));
            }

            var text = node.Child("ac:plain-text-body")?.InnerText();

            _resolver.Unknown(name);

            return string.IsNullOrWhiteSpace(text) ? Paragraph([Run($"[{name}]", new() { ["italic"] = null })]) : Code(text, null);
        }

        /// <summary>
        /// Returns the list of child pages. A page tree the reader could unfold shows the levels it
        /// opened with.
        /// </summary>
        private JsonObject ChildPages(MarkupNode node, string macro)
        {
            var all = string.Equals(Parameter(node, "all"), "true", StringComparison.OrdinalIgnoreCase);
            var depth = int.TryParse(Parameter(node, macro == "children" ? "depth" : "startDepth"), out var levels) && levels > 0 ? levels : 1;
            var data = new JsonObject { ["depth"] = Math.Min(all && macro == "children" ? MaxLevels : depth, MaxLevels).ToString(CultureInfo.InvariantCulture) };

            if (macro == "children" && int.TryParse(Parameter(node, "first"), out var first) && first > 0)
            {
                data["max"] = first.ToString(CultureInfo.InvariantCulture);
            }

            // the pages below another page: a tree starts at the start page unless it says otherwise
            var name = macro == "children" ? "page" : "root";
            var root = node.Children.Where(x => x.Name == "ac:parameter" && x["ac:name"] == name).SelectMany(x => Find(x, "ri:page")).FirstOrDefault()?["ri:content-title"]
                ?? Parameter(node, name)
                ?? (macro == "children" ? "@self" : "@home");

            if (root != "@self")
            {
                _resolver.Changed(MarkupChange.Tree, root);
            }

            return Addon("ks-children", data);
        }

        /// <summary>
        /// Returns the inline content of a node.
        /// </summary>
        /// <param name="node">The node.</param>
        /// <param name="marks">The marks around it.</param>
        /// <param name="verbatim">Whether white space counts.</param>
        /// <returns>The runs.</returns>
        private IEnumerable<JsonObject> Inline(MarkupNode node, Dictionary<string, JsonNode> marks, bool verbatim)
        {
            if (node.Name is null)
            {
                var value = verbatim ? node.Value : Collapse(node.Value);

                return value.Length == 0 ? [] : [Run(value, marks)];
            }

            if (_dropped.Contains(node.Name))
            {
                return [];
            }

            switch (node.Name)
            {
                case "br":
                    return [Node("br", [])];
                case "img":
                    return Picture(node, marks);
                case "ac:image":
                    return MacroPicture(node, marks);
                case "ac:link":
                    return MacroLink(node, marks);
                case "ac:emoticon":
                    return [Run(node["ac:emoji-fallback"] ?? Emoticon(node["ac:name"]), marks)];
                case "ac:structured-macro":
                case "ac:macro":
                    return InlineMacro(node, marks);
                case "ri:user":
                    return [Run("@" + _resolver.Person(node["ri:userkey"], node["ri:username"]), marks)];
                case "time":
                    return [Run(node["datetime"] ?? node.InnerText(), marks)];
            }

            var inner = new Dictionary<string, JsonNode>(marks);

            if (_marks.TryGetValue(node.Name, out var mark))
            {
                inner[mark] = null;
            }
            else if (node.Name == "a" && node["href"] is { Length: > 0 } href)
            {
                // the profile of a person has no counterpart, the name stays
                if (node["class"]?.Contains("user-hover", StringComparison.Ordinal) != true)
                {
                    inner = Linked(inner, _resolver.Link(href));
                }
            }

            if (Colour(node) is { } colour)
            {
                inner["color"] = colour;
            }

            return node.Children.SelectMany(x => Inline(x, inner, verbatim));
        }

        /// <summary>
        /// Returns a picture named by its address.
        /// </summary>
        private IEnumerable<JsonObject> Picture(MarkupNode node, Dictionary<string, JsonNode> marks)
        {
            var alt = node["alt"];

            if (node["class"]?.Contains("emoticon", StringComparison.Ordinal) == true)
            {
                return string.IsNullOrEmpty(alt) ? [] : [Run(alt, marks)];
            }

            var source = node["src"];

            if (string.IsNullOrEmpty(source) || (node["class"]?.Contains("rendericon", StringComparison.Ordinal) ?? false))
            {
                return [];
            }

            return _resolver.Picture(source) is { } address
                ? [Image(address, alt, node["width"], marks)]
                : [Run(string.IsNullOrWhiteSpace(alt) ? "[" + source.Split('?')[0].Split('/')[^1] + "]" : alt, Linked(marks, _resolver.Link(source)))];
        }

        /// <summary>
        /// Returns a picture of the storage format.
        /// </summary>
        private IEnumerable<JsonObject> MacroPicture(MarkupNode node, Dictionary<string, JsonNode> marks)
        {
            if (node.Child("ri:attachment") is { } file)
            {
                var name = file["ri:filename"] ?? string.Empty;
                var page = file.Child("ri:page") ?? file.Child("ri:blog-post");
                var address = _resolver.File(name, page?["ri:content-title"], page?["ri:space-key"], true);

                return address is null ? [Run($"[{name}]", marks)] : [Image(address, node["ac:alt"] ?? name, node["ac:width"], marks)];
            }

            var source = node.Child("ri:url")?["ri:value"];

            if (string.IsNullOrEmpty(source))
            {
                return [];
            }

            return _resolver.Picture(source) is { } picture
                ? [Image(picture, node["ac:alt"], node["ac:width"], marks)]
                : [Run(source, Linked(marks, _resolver.Link(source)))];
        }

        /// <summary>
        /// Returns a link of the storage format: to a page, a file, a person or an address.
        /// </summary>
        private IEnumerable<JsonObject> MacroLink(MarkupNode node, Dictionary<string, JsonNode> marks)
        {
            if (node.Child("ri:user") is { } person)
            {
                return Inline(person, marks, false);
            }

            string address;
            string caption;

            if (node.Child("ri:attachment") is { } file)
            {
                var page = file.Child("ri:page") ?? file.Child("ri:blog-post");

                caption = file["ri:filename"];
                address = _resolver.File(caption, page?["ri:content-title"], page?["ri:space-key"], false);
            }
            else if ((node.Child("ri:page") ?? node.Child("ri:blog-post")) is { } page)
            {
                caption = page["ri:content-title"];
                address = string.IsNullOrEmpty(caption) ? null : _resolver.Page(caption, page["ri:space-key"]);
            }
            else if (node.Child("ri:url") is { } url)
            {
                caption = url["ri:value"];
                address = _resolver.Link(caption);
            }
            else
            {
                caption = node["ac:anchor"] ?? node.Child("ri:space")?["ri:space-key"];
                address = null;
            }

            var linked = Linked(marks, address);
            var body = node.Child("ac:link-body");
            var text = node.Child("ac:plain-text-link-body")?.InnerText();
            var content = body?.Children.SelectMany(x => Inline(x, linked, false)).ToList();

            return content is { Count: > 0 }
                ? content
                : (string.IsNullOrWhiteSpace(text) ? caption : text) is { Length: > 0 } words ? [Run(words, linked)] : [];
        }

        /// <summary>
        /// Returns a macro standing in a line of text.
        /// </summary>
        private IEnumerable<JsonObject> InlineMacro(MarkupNode node, Dictionary<string, JsonNode> marks)
        {
            var name = node["ac:name"]?.ToLowerInvariant() ?? string.Empty;

            switch (name)
            {
                case "status":
                    return
                    [
                        Addon("status", new JsonObject
                        {
                            ["text"] = Parameter(node, "title") ?? string.Empty,
                            ["tone"] = _tones.GetValueOrDefault(Parameter(node, "colour") ?? Parameter(node, "color") ?? string.Empty, "secondary")
                        }, inline: true)
                    ];
                case "jira":
                case "jiraissues":
                    if (Parameter(node, "key") is { } key)
                    {
                        return [Run(key, Linked(marks, _resolver.Issue(key)))];
                    }

                    _resolver.Unknown(name);

                    return [Run($"[{name}: {Parameter(node, "jqlQuery") ?? Parameter(node, "url")}]", new() { ["italic"] = null })];
                case "anchor":
                case "emoticon":
                    return [];
                case "view-file":
                    return FileParameter(node, "name");
                case "profile":
                    return node.Children.SelectMany(x => Find(x, "ri:user")).Take(1).SelectMany(x => Inline(x, marks, false));
                case "color":
                    return node.Child("ac:rich-text-body")?.Children.SelectMany(x => Inline(x, marks, false)) ?? [];
            }

            // a block macro in a place that takes text only
            return (node.Child("ac:rich-text-body") ?? node.Child("ac:plain-text-body")) is { } body
                ? [Run(Collapse(body.InnerText()), marks)]
                : [];
        }

        /// <summary>
        /// Returns the link to a file a macro names in a parameter.
        /// </summary>
        private IEnumerable<JsonObject> FileParameter(MarkupNode node, string parameter)
        {
            var file = node.Children.Where(x => x.Name == "ac:parameter" && x["ac:name"] == parameter).SelectMany(x => Find(x, "ri:attachment")).FirstOrDefault();
            var name = file?["ri:filename"] ?? Parameter(node, parameter);

            return string.IsNullOrEmpty(name) ? [] : [Run(name, Linked([], _resolver.File(name, null, null, false)))];
        }

        /// <summary>
        /// Checks whether a node stands on lines of its own.
        /// </summary>
        private static bool IsBlock(MarkupNode node)
        {
            return node.Name switch
            {
                null => false,
                "p" or "hr" or "pre" or "blockquote" or "ul" or "ol" or "table" or "thead" or "tbody" or "tfoot" or "tr" or "ac:task-list" => true,
                "ac:structured-macro" or "ac:macro" => !_inlineMacros.Contains(node["ac:name"]?.ToLowerInvariant() ?? string.Empty),
                _ => _headings.Contains(node.Name) || _transparent.Contains(node.Name)
            };
        }

        private static IEnumerable<MarkupNode> Find(MarkupNode node, string name)
        {
            return node.Name == name ? [node] : node.Children.SelectMany(x => Find(x, name));
        }

        private static string Parameter(MarkupNode node, string name)
        {
            var value = node.Children.FirstOrDefault(x => x.Name == "ac:parameter" && string.Equals(x["ac:name"] ?? string.Empty, name, StringComparison.OrdinalIgnoreCase))?.InnerText().Trim();

            return string.IsNullOrEmpty(value) ? null : value;
        }

        private static IEnumerable<JsonObject> Titled(string title, IEnumerable<JsonObject> blocks)
        {
            return string.IsNullOrEmpty(title) ? blocks : [Node("p", [Run(title, new() { ["bold"] = null })]), .. blocks];
        }

        private static IEnumerable<JsonObject> Paragraph(IEnumerable<JsonObject> content)
        {
            var list = content.ToList();

            return list.Count > 0 ? [Node("p", list)] : [];
        }

        private static IEnumerable<JsonObject> Code(string text, string language)
        {
            var code = (text ?? string.Empty).ReplaceLineEndings("\n").Trim('\n');

            return code.Length == 0
                ? []
                : [Addon("code", new JsonObject { ["language"] = _languages.GetValueOrDefault(language ?? string.Empty, string.Empty), ["lineNumbers"] = "true" }, container: true, children: [Node("pre", [Run(code, [])])])];
        }

        /// <summary>
        /// Returns the runs of a line without the white space and line breaks at its ends. The
        /// reading view keeps every space, so a run also gives up a space the one before it
        /// already ended with.
        /// </summary>
        private static List<JsonObject> Trim(List<JsonObject> line)
        {
            var result = new List<JsonObject>();
            var spaced = true;

            foreach (var run in line)
            {
                var type = run["type"].ToString();

                if (type == "text")
                {
                    var text = run["text"].ToString();

                    text = spaced ? text.TrimStart(' ') : text;

                    if (text.Length == 0)
                    {
                        continue;
                    }

                    run["text"] = text;
                    spaced = text[^1] == ' ';
                }
                else
                {
                    if (type == "br" && result.Count == 0)
                    {
                        continue;
                    }

                    spaced = type == "br";
                }

                result.Add(run);
            }

            while (result.Count > 0)
            {
                var last = result[^1];
                var type = last["type"].ToString();
                var text = type == "text" ? last["text"].ToString().TrimEnd(' ', '\u00A0') : null;

                if (type == "br" || text == string.Empty)
                {
                    result.RemoveAt(result.Count - 1);

                    continue;
                }

                if (text is not null)
                {
                    last["text"] = text;
                }

                break;
            }

            return result;
        }

        private static string Collapse(string text)
        {
            return Spaces().Replace(text ?? string.Empty, " ");
        }

        private static string Colour(MarkupNode node)
        {
            var value = node.Name == "font" ? node["color"] : node.Name == "span" ? ColourStyle().Match(node["style"] ?? string.Empty).Groups[1].Value.Trim() : null;

            return string.IsNullOrEmpty(value) || !ColourValue().IsMatch(value) ? null : value;
        }

        private static string Emoticon(string name)
        {
            return name switch
            {
                "smile" => "🙂",
                "sad" => "🙁",
                "cheeky" => "😛",
                "laugh" => "😀",
                "wink" => "😉",
                "thumbs-up" => "👍",
                "thumbs-down" => "👎",
                "information" => "ℹ️",
                "tick" => "✅",
                "cross" => "❌",
                "warning" => "⚠️",
                "plus" => "➕",
                "minus" => "➖",
                "question" => "❓",
                "light-on" or "light-off" => "💡",
                "heart" => "❤️",
                "broken-heart" => "💔",
                _ when name?.EndsWith("star", StringComparison.Ordinal) == true => "⭐",
                _ => string.Empty
            };
        }

        private static Dictionary<string, JsonNode> Linked(Dictionary<string, JsonNode> marks, string address)
        {
            return string.IsNullOrEmpty(address)
                ? marks
                : new Dictionary<string, JsonNode>(marks) { ["link"] = new JsonObject { ["href"] = address.Trim().Replace(" ", "%20") } };
        }

        private static JsonObject Image(string address, string alt, string width, Dictionary<string, JsonNode> marks)
        {
            var attributes = new JsonObject { ["src"] = address, ["alt"] = alt ?? string.Empty, ["align"] = "inline" };

            if (int.TryParse(width, out var pixels) && pixels is > 0 and <= 10000)
            {
                attributes["width"] = pixels.ToString();
            }

            if (marks?.GetValueOrDefault("link") is { } link)
            {
                attributes["link"] = link.DeepClone();
            }

            return new JsonObject { ["type"] = "image", ["attrs"] = attributes };
        }

        /// <summary>
        /// Returns a run of text. A mark without a value is switched on.
        /// </summary>
        private static JsonObject Run(string text, Dictionary<string, JsonNode> marks)
        {
            return new JsonObject
            {
                ["type"] = "text",
                ["text"] = text,
                ["marks"] = new JsonObject(marks.Select(x => KeyValuePair.Create(x.Key, x.Value?.DeepClone() ?? JsonValue.Create(true))))
            };
        }

        private static JsonObject Node(string type, IEnumerable<JsonObject> children)
        {
            return new JsonObject { ["type"] = type, ["attrs"] = new JsonObject(), ["children"] = new JsonArray([.. children]) };
        }

        private static JsonObject Addon(string name, JsonObject data, bool inline = false, bool container = false, IEnumerable<JsonObject> children = null)
        {
            return new JsonObject
            {
                ["type"] = "addon",
                ["attrs"] = new JsonObject { ["name"] = name, ["data"] = data, ["inline"] = inline, ["container"] = container },
                ["children"] = new JsonArray([.. children ?? []])
            };
        }

        private static string Serialize(IEnumerable<JsonObject> blocks)
        {
            return new JsonObject
            {
                ["version"] = 1,
                ["doc"] = new JsonObject { ["type"] = "doc", ["children"] = new JsonArray([.. blocks]) }
            }.ToJsonString(_options);
        }

        [GeneratedRegex(@"^\s*(\d+(?:\.\d+)?)\s*(%|px)?\s*$", RegexOptions.IgnoreCase)]
        private static partial Regex Width();

        [GeneratedRegex(@"[ \t\r\n]+")]
        private static partial Regex Spaces();

        [GeneratedRegex(@"(?:^|;)\s*color\s*:\s*([^;]+)", RegexOptions.IgnoreCase)]
        private static partial Regex ColourStyle();

        [GeneratedRegex(@"^(?:#[\da-f]{3,8}|[a-z]{1,24}|(?:rgb|rgba)\([\d\s.,%]+\))$", RegexOptions.IgnoreCase)]
        private static partial Regex ColourValue();
    }
}
