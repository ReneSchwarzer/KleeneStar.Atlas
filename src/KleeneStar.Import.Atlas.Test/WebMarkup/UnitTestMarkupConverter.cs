using KleeneStar.Import.Atlas.WebMarkup;
using System.Text.Json;
using System.Text.Json.Nodes;
using WebExpress.WebUI.WebEditor;

namespace KleeneStar.Import.Atlas.Test.WebMarkup
{
    /// <summary>
    /// Tests how markup of Jira and Confluence is written as a stored document.
    /// </summary>
    public class UnitTestMarkupConverter
    {
        private sealed class Resolver : IMarkupResolver
        {
            public List<string> Macros { get; } = [];

            public string Link(string address) => address;

            public string Picture(string address) => address.StartsWith("/missing") ? null : address;

            public string File(string fileName, string page, string space, bool picture) => fileName == "gone.png" ? null : $"/file/{space}/{page}/{fileName}";

            public string Page(string title, string space) => $"/page/{title}";

            public string Key(string title, string space) => title == "Elsewhere" || space == "OPS" ? null : "KEY-" + title;

            public string Issue(string key) => $"/issue/{key}";

            public string Person(string key, string name) => key ?? name;

            public void Unknown(string macro) => Macros.Add(macro);

            public List<string> Changes { get; } = [];

            public void Changed(MarkupChange change, string subject) => Changes.Add($"{change}:{subject}");
        }

        private static readonly Resolver _resolver = new();

        private static JsonArray Convert(string markup, string lead = null)
        {
            var document = new MarkupConverter(_resolver).Convert(markup, lead, out var plain);

            Assert.False(plain);

            if (document.Length == 0)
            {
                return [];
            }

            Assert.True(EditorState.IsState(document), document);

            return JsonNode.Parse(document)["doc"]["children"].AsArray();
        }

        private static string Text(JsonNode node) => node["text"]?.ToString() ?? string.Concat(node["children"]?.AsArray().Select(Text) ?? []);

        [Theory]
        [InlineData("<p>a</p><p>b</p>", "p:a|p:b")]
        [InlineData("a<p>b</p>c", "p:a|p:b|p:c")]
        [InlineData("<h2>Title</h2><div>x <b>y</b>\n z</div>", "h2:Title|p:x y z")]
        [InlineData("<ul><li>a<li>b</ul>", "ul:ab")]
        [InlineData("<p>5 &lt; 6 &amp; &uuml; < 7</p>", "p:5 < 6 & ü < 7")]
        [InlineData("<p>a<script>alert(1)</script>b</p>", "p:ab")]
        [InlineData("<p></p><p> &nbsp; </p>", "")]
        [InlineData("<blockquote><p>q</p></blockquote><hr/>", "blockquote:q|hr:")]
        [InlineData("<!-- c --><p>x", "p:x")]
        [InlineData("</p></div>x", "p:x")]
        public void Blocks(string markup, string expected)
        {
            Assert.Equal(expected, string.Join("|", Convert(markup).Select(x => $"{x["type"]}:{Text(x)}")));
        }

        [Fact]
        public void MarksAndLinks()
        {
            var runs = Convert("""<p><strong>a<em>b</em></strong> <a href="https://x.example/a b">c</a> <span style="color: #ff0000">d</span></p>""")[0]["children"].AsArray();

            Assert.True(runs[0]["marks"]["bold"].GetValue<bool>());
            Assert.True(runs[1]["marks"]["italic"].GetValue<bool>());
            Assert.Equal("https://x.example/a%20b", runs.Single(x => Text(x) == "c")["marks"]["link"]["href"].ToString());
            Assert.Equal("#ff0000", runs.Single(x => Text(x) == "d")["marks"]["color"].ToString());
        }

        [Fact]
        public void Table()
        {
            var table = Convert("""<table><tbody><tr><th>h</th><th colspan="2">i</th></tr><tr><td><p>1</p><ul><li>2</li></ul></td><td/></tr></tbody></table>""")[0];
            var rows = table["children"][0]["children"].AsArray();

            Assert.Equal("table", table["type"].ToString());
            Assert.Equal(2, rows.Count);
            Assert.Equal(2, rows[0]["children"][1]["attrs"]["colspan"].GetValue<int>());
            Assert.Equal(["p", "ul"], rows[1]["children"][0]["children"].AsArray().Select(x => x["type"].ToString()));
        }

        [Fact]
        public void Macros()
        {
            var blocks = Convert("""
                <ac:structured-macro ac:name="code"><ac:parameter ac:name="language">py</ac:parameter><ac:plain-text-body><![CDATA[if a < b:
                  print("<p>")]]></ac:plain-text-body></ac:structured-macro>
                <ac:structured-macro ac:name="warning"><ac:parameter ac:name="title">T</ac:parameter><ac:rich-text-body><p>careful</p></ac:rich-text-body></ac:structured-macro>
                <ac:structured-macro ac:name="toc"/>
                <p>State <ac:structured-macro ac:name="status"><ac:parameter ac:name="colour">Green</ac:parameter><ac:parameter ac:name="title">OK</ac:parameter></ac:structured-macro></p>
                <ac:task-list><ac:task><ac:task-id>1</ac:task-id><ac:task-status>complete</ac:task-status><ac:task-body>done</ac:task-body></ac:task></ac:task-list>
                """);

            Assert.Equal(["addon", "addon", "addon", "p", "ul"], blocks.Select(x => x["type"].ToString()));
            Assert.Equal("python", blocks[0]["attrs"]["data"]["language"].ToString());
            Assert.Equal("if a < b:\n  print(\"<p>\")", Text(blocks[0]));
            Assert.Equal("danger", blocks[1]["attrs"]["data"]["tone"].ToString());
            Assert.Equal("careful", Text(blocks[1]));
            Assert.Equal("toc", blocks[2]["attrs"]["name"].ToString());
            Assert.Equal("success", blocks[3]["children"][1]["attrs"]["data"]["tone"].ToString());
            Assert.Equal("☑ done", Text(blocks[4]));
        }

        [Fact]
        public void ReferencesOfConfluence()
        {
            var runs = Convert("""
                <p><ac:link><ri:page ri:content-title="Guide" /><ac:plain-text-link-body><![CDATA[here]]></ac:plain-text-link-body></ac:link><ac:link><ri:user ri:userkey="u1" /></ac:link><ac:image ac:width="300"><ri:attachment ri:filename="a.png" /></ac:image><ac:image><ri:attachment ri:filename="gone.png" /></ac:image><ac:structured-macro ac:name="jira"><ac:parameter ac:name="key">ABC-1</ac:parameter></ac:structured-macro></p>
                """)[0]["children"].AsArray();

            Assert.Equal("/page/Guide", runs[0]["marks"]["link"]["href"].ToString());
            Assert.Equal("here", Text(runs[0]));
            Assert.Equal("@u1", Text(runs[1]));
            Assert.Equal("/file///a.png", runs[2]["attrs"]["src"].ToString());
            Assert.Equal("300", runs[2]["attrs"]["width"].ToString());
            Assert.Equal("[gone.png]", Text(runs[3]));
            Assert.Equal("/issue/ABC-1", runs[4]["marks"]["link"]["href"].ToString());
        }

        [Fact]
        public void UnknownMacroKeepsItsText()
        {
            _resolver.Macros.Clear();

            var blocks = Convert("""<ac:structured-macro ac:name="fancy"><ac:rich-text-body><p>inside</p></ac:rich-text-body></ac:structured-macro><ac:structured-macro ac:name="chart"/>""");

            Assert.Equal(["inside", "[chart]"], blocks.Select(Text));
            Assert.Equal(["fancy", "chart"], _resolver.Macros);
        }

        /// <summary>
        /// Writes blocks as a line: a region as <c>[weight:text]</c> within its row.
        /// </summary>
        private static string Layout(JsonArray blocks)
        {
            return string.Join("|", blocks.Select(x => x["type"].ToString() == "row"
                ? string.Concat(x["children"].AsArray().Select(r => $"[{r["attrs"]["weight"]}:{Text(r)}]"))
                : Text(x)));
        }

        private static string Section(params (string Width, string Text)[] columns)
        {
            var parts = columns.Select(x => $"""<ac:structured-macro ac:name="column">{(x.Width is null ? null : $"""<ac:parameter ac:name="width">{x.Width}</ac:parameter>""")}<ac:rich-text-body><p>{x.Text}</p></ac:rich-text-body></ac:structured-macro>""");

            return $"""<ac:structured-macro ac:name="section"><ac:rich-text-body>{string.Concat(parts)}</ac:rich-text-body></ac:structured-macro>""";
        }

        /// <summary>
        /// Two and three columns become regions beside each other, their widths as weights of 1 to 12.
        /// </summary>
        [Theory]
        [InlineData(",", "[6:a][6:b]")]
        [InlineData("30%,70%", "[4:a][8:b]")]
        [InlineData("25%,", "[3:a][9:b]")]
        [InlineData("200px,400px", "[4:a][8:b]")]
        [InlineData("240px,", "[3:a][9:b]")]
        [InlineData("1%,99%", "[1:a][12:b]")]
        [InlineData("wide,50%", "[6:a][6:b]")]
        [InlineData("120%,", "[8:a][4:b]")]
        [InlineData(",,", "[4:a][4:b][4:c]")]
        [InlineData("20%,60%,20%", "[2:a][7:b][2:c]")]
        [InlineData("50%,,", "[6:a][3:b][3:c]")]
        public void SectionsBecomeRows(string widths, string expected)
        {
            _resolver.Changes.Clear();

            var columns = widths.Split(',').Select((x, i) => (x.Length > 0 ? x : null, ((char)('a' + i)).ToString())).ToArray();

            Assert.Equal("before|" + expected + "|after", Layout(Convert($"<p>before</p>{Section(columns)}<p>after</p>")));
            Assert.Empty(_resolver.Changes);
        }

        /// <summary>
        /// The sections of a page layout become rows too; one with a single cell needs none.
        /// </summary>
        [Theory]
        [InlineData("single", 1, "a")]
        [InlineData("two_equal", 2, "[6:a][6:b]")]
        [InlineData("two_left_sidebar", 2, "[4:a][8:b]")]
        [InlineData("two_right_sidebar", 2, "[8:a][4:b]")]
        [InlineData("three_equal", 3, "[4:a][4:b][4:c]")]
        [InlineData("three_with_sidebars", 3, "[2:a][7:b][2:c]")]
        [InlineData("three_with_sidebars", 2, "[6:a][6:b]")]
        public void PageLayoutsBecomeRows(string type, int cells, string expected)
        {
            var content = string.Concat(Enumerable.Range(0, cells).Select(x => $"<ac:layout-cell><p>{(char)('a' + x)}</p></ac:layout-cell>"));

            Assert.Equal(expected + "|end", Layout(Convert($"""<ac:layout><ac:layout-section ac:type="{type}">{content}</ac:layout-section><ac:layout-section ac:type="single"><ac:layout-cell><p>end</p></ac:layout-cell></ac:layout-section></ac:layout>""")));
        }

        /// <summary>
        /// Columns the document has no place for stay below each other in their order, and the report
        /// names them: within a column, within a table, and more than six.
        /// </summary>
        [Fact]
        public void NestedColumnsAreStacked()
        {
            _resolver.Changes.Clear();

            var inner = Section((null, "x"), (null, "y"));
            var outer = Section(("50%", "a"), ("50%", "b")).Replace("<p>b</p>", "<p>b</p>" + inner);

            Assert.Equal("[6:a][6:bxy]", Layout(Convert(outer)));
            Assert.Equal(["Layout:"], _resolver.Changes);

            Assert.Equal("1xy", Layout(Convert($"<table><tr><td>1{inner}</td></tr></table>")));
            Assert.Equal("a|a|a|a|a|a|a", Layout(Convert(Section([.. Enumerable.Repeat(((string)null, "a"), 7)]))));
            Assert.Equal(3, _resolver.Changes.Count);

            // a section in the only cell of a layout, or in an unfolded text, still has the page
            Assert.Equal("[6:x][6:y]", Layout(Convert($"""<ac:layout><ac:layout-section ac:type="single"><ac:layout-cell>{inner}</ac:layout-cell></ac:layout-section></ac:layout>""")));
            Assert.Equal("[6:x][6:y]", Layout(Convert($"""<ac:structured-macro ac:name="expand"><ac:rich-text-body>{inner}</ac:rich-text-body></ac:structured-macro>""")));
            Assert.Equal(3, _resolver.Changes.Count);
        }

        /// <summary>
        /// What stands beside the columns of a section is kept, an empty column too; a section
        /// without columns is its content.
        /// </summary>
        [Fact]
        public void SectionsKeepTheirContent()
        {
            var section = Section((null, "a"), (null, "")).Replace("<ac:rich-text-body><ac:structured-macro ac:name=\"column\"", "<ac:rich-text-body><p>lead</p> <ac:structured-macro ac:name=\"column\"");

            Assert.Equal("lead|[6:a][6:]", Layout(Convert(section)));
            Assert.Equal("only", Layout(Convert("""<ac:structured-macro ac:name="section"><ac:rich-text-body><p>only</p></ac:rich-text-body></ac:structured-macro>""")));
            Assert.Empty(Convert(Section((null, ""), (null, ""))));
        }

        /// <summary>
        /// An included page becomes the add-on with its key. An excerpt includes the whole page and is
        /// named in the report, a page that is not imported stays a link and is named too.
        /// </summary>
        [Theory]
        [InlineData("include", "<ac:link><ri:page ri:content-title=\"Guide\"/></ac:link>", "KEY-Guide", "")]
        [InlineData("include", "<ri:page ri:content-title=\"Guide\"/>", "KEY-Guide", "")]
        [InlineData("include", "<ac:link><ri:blog-post ri:content-title=\"News\"/></ac:link>", "KEY-News", "")]
        [InlineData("include", "Guide", "KEY-Guide", "")]
        [InlineData("excerpt-include", "<ac:link><ri:page ri:content-title=\"Guide\"/></ac:link>", "KEY-Guide", "Excerpt:Guide")]
        [InlineData("include", "<ac:link><ri:page ri:content-title=\"Guide\" ri:space-key=\"OPS\"/></ac:link>", null, "Include:Guide")]
        [InlineData("excerpt-include", "<ac:link><ri:page ri:content-title=\"Elsewhere\"/></ac:link>", null, "Include:Elsewhere")]
        public void IncludedPages(string macro, string target, string key, string change)
        {
            _resolver.Changes.Clear();
            _resolver.Macros.Clear();

            var block = Assert.Single(Convert($"""<ac:structured-macro ac:name="{macro}"><ac:parameter ac:name="">{target}</ac:parameter></ac:structured-macro>"""));

            if (key is not null)
            {
                Assert.Equal("ks-include", block["attrs"]["name"].ToString());
                Assert.Equal(key, block["attrs"]["data"]["key"].ToString());
                Assert.False(block["attrs"]["inline"].GetValue<bool>());
            }
            else
            {
                Assert.StartsWith("/page/", block["children"][0]["marks"]["link"]["href"].ToString());
            }

            Assert.Equal(change, string.Join(",", _resolver.Changes));
            Assert.Empty(_resolver.Macros);
        }

        /// <summary>
        /// The list of child pages keeps its depth, at most six levels, and its length; a list of
        /// the pages below another page is named in the report.
        /// </summary>
        [Theory]
        [InlineData("children", "", "1", null, "")]
        [InlineData("children", "depth=3", "3", null, "")]
        [InlineData("children", "depth=40;first=5", "6", "5", "")]
        [InlineData("children", "all=true", "6", null, "")]
        [InlineData("children", "depth=0", "1", null, "")]
        [InlineData("children", "depth=2;page=<ac:link><ri:page ri:content-title=\"Guide\"/></ac:link>", "2", null, "Tree:Guide")]
        [InlineData("pagetree", "root=@self", "1", null, "")]
        [InlineData("pagetree", "root=@self;startDepth=2", "2", null, "")]
        [InlineData("pagetree", "startDepth=4", "4", null, "Tree:@home")]
        public void ChildPages(string macro, string parameters, string depth, string max, string change)
        {
            _resolver.Changes.Clear();

            var markup = string.Concat(parameters.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('=', 2)).Select(x => $"""<ac:parameter ac:name="{x[0]}">{x[1]}</ac:parameter>"""));
            var block = Assert.Single(Convert($"""<ac:structured-macro ac:name="{macro}">{markup}</ac:structured-macro>"""));

            Assert.Equal("ks-children", block["attrs"]["name"].ToString());
            Assert.Equal(depth, block["attrs"]["data"]["depth"].ToString());
            Assert.Equal(max, block["attrs"]["data"]["max"]?.ToString());
            Assert.Equal(change, string.Join(",", _resolver.Changes));
        }

        [Fact]
        public void LeadComesFirst()
        {
            Assert.Equal(["Max, 2020", "x"], Convert("<p>x</p>", "Max, 2020").Select(Text));
        }

        [Fact]
        public void DeepNestingStaysReadable()
        {
            var markup = string.Concat(Enumerable.Repeat("<ul><li>", 300)) + "deep" + string.Concat(Enumerable.Repeat("</li></ul>", 300));
            var document = new MarkupConverter(_resolver).Convert(markup, null, out _);

            Assert.True(EditorState.IsState(document));
            Assert.Contains("deep", document);
        }

        [Fact]
        public void PrependKeepsTheDocument()
        {
            var document = new MarkupConverter(_resolver).Convert("<p>x</p>", null, out _);
            var result = JsonDocument.Parse(MarkupConverter.Prepend("Title", document)).RootElement.GetProperty("doc").GetProperty("children");

            Assert.Equal(2, result.GetArrayLength());
        }
    }
}
