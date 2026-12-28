using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;

namespace KleeneStar.Import.Atlas.WebMarkup
{
    /// <summary>
    /// A node of parsed markup: an element with a name, or a text without one.
    /// </summary>
    internal sealed class MarkupNode
    {
        /// <summary>The elements that never have content.</summary>
        private static readonly HashSet<string> _void = ["br", "hr", "img", "col", "input", "meta", "link", "wbr", "area", "base", "embed", "source"];

        /// <summary>The elements whose content is no markup.</summary>
        private static readonly HashSet<string> _raw = ["script", "style"];

        /// <summary>Which open elements a start tag ends, for markup that leaves end tags out.</summary>
        private static readonly Dictionary<string, (string[] Ends, string[] Within)> _implied = new()
        {
            ["li"] = (["li"], ["ul", "ol"]),
            ["tr"] = (["tr"], ["table", "thead", "tbody", "tfoot"]),
            ["td"] = (["td", "th"], ["tr"]),
            ["th"] = (["td", "th"], ["tr"])
        };

        /// <summary>Beyond this depth elements are no longer nested.</summary>
        private const int MaxDepth = 200;

        /// <summary>
        /// Gets the name in lower case, with its prefix (<c>ac:link</c>); <see langword="null"/> for a text.
        /// </summary>
        public string Name { get; private init; }

        /// <summary>
        /// Gets the text of a text node.
        /// </summary>
        public string Value { get; private init; }

        /// <summary>
        /// Gets the attributes.
        /// </summary>
        public Dictionary<string, string> Attributes { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Gets the content.
        /// </summary>
        public List<MarkupNode> Children { get; } = [];

        /// <summary>
        /// Returns an attribute.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns>The value, or <see langword="null"/>.</returns>
        public string this[string name] => Attributes.GetValueOrDefault(name);

        /// <summary>
        /// Creates an element.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="children">What stands in it.</param>
        /// <returns>The element.</returns>
        public static MarkupNode Element(string name, params IEnumerable<MarkupNode> children)
        {
            var node = new MarkupNode { Name = name };

            node.Children.AddRange(children);

            return node;
        }

        /// <summary>
        /// Creates a text.
        /// </summary>
        /// <param name="value">The text.</param>
        /// <returns>The node.</returns>
        public static MarkupNode Text(string value)
        {
            return new MarkupNode { Value = value };
        }

        /// <summary>
        /// Sets an attribute.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <param name="value">The value.</param>
        /// <returns>The node itself.</returns>
        public MarkupNode With(string name, string value)
        {
            Attributes[name] = value;

            return this;
        }

        /// <summary>
        /// Returns the first child of a name.
        /// </summary>
        /// <param name="name">The name.</param>
        /// <returns>The child, or <see langword="null"/>.</returns>
        public MarkupNode Child(string name)
        {
            return Children.FirstOrDefault(x => x.Name == name);
        }

        /// <summary>
        /// Returns the text of the node and everything in it.
        /// </summary>
        /// <returns>The text.</returns>
        public string InnerText()
        {
            if (Name is null)
            {
                return Value;
            }

            return Name == "br" ? "\n" : string.Concat(Children.Select(x => x.InnerText()));
        }

        /// <summary>
        /// Parses HTML or the storage format of Confluence. Nothing is refused: what is no tag is
        /// text, an end tag without a start is left out.
        /// </summary>
        /// <param name="markup">The markup. May be null.</param>
        /// <returns>The nodes of the top level.</returns>
        public static List<MarkupNode> Parse(string markup)
        {
            var root = new MarkupNode { Name = "#root" };
            var open = new List<MarkupNode> { root };
            var text = new StringBuilder();
            var source = markup ?? string.Empty;
            var position = 0;

            void Flush()
            {
                if (text.Length > 0)
                {
                    open[^1].Children.Add(new MarkupNode { Value = WebUtility.HtmlDecode(text.ToString()) });
                    text.Clear();
                }
            }

            // moves behind an end mark, to the end of the text when there is none
            int Behind(string mark, int from)
            {
                var index = source.IndexOf(mark, from, StringComparison.OrdinalIgnoreCase);

                return index < 0 ? source.Length : index + mark.Length;
            }

            while (position < source.Length)
            {
                if (source[position] != '<')
                {
                    var next = source.IndexOf('<', position);

                    next = next < 0 ? source.Length : next;
                    text.Append(source, position, next - position);
                    position = next;

                    continue;
                }

                if (string.CompareOrdinal(source, position, "<!--", 0, 4) == 0)
                {
                    position = Behind("-->", position + 4);
                }
                else if (string.CompareOrdinal(source, position, "<![CDATA[", 0, 9) == 0)
                {
                    var end = source.IndexOf("]]>", position, StringComparison.Ordinal);

                    end = end < 0 ? source.Length : end;
                    Flush();
                    open[^1].Children.Add(new MarkupNode { Value = source[(position + 9)..end] });
                    position = Math.Min(source.Length, end + 3);
                }
                else if (position + 1 < source.Length && source[position + 1] is '!' or '?')
                {
                    position = Behind(">", position);
                }
                else if (position + 2 < source.Length && source[position + 1] == '/' && char.IsLetter(source[position + 2]))
                {
                    var end = Behind(">", position);
                    var name = source[(position + 2)..end].TrimEnd('>').Trim().ToLowerInvariant();
                    var index = open.FindLastIndex(x => x.Name == name);

                    Flush();

                    if (index > 0)
                    {
                        open.RemoveRange(index, open.Count - index);
                    }

                    position = end;
                }
                else if (position + 1 < source.Length && char.IsLetter(source[position + 1]))
                {
                    Flush();

                    var element = ReadTag(source, ref position, out var closed);

                    if (_implied.TryGetValue(element.Name, out var rule))
                    {
                        var index = open.FindLastIndex(x => rule.Ends.Contains(x.Name) || rule.Within.Contains(x.Name));

                        if (index > 0 && rule.Ends.Contains(open[index].Name))
                        {
                            open.RemoveRange(index, open.Count - index);
                        }
                    }

                    open[^1].Children.Add(element);

                    if (closed || _void.Contains(element.Name))
                    {
                        continue;
                    }

                    if (_raw.Contains(element.Name))
                    {
                        position = Behind($"</{element.Name}>", position);
                    }
                    else if (open.Count < MaxDepth)
                    {
                        open.Add(element);
                    }
                }
                else
                {
                    // a lonely angle bracket is text
                    text.Append('<');
                    position++;
                }
            }

            Flush();

            return root.Children;
        }

        /// <summary>
        /// Reads a start tag with its attributes.
        /// </summary>
        private static MarkupNode ReadTag(string source, ref int position, out bool closed)
        {
            var start = ++position;

            while (position < source.Length && !char.IsWhiteSpace(source[position]) && source[position] is not ('>' or '/'))
            {
                position++;
            }

            var element = new MarkupNode { Name = source[start..position].ToLowerInvariant() };

            closed = false;

            while (position < source.Length && source[position] != '>')
            {
                if (char.IsWhiteSpace(source[position]) || source[position] == '/')
                {
                    closed = source[position] == '/' || closed;
                    position++;

                    continue;
                }

                closed = false;
                start = position;

                while (position < source.Length && !char.IsWhiteSpace(source[position]) && source[position] is not ('=' or '>' or '/'))
                {
                    position++;
                }

                var name = source[start..position];
                var value = string.Empty;

                while (position < source.Length && char.IsWhiteSpace(source[position]))
                {
                    position++;
                }

                if (position < source.Length && source[position] == '=')
                {
                    position++;

                    while (position < source.Length && char.IsWhiteSpace(source[position]))
                    {
                        position++;
                    }

                    if (position < source.Length && source[position] is '"' or '\'')
                    {
                        var end = source.IndexOf(source[position], position + 1);

                        end = end < 0 ? source.Length : end;
                        value = source[(position + 1)..end];
                        position = Math.Min(source.Length, end + 1);
                    }
                    else
                    {
                        start = position;

                        while (position < source.Length && !char.IsWhiteSpace(source[position]) && source[position] != '>')
                        {
                            position++;
                        }

                        value = source[start..position];
                    }
                }

                if (name.Length > 0)
                {
                    element.Attributes[name] = WebUtility.HtmlDecode(value);
                }
                else
                {
                    position++;
                }
            }

            position = Math.Min(source.Length, position + 1);

            return element;
        }
    }
}
