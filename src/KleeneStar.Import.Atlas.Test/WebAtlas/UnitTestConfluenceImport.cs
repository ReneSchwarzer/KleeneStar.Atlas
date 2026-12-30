using KleeneStar.Core.WebControl;
using KleeneStar.Import.Atlas.Test.Fixture;
using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Model.Entities;
using Microsoft.EntityFrameworkCore;

namespace KleeneStar.Import.Atlas.Test.WebAtlas
{
    /// <summary>
    /// Tests the import of a Confluence space against an installation that answers from memory.
    /// </summary>
    [Collection("NonParallelTests")]
    public class UnitTestConfluenceImport
    {
        private static FakeAtlassian Space()
        {
            var wiki = AtlasHubFixture.Initialize(Guid.NewGuid().ToString());

            wiki.WikiVersion = "8.5.4";

            // the list is not in the order of the tree
            wiki.Page("3", "Detail", "<p>deep</p>", ["1", "2"]);
            wiki.Page("1", "Start", """<p><ac:link><ri:page ri:content-title="Detail"/></ac:link></p>""");
            wiki.Page("2", "Guide", """<p><ac:image><ri:attachment ri:filename="plan.png"/></ac:image><ac:link><ri:page ri:content-title="Elsewhere" ri:space-key="OPS"/></ac:link><a href="https://atlas.example/wiki/pages/viewpage.action?pageId=3">d</a></p>""", ["1"]);
            wiki.Page("4", "Salaries", "<p>closed</p>", ["1"], readers: 1);
            wiki.Page("5", "Salaries 2020", "<p>inherits</p>", ["1", "4"]);
            wiki.Page("6", "Hello", "<p>post</p>", type: "blogpost");
            wiki.Page("7", "Orphan", "<p>below a page the account cannot see</p>", ["1", "99"]);

            wiki.Answers["/wiki/rest/api/content/2/child/attachment"] = FakeAtlassian.Parse("""{"results":[{"id":"att1","title":"plan.png","extensions":{"mediaType":"image/png","fileSize":2},"version":{"number":2,"when":"2019-07-01T00:00:00.000Z"},"_links":{"download":"/download/attachments/2/plan.png?version=2"}}]}""");
            wiki.Files["/wiki/download/attachments/2/plan.png"] = ([7, 8], "image/png");
            wiki.Answers["/wiki/rest/api/content/2/child/comment"] = FakeAtlassian.Parse("""
                {"results":[{"id":"52","ancestors":[{"id":"50"},{"id":"51"}],"history":{"createdBy":{"username":"erika"},"createdDate":"2019-08-03T00:00:00.000Z"},"body":{"storage":{"value":"<p>third</p>"}}},
                            {"id":"50","history":{"createdBy":{"username":"ghost","displayName":"Gone"},"createdDate":"2019-08-01T00:00:00.000Z"},"extensions":{"location":"inline","inlineProperties":{"originalSelection":"these words"}},"body":{"storage":{"value":"<p>first</p>"}}},
                            {"id":"51","ancestors":[{"id":"50"}],"history":{"createdBy":{"username":"erika"},"createdDate":"2019-08-02T00:00:00.000Z"},"body":{"storage":{"value":"<p>second</p>"}}}]}
                """);
            wiki.Answers["/wiki/rest/api/content/1/child/comment"] = FakeAtlassian.Parse("""{"results":[{"id":"60","body":{"storage":{"value":"<p>nice</p>"}}}]}""");

            return wiki;
        }

        private static Dictionary<string, Model.Entities.Object> Import(out AtlasJob job)
        {
            job = AtlasHubFixture.Import("wiki", "DOC");

            Assert.True(job.State == AtlasJobState.Finished, job.Problem?.ToString() + string.Join("", job.Problem?.Arguments ?? []));

            using var db = AtlasHubFixture.Open();

            return db.Objects.Include(x => x.Class).Include(x => x.SecurityLevel).ToDictionary(x => x.Summary);
        }

        [Fact]
        public void PagesKeepTheirTree()
        {
            Space();

            var pages = Import(out var job);

            using var db = AtlasHubFixture.Open();

            Assert.Equal(7, pages.Count);
            Assert.Equal(pages["Start"].Id, db.Workspaces.Single().HomeId);

            // the home page stands outside the tree
            Assert.Null(pages["Guide"].ParentId);
            Assert.Equal(pages["Guide"].Id, pages["Detail"].ParentId);
            Assert.Equal(pages["Salaries"].Id, pages["Salaries 2020"].ParentId);
            Assert.Equal(ObjectKind.Blog, pages["Hello"].Kind);
            Assert.Equal(new DateTime(2019, 5, 6, 7, 8, 9), pages["Hello"].Created);
            Assert.Contains(job.Notes, x => x.Key == "note.homecomments");
            Assert.Contains("guide", db.ObjectTags.Where(x => x.ObjectId == pages["Guide"].Id).Select(x => x.Name));
        }

        [Fact]
        public void LinksAndPicturesLeadHere()
        {
            Space();

            var pages = Import(out _);

            using var db = AtlasHubFixture.Open();

            Assert.Contains($"/ks/document/{pages["Detail"].Key}", pages["Start"].Description);
            Assert.Contains($"/ks/document/{pages["Detail"].Key}", pages["Guide"].Description);
            Assert.Contains($"/ks/preview?id={db.Attachments.Single().Id}", pages["Guide"].Description);
            Assert.Contains("https://atlas.example/wiki/display/OPS/Elsewhere", pages["Guide"].Description);
            Assert.Equal([7, 8], db.Attachments.Single().Content);
        }

        /// <summary>
        /// The macros of a page lead to the pages of this import by their key, whichever comes first,
        /// and the report names what looks different now: an excerpt, a page elsewhere, nested columns.
        /// </summary>
        [Fact]
        public void MacrosBecomeAddOns()
        {
            static string Include(string macro, string page) => $"""<ac:structured-macro ac:name="{macro}"><ac:parameter ac:name=""><ac:link><ri:page {page}/></ac:link></ac:parameter></ac:structured-macro>""";

            const string Columns = """<ac:structured-macro ac:name="section"><ac:rich-text-body><ac:structured-macro ac:name="column"><ac:parameter ac:name="width">25%</ac:parameter><ac:rich-text-body><p>left</p></ac:rich-text-body></ac:structured-macro><ac:structured-macro ac:name="column"><ac:rich-text-body><p>right</p>INNER</ac:rich-text-body></ac:structured-macro></ac:rich-text-body></ac:structured-macro>""";

            var wiki = Space();

            wiki.Page("8", "All in one", Include("include", "ri:content-title=\"Later\"") + Include("excerpt-include", "ri:content-title=\"Guide\"") + Include("include", "ri:content-title=\"Runbook\" ri:space-key=\"OPS\"")
                + Columns.Replace("INNER", Columns.Replace("INNER", string.Empty))
                + """<ac:structured-macro ac:name="children"><ac:parameter ac:name="depth">3</ac:parameter></ac:structured-macro>""", ["1"]);
            wiki.Page("9", "Later", "<p>later</p>", ["1"]);

            var pages = Import(out var job);
            var blocks = System.Text.Json.Nodes.JsonNode.Parse(pages["All in one"].Description)["doc"]["children"].AsArray();

            Assert.Equal(["ks-include", "ks-include", null, null, "ks-children"], blocks.Select(x => x["attrs"]["name"]?.ToString()));
            Assert.Equal([pages["Later"].Key, pages["Guide"].Key], blocks.Take(2).Select(x => x["attrs"]["data"]["key"].ToString()));
            Assert.Contains("https://atlas.example/wiki/display/OPS/Runbook", blocks[2].ToJsonString());
            Assert.Equal([3, 9], blocks[3]["children"].AsArray().Select(x => x["attrs"]["weight"].GetValue<int>()));
            Assert.Equal("3", blocks[4]["attrs"]["data"]["depth"].ToString());
            Assert.Equal
            (
                ["note.excerpt:All in one,Guide", "note.include:All in one,Runbook", "note.layout:All in one,"],
                job.Notes.Where(x => x.Arguments.FirstOrDefault() == "All in one").Select(x => $"{x.Key}:{string.Join(",", x.Arguments)}").Order()
            );
            Assert.DoesNotContain(job.Notes, x => x.Key == "note.macro");
        }

        [Fact]
        public void RestrictedPagesAreClosedWithAllBelowThem()
        {
            Space();

            var pages = Import(out _);

            Assert.Equal(["Orphan", "Salaries", "Salaries 2020"], pages.Values.Where(x => x.SecurityLevelId is not null).Select(x => x.Summary).Order());
            Assert.Empty(pages["Salaries"].SecurityLevel.PermittedGroupIds);
        }

        [Fact]
        public void UnknownRestrictionsCountAsRestricted()
        {
            var wiki = Space();

            foreach (var page in wiki.Contents)
            {
                page.AsObject().Remove("restrictions");
            }

            var pages = Import(out _);

            Assert.All(pages.Values.Where(x => x.Summary is "Start" or "Guide" or "Hello"), x => Assert.NotNull(x.SecurityLevelId));
        }

        [Fact]
        public void CommentsFormThreads()
        {
            Space();
            Import(out _);

            using var db = AtlasHubFixture.Open();
            var comments = db.Comments.OrderBy(x => x.Created).ToList();

            Assert.Equal([null, comments[0].Id, comments[0].Id], comments.Select(x => x.ParentCommentId));
            Assert.Equal(AtlasHubFixture.AdminId, comments[0].AuthorId);
            Assert.Contains("Gone", ProseText.ToPlainText(comments[0].Content));
            Assert.Contains("these words", ProseText.ToPlainText(comments[0].Content));
        }

        [Fact]
        public void SecondRunAddsNothing()
        {
            Space();

            var before = Import(out _);
            var after = Import(out var job);

            Assert.Equal(before.Values.Select(x => (x.Id, x.Key)).Order(), after.Values.Select(x => (x.Id, x.Key)).Order());
            Assert.Equal(7, job.Counts[AtlasCount.Unchanged]);

            using var db = AtlasHubFixture.Open();

            Assert.Equal(3, db.Comments.Count());
            Assert.Single(db.Attachments);
        }

        [Fact]
        public void VersionBeforeEightIsRefused()
        {
            Space().WikiVersion = "7.19.1";

            Assert.Equal("problem.version", AtlasHubFixture.Import("wiki", "DOC").Problem.Key);
        }
    }
}
