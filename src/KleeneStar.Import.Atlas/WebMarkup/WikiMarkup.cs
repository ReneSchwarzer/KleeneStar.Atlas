using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace KleeneStar.Import.Atlas.WebMarkup
{
    /// <summary>
    /// Reads the wiki markup Jira stores its texts in. A running Jira renders it to HTML; a backup
    /// holds the markup itself. The result has the elements of the storage format, so everything
    /// behind it - files, people, issues, macros - is the same for both.
    /// </summary>
    /// <remarks>
    /// Nothing is refused: a mark without its counterpart, an unknown macro and brackets that are
    /// no link stay the text they are.
    /// </remarks>
    internal sealed partial class WikiMarkup
    {
        /// <summary>The characters that stand for a macro taken out of the text, by its number.</summary>
        private const char Open = '\uE000', Close = '\uE001';

        private static readonly Dictionary<char, string> _marks = new() { ['*'] = "strong", ['_'] = "em", ['-'] = "del", ['+'] = "u", ['^'] = "sup", ['~'] = "sub" };

        private static readonly (string Text, string Symbol)[] _emoticons =
        [
            ("(/)", "✅"), ("(x)", "❌"), ("(!)", "⚠️"), ("(?)", "❓"), ("(i)", "ℹ️"), ("(y)", "👍"), ("(n)", "👎"), ("(on)", "💡"), ("(off)", "💡"), ("(+)", "➕"), ("(-)", "➖"),
            ("(*)", "⭐"), ("(*r)", "⭐"), ("(*g)", "⭐"), ("(*b)", "⭐"), ("(*y)", "⭐"), (":)", "🙂"), (":-)", "🙂"), (":(", "🙁"), (":-(", "🙁"), (";)", "😉"), (";-)", "😉"), (":D", "😀"),
            (":P", "😛")
        ];

        private readonly Func<string, string> _person;
        private readonly Func<string, bool> _project;
        private readonly List<MarkupNode> _stash = [];

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="person">Returns the name to show for a user name or key, or null.</param>
        /// <param name="project">Checks whether a project has a key, which makes a number behind it
        /// an issue.</param>
        public WikiMarkup(Func<string, string> person = null, Func<string, bool> project = null)
        {
            _person = person ?? (x => x);
            _project = project ?? (_ => false);
        }

        /// <summary>
        /// Parses a text.
        /// </summary>
        /// <param name="text">The markup. May be null.</param>
        /// <returns>The nodes of the top level.</returns>
        public List<MarkupNode> Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return [];
            }

            _stash.Clear();

            return Blocks(TakeMacros(text.ReplaceLineEndings("\n").Replace(Open, ' ').Replace(Close, ' ')));
        }

        /// <summary>
        /// Takes the macros with a body out of a text and leaves a number each. Code goes first:
        /// whatever stands in it is no markup.
        /// </summary>
        private string TakeMacros(string text)
        {
            text = Verbatim().Replace(text, x => Stash(Macro
            (
                x.Groups[1].Value,
                x.Groups[2].Value,
                MarkupNode.Element("ac:plain-text-body", MarkupNode.Text(x.Groups[3].Value))
            )));

            // the innermost first, so a macro in another one is taken with it
            for (var depth = 0; depth < 8; depth++)
            {
                var before = text;

                text = Framed().Replace(text, x =>
                {
                    var body = Blocks(x.Groups[3].Value);

                    return Stash(x.Groups[1].Value == "quote"
                        ? MarkupNode.Element("blockquote", body)
                        : Macro(x.Groups[1].Value, x.Groups[2].Value, MarkupNode.Element("ac:rich-text-body", body)));
                });

                if (text == before)
                {
                    break;
                }
            }

            return text;
        }

        private string Stash(MarkupNode node)
        {
            _stash.Add(node);

            return $"{Open}{_stash.Count - 1}{Close}";
        }

        /// <summary>
        /// Creates a macro of the storage format with its parameters, <c>java|title=x</c>.
        /// </summary>
        private static MarkupNode Macro(string name, string parameters, MarkupNode body)
        {
            var macro = MarkupNode.Element("ac:structured-macro").With("ac:name", name);

            foreach (var parameter in parameters.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var split = parameter.IndexOf('=');
                var key = split < 0 ? "language" : parameter[..split].Trim();

                macro.Children.Add(MarkupNode.Element("ac:parameter", MarkupNode.Text(parameter[(split + 1)..].Trim())).With("ac:name", key));
            }

            macro.Children.Add(body);

            return macro;
        }

        /// <summary>
        /// Reads lines as headings, lists, tables, quotes and paragraphs.
        /// </summary>
        private List<MarkupNode> Blocks(string text)
        {
            var result = new List<MarkupNode>();
            var lines = text.Split('\n');
            var paragraph = new List<string>();

            void Flush()
            {
                if (paragraph.Count > 0)
                {
                    result.Add(MarkupNode.Element("p", Inline(string.Join('\n', paragraph))));
                    paragraph.Clear();
                }
            }

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                if (string.IsNullOrWhiteSpace(line))
                {
                    Flush();
                }
                else if (Heading().Match(line) is { Success: true } heading)
                {
                    Flush();
                    result.Add(MarkupNode.Element("h" + heading.Groups[1].Value, Inline(heading.Groups[2].Value)));
                }
                else if (Quote().Match(line) is { Success: true } quote)
                {
                    Flush();
                    result.Add(MarkupNode.Element("blockquote", MarkupNode.Element("p", Inline(quote.Groups[1].Value))));
                }
                else if (Rule().IsMatch(line))
                {
                    Flush();
                    result.Add(MarkupNode.Element("hr"));
                }
                else if (Entry().IsMatch(line))
                {
                    Flush();
                    result.AddRange(List(lines, ref i));
                }
                else if (line.TrimStart().StartsWith('|') && line.Trim().Length > 1)
                {
                    Flush();
                    result.Add(Table(lines, ref i));
                }
                else
                {
                    paragraph.Add(line);
                }
            }

            Flush();

            return result;
        }

        /// <summary>
        /// Checks whether a line starts something of its own.
        /// </summary>
        private static bool IsStart(string line)
        {
            return string.IsNullOrWhiteSpace(line) || Heading().IsMatch(line) || Quote().IsMatch(line) || Rule().IsMatch(line) || Entry().IsMatch(line) || line.TrimStart().StartsWith('|');
        }

        /// <summary>
        /// Reads the lines of a list. The marks before an entry tell the kind of every list around
        /// it: <c>#*</c> is a point within a numbered entry.
        /// </summary>
        private List<MarkupNode> List(string[] lines, ref int index)
        {
            var result = new List<MarkupNode>();
            var open = new List<(char Mark, MarkupNode List)>();

            for (; index < lines.Length && Entry().Match(lines[index]) is { Success: true } entry; index++)
            {
                var marks = entry.Groups[1].Value;
                var text = entry.Groups[2].Value;

                // a line that starts nothing goes on with the entry
                while (index + 1 < lines.Length && !IsStart(lines[index + 1]))
                {
                    text += "\n" + lines[++index];
                }

                var common = 0;

                while (common < open.Count && common < marks.Length && Kind(open[common].Mark) == Kind(marks[common]))
                {
                    common++;
                }

                open.RemoveRange(common, open.Count - common);

                while (open.Count < marks.Length)
                {
                    var list = MarkupNode.Element(Kind(marks[open.Count]));

                    if (open.Count == 0)
                    {
                        result.Add(list);
                    }
                    else
                    {
                        var around = open[^1].List;

                        // a list may begin with its second level
                        if (around.Children.Count == 0)
                        {
                            around.Children.Add(MarkupNode.Element("li"));
                        }

                        around.Children[^1].Children.Add(list);
                    }

                    open.Add((marks[open.Count], list));
                }

                open[^1].List.Children.Add(MarkupNode.Element("li", Inline(text)));
            }

            index--;

            return result;

            static string Kind(char mark) => mark == '#' ? "ol" : "ul";
        }

        /// <summary>
        /// Reads the lines of a table. A row goes on over the lines until one ends it.
        /// </summary>
        private MarkupNode Table(string[] lines, ref int index)
        {
            var table = MarkupNode.Element("table");

            for (; index < lines.Length && lines[index].TrimStart().StartsWith('|'); index++)
            {
                var row = lines[index].Trim();

                while (!row.EndsWith('|') && index + 1 < lines.Length && !string.IsNullOrWhiteSpace(lines[index + 1]) && !lines[index + 1].TrimStart().StartsWith('|'))
                {
                    row += "\n" + lines[++index].TrimEnd();
                }

                table.Children.Add(MarkupNode.Element("tr", Cells(row)));
            }

            index--;

            return table;
        }

        private List<MarkupNode> Cells(string row)
        {
            var cells = new List<MarkupNode>();
            var text = new StringBuilder();
            var name = string.Empty;

            for (var i = 0; i <= row.Length; i++)
            {
                if (i == row.Length || row[i] == '|')
                {
                    // the bar at the end of a row opens no further cell
                    if (name.Length > 0 && (i < row.Length || text.ToString().Trim().Length > 0))
                    {
                        cells.Add(MarkupNode.Element(name, Blocks(text.ToString().Trim())));
                    }

                    text.Clear();
                    name = i + 1 < row.Length && row[i + 1] == '|' ? "th" : "td";
                    i += name == "th" && i < row.Length ? 1 : 0;

                    continue;
                }

                // the bars of a link, a picture or a color separate no cells
                var length = row[i] switch
                {
                    '\\' => Math.Min(2, row.Length - i),
                    '[' => Link().Match(row, i) is { Success: true } link && link.Index == i ? link.Length : 1,
                    '!' => Picture().Match(row, i) is { Success: true } picture && picture.Index == i ? picture.Length : 1,
                    _ => 1
                };

                text.Append(row, i, length);
                i += length - 1;
            }

            return cells;
        }

        /// <summary>
        /// Reads the marks, links and pictures of a text.
        /// </summary>
        /// <param name="text">The text.</param>
        /// <param name="linked">Whether it stands in a link, where no other begins.</param>
        /// <returns>The nodes.</returns>
        private List<MarkupNode> Inline(string text, bool linked = false)
        {
            var result = new List<MarkupNode>();
            var plain = new StringBuilder();

            void Add(MarkupNode node)
            {
                if (plain.Length > 0)
                {
                    result.Add(MarkupNode.Text(Decode(plain.ToString())));
                    plain.Clear();
                }

                if (node is not null)
                {
                    result.Add(node);
                }
            }

            for (var i = 0; i < text.Length; i++)
            {
                if (Read(text, ref i, linked) is { } nodes)
                {
                    foreach (var node in nodes)
                    {
                        Add(node);
                    }

                    // the position is behind what was read
                    i--;

                    continue;
                }

                if (text[i] == '\\' && i + 1 < text.Length && "\\*_-+^~{}[]!|?#(".Contains(text[i + 1]))
                {
                    i++;
                }

                plain.Append(text[i]);
            }

            Add(null);

            return result;
        }

        /// <summary>
        /// Reads what begins at a position, unless it is a plain character.
        /// </summary>
        /// <returns>The nodes, with the position behind them, or <see langword="null"/>.</returns>
        private IEnumerable<MarkupNode> Read(string text, ref int position, bool linked)
        {
            var at = position;
            var start = at == 0 || !char.IsLetterOrDigit(text[at - 1]);

            switch (text[at])
            {
                case '\n':
                    position++;

                    return [MarkupNode.Element("br")];
                case Open:
                    var end = text.IndexOf(Close, at);

                    position = end + 1;

                    return [_stash[int.Parse(text[(at + 1)..end])]];
                case '\\' when at + 1 < text.Length && text[at + 1] == '\\':
                    // two backslashes break the line, unless they lead to a server
                    if ((at == 0 || char.IsWhiteSpace(text[at - 1])) && at + 2 < text.Length && char.IsLetterOrDigit(text[at + 2]))
                    {
                        position += 2;

                        return [MarkupNode.Text(@"\\")];
                    }

                    position += 2;

                    return [MarkupNode.Element("br")];
                case '{':
                    return Brace(text, ref position, linked);
                case '[' when !linked && Link().Match(text, at) is { Success: true } link && link.Index == at && LinkOf(link.Groups[1].Value) is { } node:
                    position += link.Length;

                    return [node];
                case '!' when Picture().Match(text, at) is { Success: true } picture && picture.Index == at:
                    position += picture.Length;

                    return [PictureOf(picture.Groups[1].Value, picture.Groups[2].Value)];
                case 'h' when start && !linked && Address().Match(text, at) is { Success: true } address && address.Index == at:
                    var url = address.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', '*', '_', '\'', '"');

                    position += url.Length;

                    return [MarkupNode.Element("a", MarkupNode.Text(url)).With("href", url)];
                case '?' when Between(text, at, "??", start, true) is { } cited:
                    position = cited + 2;

                    return [MarkupNode.Element("cite", Inline(text[(at + 2)..cited], linked))];
                case '-' when Dash().Match(text, at) is { Success: true } dash && dash.Index == at && (at == 0 || char.IsWhiteSpace(text[at - 1])):
                    position += dash.Length;

                    return [MarkupNode.Text(dash.Length == 3 ? "—" : "–")];
            }

            if (_marks.TryGetValue(text[at], out var name) && Between(text, at, text[at].ToString(), start, text[at] is not ('^' or '~')) is { } close)
            {
                position = close + 1;

                return [MarkupNode.Element(name, Inline(text[(at + 1)..close], linked))];
            }

            if (start && char.IsAsciiLetterUpper(text[at]) && Issue().Match(text, at) is { Success: true } issue && issue.Index == at && _project(issue.Groups[1].Value))
            {
                position += issue.Length;

                return [Macro("jira", "key=" + issue.Value, MarkupNode.Text(string.Empty))];
            }

            if (start && text[at] is ('(' or ':' or ';'))
            {
                foreach (var (sign, symbol) in _emoticons)
                {
                    if (string.CompareOrdinal(text, at, sign, 0, sign.Length) == 0 && (at + sign.Length == text.Length || !char.IsLetterOrDigit(text[at + sign.Length])))
                    {
                        position += sign.Length;

                        return [MarkupNode.Text(symbol)];
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// Reads what begins with a brace: a fixed-width text, a color, a mark within a word or an
        /// anchor.
        /// </summary>
        private IEnumerable<MarkupNode> Brace(string text, ref int position, bool linked)
        {
            var at = position;

            if (Fixed().Match(text, at) is { Success: true } code && code.Index == at)
            {
                position += code.Length;

                return [MarkupNode.Element("code", Inline(code.Groups[1].Value, true))];
            }

            if (Colored().Match(text, at) is { Success: true } color && color.Index == at)
            {
                position += color.Length;

                return [MarkupNode.Element("span", Inline(color.Groups[2].Value, linked)).With("style", "color: " + color.Groups[1].Value.Trim())];
            }

            if (Embraced().Match(text, at) is { Success: true } mark && mark.Index == at)
            {
                position += mark.Length;

                return [MarkupNode.Element(_marks[mark.Groups[1].Value[0]], Inline(mark.Groups[2].Value, linked))];
            }

            if (Silent().Match(text, at) is { Success: true } silent && silent.Index == at)
            {
                position += silent.Length;

                return [];
            }

            return null;
        }

        /// <summary>
        /// Finds the end of a mark. It has to enclose words on one line: <c>snake_case_name</c>
        /// and <c>2 * 3 * 4</c> are none.
        /// </summary>
        /// <returns>The position of the closing mark, or <see langword="null"/>.</returns>
        private static int? Between(string text, int start, string mark, bool free, bool words)
        {
            var first = start + mark.Length;

            if (first >= text.Length || char.IsWhiteSpace(text[first]) || string.CompareOrdinal(text, first, mark, 0, mark.Length) == 0 || (words && !free))
            {
                return null;
            }

            for (var i = first + 1; i + mark.Length <= text.Length && text[i - 1] != '\n'; i++)
            {
                if (string.CompareOrdinal(text, i, mark, 0, mark.Length) == 0 && !char.IsWhiteSpace(text[i - 1]) && text[i - 1] != '\\'
                    && (!words || i + mark.Length == text.Length || !char.IsLetterOrDigit(text[i + mark.Length])))
                {
                    return text.IndexOf('\n', first, i - first) < 0 ? i : null;
                }
            }

            return null;
        }

        /// <summary>
        /// Reads what stands in brackets: <c>text|address</c>, a file, a person, an issue.
        /// </summary>
        /// <returns>The link, or <see langword="null"/> when the brackets are just brackets.</returns>
        private MarkupNode LinkOf(string content)
        {
            var parts = content.Split('|');
            var target = (parts.Length > 1 ? parts[1] : parts[0]).Trim();
            var caption = parts.Length > 1 && parts[0].Trim().Length > 0 ? Inline(parts[0].Trim(), true) : null;

            if (target.Length < 2)
            {
                return null;
            }

            if (target[0] == '^')
            {
                var link = MarkupNode.Element("ac:link", MarkupNode.Element("ri:attachment").With("ri:filename", target[1..]));

                if (caption is not null)
                {
                    link.Children.Add(MarkupNode.Element("ac:link-body", caption));
                }

                return link;
            }

            if (target[0] == '~')
            {
                return MarkupNode.Element("ac:link", MarkupNode.Element("ri:user").With("ri:username", _person(target[1..]) ?? target[1..]));
            }

            if (target[0] == '#')
            {
                return MarkupNode.Element("span", caption ?? [MarkupNode.Text(target[1..])]);
            }

            if (Issue().Match(target) is { Success: true } issue && issue.Length == target.Length && _project(issue.Groups[1].Value))
            {
                return Macro("jira", "key=" + target, MarkupNode.Text(string.Empty));
            }

            if (target.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
            {
                target = "http://" + target;
            }

            return Target().IsMatch(target)
                ? MarkupNode.Element("a", caption ?? [MarkupNode.Text(target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? target[7..] : target)]).With("href", target)
                : null;
        }

        /// <summary>
        /// Reads a picture: a file of the issue or an address, with its width.
        /// </summary>
        private static MarkupNode PictureOf(string source, string options)
        {
            var image = MarkupNode.Element("ac:image", source.Contains("://", StringComparison.Ordinal)
                ? MarkupNode.Element("ri:url").With("ri:value", source)
                : MarkupNode.Element("ri:attachment").With("ri:filename", source.TrimStart('^')));

            foreach (var option in options.Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var split = option.IndexOf('=');

                if (split > 0 && option[..split] is ("width" or "alt"))
                {
                    image.With("ac:" + option[..split], option[(split + 1)..].Trim('"').Replace("px", string.Empty));
                }
            }

            return image;
        }

        /// <summary>
        /// Resolves the entities of HTML, which the markup allows.
        /// </summary>
        private static string Decode(string text)
        {
            return text.Contains('&') ? WebUtility.HtmlDecode(text) : text;
        }

        [GeneratedRegex(@"(?<!\\)\{(code|noformat)(?::([^}\n]*))?\}(.*?)\{\1\}", RegexOptions.Singleline)]
        private static partial Regex Verbatim();

        [GeneratedRegex(@"(?<!\\)\{(quote|panel|info|tip|note|warning)(?::([^}\n]*))?\}((?:(?!\{(?:quote|panel|info|tip|note|warning)(?::[^}\n]*)?\}).)*)\{\1\}", RegexOptions.Singleline)]
        private static partial Regex Framed();

        [GeneratedRegex(@"^\s*h([1-6])\.\s*(.+)$")]
        private static partial Regex Heading();

        [GeneratedRegex(@"^\s*bq\.\s+(.+)$")]
        private static partial Regex Quote();

        [GeneratedRegex(@"^\s*-{4,}\s*$")]
        private static partial Regex Rule();

        [GeneratedRegex(@"^\s*([*#-]|[*#][*#-]+)\s+(\S.*)$")]
        private static partial Regex Entry();

        [GeneratedRegex(@"\G\[([^\[\]\n]+)\]")]
        private static partial Regex Link();

        [GeneratedRegex(@"\G!((?:[a-zA-Z]+://[^\s!|]+)|(?:[^\s!|\n](?:[^!|\n]*[^\s!|\n])?\.\w{2,5}))(?:\|([^!\n]*))?!")]
        private static partial Regex Picture();

        [GeneratedRegex(@"\Ghttps?://[^\s\[\]|{}<>""\uE000]+")]
        private static partial Regex Address();

        [GeneratedRegex(@"^(?:(?:https?|ftps?|file|smb|ssh|git|notes)://|mailto:|/|\\\\)\S", RegexOptions.IgnoreCase)]
        private static partial Regex Target();

        [GeneratedRegex(@"\G-{2,3}(?=\s)")]
        private static partial Regex Dash();

        [GeneratedRegex(@"\G([A-Z][A-Z0-9_]+)-\d+\b")]
        private static partial Regex Issue();

        [GeneratedRegex(@"\G\{\{(.+?)\}\}")]
        private static partial Regex Fixed();

        [GeneratedRegex(@"\G\{color:([^}\n]+)\}(.*?)\{color\}", RegexOptions.Singleline)]
        private static partial Regex Colored();

        [GeneratedRegex(@"\G\{([*_+^~-])\}(.+?)\{\1\}")]
        private static partial Regex Embraced();

        [GeneratedRegex(@"\G\{(?:color(?::[^}\n]*)?|anchor:[^}\n]*)\}")]
        private static partial Regex Silent();
    }
}
