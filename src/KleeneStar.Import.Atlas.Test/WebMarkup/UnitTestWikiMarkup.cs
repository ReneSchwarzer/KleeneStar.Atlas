using KleeneStar.Import.Atlas.WebMarkup;

namespace KleeneStar.Import.Atlas.Test.WebMarkup
{
    /// <summary>
    /// Tests how the wiki markup of a Jira backup is read.
    /// </summary>
    public class UnitTestWikiMarkup
    {
        private static string Write(IEnumerable<MarkupNode> nodes)
        {
            return string.Concat(nodes.Select(x =>
            {
                if (x.Name is null)
                {
                    return x.Value;
                }

                var attributes = string.Concat(x.Attributes.Select(y => $" {y.Key}={y.Value}"));

                return x.Children.Count == 0 ? $"<{x.Name}{attributes}/>" : $"<{x.Name}{attributes}>{Write(x.Children)}</{x.Name}>";
            }));
        }

        private static string Read(string text)
        {
            return Write(new WikiMarkup(x => x == "erika" ? "Erika M." : null, x => x == "ABC").Parse(text));
        }

        [Theory]
        [InlineData(null, "")]
        [InlineData("one\ntwo\n\nthree", "<p>one<br/>two</p><p>three</p>")]
        [InlineData("h2. Title\ntext", "<h2>Title</h2><p>text</p>")]
        [InlineData("bq. said\n----\nx", "<blockquote><p>said</p></blockquote><hr/><p>x</p>")]
        [InlineData("* a\n** b\n* c", "<ul><li>a<ul><li>b</li></ul></li><li>c</li></ul>")]
        [InlineData("# a\n#* b\n# c\n- d", "<ol><li>a<ul><li>b</li></ul></li><li>c</li></ol><ul><li>d</li></ul>")]
        [InlineData("* a\nmore\n\n* b", "<ul><li>a<br/>more</li></ul><ul><li>b</li></ul>")]
        [InlineData("** deep", "<ul><li><ul><li>deep</li></ul></li></ul>")]
        [InlineData("||h||i||\n|a|[t|http://x.y]|", "<table><tr><th><p>h</p></th><th><p>i</p></th></tr><tr><td><p>a</p></td><td><p><a href=http://x.y>t</a></p></td></tr></table>")]
        [InlineData("|a\nb| |", "<table><tr><td><p>a<br/>b</p></td><td/></tr></table>")]
        [InlineData("{quote}a\n\nb{quote}", "<p><blockquote><p>a</p><p>b</p></blockquote></p>")]
        public void Blocks(string text, string expected)
        {
            Assert.Equal(expected, Read(text));
        }

        [Theory]
        [InlineData("*b* _i_ -d- +u+ x^2^ H~2~O ??c?? {{m}}", "<strong>b</strong> <em>i</em> <del>d</del> <u>u</u> x<sup>2</sup> H<sub>2</sub>O <cite>c</cite> <code>m</code>")]
        [InlineData("*_both_*", "<strong><em>both</em></strong>")]
        [InlineData("snake_case_name 2 * 3 * 4 a-b-c", "snake_case_name 2 * 3 * 4 a-b-c")]
        [InlineData("wo{*}r{*}d", "wo<strong>r</strong>d")]
        [InlineData("{color:#ff0000}red *x*{color} {color:blue}open", "<span style=color: #ff0000>red <strong>x</strong></span> open")]
        [InlineData("a -- b --- c", "a – b — c")]
        [InlineData(@"\*no\* C:\temp a\\ b \\server\share", @"*no* C:\temp a<br/> b \\server\share")]
        [InlineData("done (/) f(x) :) std::Page", "done ✅ f(x) 🙂 std::Page")]
        [InlineData("5 &lt; 6 & {id} [x] !important!", "5 < 6 & {id} [x] !important!")]
        public void Marks(string text, string expected)
        {
            Assert.Equal($"<p>{expected}</p>", Read(text));
        }

        [Theory]
        [InlineData("http://x.y/a_b_c.", "<a href=http://x.y/a_b_c>http://x.y/a_b_c</a>.")]
        [InlineData("[my *text*|https://x.y|smart-link]", "<a href=https://x.y>my <strong>text</strong></a>")]
        [InlineData("[mailto:a@b.c]", "<a href=mailto:a@b.c>a@b.c</a>")]
        [InlineData("[x|javascript:alert(1)]", "[x|javascript:alert(1)]")]
        [InlineData("[^log.txt] [the log|^log.txt]", "<ac:link><ri:attachment ri:filename=log.txt/></ac:link> <ac:link><ri:attachment ri:filename=log.txt/><ac:link-body>the log</ac:link-body></ac:link>")]
        [InlineData("[~erika] [~ghost]", "<ac:link><ri:user ri:username=Erika M./></ac:link> <ac:link><ri:user ri:username=ghost/></ac:link>")]
        [InlineData("ABC-12 UTF-8", "<ac:structured-macro ac:name=jira><ac:parameter ac:name=key>ABC-12</ac:parameter></ac:structured-macro> UTF-8")]
        [InlineData("!shot 1.png|width=300,thumbnail! !http://x.y/z!", "<ac:image ac:width=300><ri:attachment ri:filename=shot 1.png/></ac:image> <ac:image><ri:url ri:value=http://x.y/z/></ac:image>")]
        public void References(string text, string expected)
        {
            Assert.Equal($"<p>{expected}</p>", Read(text));
        }

        /// <summary>
        /// What stands in code is no markup, not even in a panel or a table.
        /// </summary>
        [Theory]
        [InlineData("{code:java}*a* {quote}\n|b|{code}", "language=java", "*a* {quote}\n|b|")]
        [InlineData("{panel:title=T}x {noformat}[y]{noformat}{panel}", "title=T", "[y]")]
        [InlineData("|a|{code}x|y{code}|", "", "x|y")]
        public void CodeStaysAsItIs(string text, string parameter, string code)
        {
            var found = Read(text);

            Assert.Contains($"<ac:plain-text-body>{code}</ac:plain-text-body>", found);
            Assert.All(parameter.Split('=').Where(x => x.Length > 0), x => Assert.Contains(x, found));
        }

        /// <summary>
        /// Marks nobody closed must not take the reader down or for long.
        /// </summary>
        [Theory]
        [InlineData("{quote}")]
        [InlineData("*_-+")]
        [InlineData("[a|")]
        [InlineData("|| ")]
        [InlineData("{color:red}")]
        [InlineData("**** ")]
        [InlineData("\uE0009\uE001\n")]
        public void UnbalancedTextIsKept(string part)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();

            Read(string.Concat(Enumerable.Repeat(part, 3000)));

            Assert.True(clock.ElapsedMilliseconds < 10000, clock.ElapsedMilliseconds.ToString());
        }
    }
}
