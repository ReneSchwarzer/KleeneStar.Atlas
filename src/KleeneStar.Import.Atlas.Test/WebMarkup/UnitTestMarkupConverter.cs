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

            public string Issue(string key) => $"/issue/{key}";

            public string Person(string key, string name) => key ?? name;

            public void Unknown(string macro) => Macros.Add(macro);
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
