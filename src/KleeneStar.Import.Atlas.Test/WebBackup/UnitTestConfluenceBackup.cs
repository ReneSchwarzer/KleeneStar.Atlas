using KleeneStar.Core;
using KleeneStar.Import.Atlas.Test.Fixture;
using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Model.Entities;
using Microsoft.EntityFrameworkCore;

namespace KleeneStar.Import.Atlas.Test.WebBackup
{
    /// <summary>
    /// Tests the import of a space from the XML export of Confluence.
    /// </summary>
    [Collection("NonParallelTests")]
    public sealed class UnitTestConfluenceBackup : IDisposable
    {
        private const string Descriptor = "#Mon Feb 10 10:23:09 UTC 2025\ncreatedByVersionNumber=8.5.6\nspaceKey=DOC\nexportType=space\ntimezoneId=Europe/Berlin\nbackupAttachments=true\n";

        private readonly BackupFolder _folder = new();
        private readonly FakeAtlassian _wiki;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        public UnitTestConfluenceBackup()
        {
            _wiki = AtlasHubFixture.Initialize(Guid.NewGuid().ToString());
            _folder.Zip("space.zip", ("exportDescriptor.properties", Descriptor), ("entities.xml", Entities), ("attachments/1/40/2", "png"), ("attachments/1/40/1", "old"));
            AtlasHub.Settings.Connections.Clear();
            AtlasHub.Settings.Connections["wiki"] = new AtlasConnection { Name = "wiki", Product = AtlasProduct.Confluence, Backup = Path.Combine(_folder.Path, "space.zip") };
        }

        /// <summary>
        /// Gets an export with an older version, a draft, a trashed page and relations that only
        /// one side names.
        /// </summary>
        private static string Entities => $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <hibernate-generic datetime="2025-02-10 10:23:09">
            {Object("Space", "100", ("name", "Handbook"), ("key", "DOC"), ("spaceStatus", "CURRENT"), ("description", "#9"), ("homePage", "#1"))}
            {Object("SpaceDescription", "9")}
            {Object("ConfluenceUserImpl", "k1", ("name", "erika"), ("lowerName", "erika"), ("email", "erika@example.com"))}
            {Object("InternalUser", "u1", ("name", "erika"), ("lowerName", "erika"), ("displayName", "Erika M."), ("credential", "hash"))}
            {Object("ConfluenceUserImpl", "k2", ("name", "ghost"), ("lowerName", "ghost"))}
            {Page("1", "Home")}
            {Page("2", "Guide", ("parent", "#1"), ("version", "3"))}
            {Page("20", "Guide old", ("version", "2"), ("originalVersion", "#2"))}
            {Page("3", "Deep", ("children*", "#4"), ("parent", "#2"))}
            {Page("4", "Deeper", ("creator", "#k2"))}
            {Page("5", "Draft").Replace("current", "draft")}
            {Page("6", "Trash").Replace("current", "deleted")}
            {Page("7", "Secret", ("parent", "#1"))}
            {Page("8", "Below secret", ("parent", "#7"))}
            {Page("11", "Closed by its own list", ("contentPermissionSets*", "#85"))}
            {Page("12", "Closed by a lost list", ("contentPermissionSets*", "#99"))}
            {Page("10", "Post").Replace("\"Page\"", "\"BlogPost\"")}
            {Body("50", "1", "<p>Welcome</p>")}
            {Body("51", "2", """<p>See <ac:link><ri:page ri:content-title="Deeper"/></ac:link> <ac:image><ri:attachment ri:filename="a.png"/></ac:image> <ac:link><ri:user ri:userkey="k2"/></ac:link></p><ac:structured-macro ac:name="code"><ac:plain-text-body><![CDATA[a[b[1]] > 0]]></ac:plain-text-body></ac:structured-macro>""")}
            {Body("52", "20", "<p>older text</p>")}
            {Body("53", "9", "All about it").Replace(">2<", ">0<")}
            {Body("54", "30", "<p>first &#x1c;</p>")}
            {Body("55", "31", "<p>answer</p>")}
            {Object("Attachment", "40", ("title", "a.png"), ("version", "2"), ("contentStatus", "current"), ("containerContent", "#2"), ("creationDate", "2020-01-05 01:00:00.0"), ("lastModificationDate", "2020-01-06 01:00:00.0"), ("creator", "#k1"))}
            {Object("Attachment", "41", ("title", "a.png"), ("version", "1"), ("contentStatus", "current"), ("containerContent", "#2"), ("originalVersion", "#40"))}
            {Object("ContentProperty", "60", ("name", "FILESIZE"), ("longValue", "3"), ("content", "#40"))}
            {Object("ContentProperty", "61", ("name", "MEDIA_TYPE"), ("stringValue", "image/png"), ("content", "#40"))}
            {Object("Comment", "30", ("contentStatus", "current"), ("containerContent", "#2"), ("creator", "#k1"), ("creationDate", "2020-02-01 01:00:00.0"), ("children*", "#31"))}
            {Object("Comment", "31", ("contentStatus", "current"), ("containerContent", "#2"), ("creator", "#k2"), ("creationDate", "2020-02-02 01:00:00.0"))}
            {Object("ContentProperty", "62", ("name", "inline-original-selection"), ("stringValue", "this word"), ("content", "#30"))}
            {Object("Label", "70", ("name", "howto"), ("namespace", "global"))}
            {Object("Label", "71", ("name", "favourite"), ("namespace", "my"))}
            {Object("Labelling", "72", ("label", "#70"), ("content", "#2"))}
            {Object("Labelling", "73", ("label", "#71"), ("content", "#2"))}
            {Object("ContentPermissionSet", "80", ("type", "View"), ("owningContent", "#7"), ("contentPermissions*", "#81"))}
            {Object("ContentPermission", "81", ("type", "View"), ("groupName", "board"))}
            {Object("ContentPermissionSet", "82", ("type", "Edit"), ("owningContent", "#2"), ("contentPermissions*", "#83"))}
            {Object("ContentPermission", "83", ("type", "Edit"), ("groupName", "board"), ("owningSet", "#82"))}
            {Object("ContentPermissionSet", "85", ("type", "View"))}
            {Object("ContentPermission", "86", ("type", "View"), ("userSubject", "#k1"), ("owningSet", "#85"))}
            {Object("ContentPermissionSet", "84", ("type", "View"), ("owningContent", "#3"))}
            </hibernate-generic>
            """;

        /// <summary>
        /// Writes an object. A value with a hash refers to another one, a name with a star is a
        /// collection.
        /// </summary>
        private static string Object(string name, string id, params (string Name, string Value)[] properties)
        {
            return $"<object class=\"{name}\" package=\"x\"><id name=\"id\">{id}</id>" + string.Concat(properties.Select(x =>
                x.Name.EndsWith('*') ? $"<collection name=\"{x.Name[..^1]}\" class=\"java.util.Collection\"><element class=\"y\" package=\"x\"><id name=\"id\">{x.Value[1..]}</id>\n</element></collection>"
                : x.Value.StartsWith('#') ? $"<property name=\"{x.Name}\" class=\"y\" package=\"x\"><id name=\"id\">{x.Value[1..]}</id>\n</property>"
                : $"<property name=\"{x.Name}\"><![CDATA[{x.Value}]]></property>")) + "</object>";
        }

        private static string Page(string id, string title, params (string Name, string Value)[] properties)
        {
            return Object("Page", id,
            [
                ("title", title), ("contentStatus", "current"), ("space", "#100"), ("creationDate", "2020-01-02 03:04:05.0"), ("lastModificationDate", "2020-01-03 03:04:05.0"),
                .. properties.Any(x => x.Name == "creator") ? Array.Empty<(string, string)>() : [("creator", "#k1")],
                .. properties
            ]);
        }

        private static string Body(string id, string owner, string text)
        {
            var body = text.Replace("]]>", "]] >");

            return $"<object class=\"BodyContent\" package=\"x\"><id name=\"id\">{id}</id><property name=\"body\">{(text.Contains("&#") ? text.Replace("<", "&lt;") : $"<![CDATA[{body}]]>")}</property><property name=\"content\" class=\"y\"><id name=\"id\">{owner}</id></property><property name=\"bodyType\">2</property></object>";
        }

        /// <summary>
        /// Removes the export.
        /// </summary>
        public void Dispose()
        {
            _folder.Dispose();
        }

        private static AtlasJob Import(string key = "DOC", bool update = false)
        {
            var job = new AtlasJob
            {
                OwnerId = AtlasHubFixture.AdminId,
                Options = new AtlasImportOptions { Connection = "wiki", Backup = "space.zip", Key = key, Update = update }
            };

            AtlasHub.ImportManager.Run(job);

            return job;
        }

        private static void Succeeded(AtlasJob job)
        {
            Assert.True(job.State == AtlasJobState.Finished, job.Problem?.Key + string.Join(" ", job.Problem?.Arguments ?? []));
            Assert.DoesNotContain(job.Notes, x => x.Key == "note.object");
        }

        [Fact]
        public void OnlyPublishedPagesArriveInTheirTree()
        {
            Assert.Equal([("DOC", "Handbook")], AtlasHub.ImportManager.GetSources().Select(x => (x.Key, x.Name)));

            Succeeded(Import());

            using var db = AtlasHubFixture.Open();
            var workspace = db.Workspaces.Single();
            var pages = db.Objects.Include(x => x.Class).Where(x => x.Class.Kind == ObjectKind.Document).ToDictionary(x => x.Summary);

            Assert.Equal(["Below secret", "Closed by a lost list", "Closed by its own list", "Deep", "Deeper", "Guide", "Home", "Secret"], pages.Keys.Order());
            Assert.Equal(["Post"], db.Objects.Where(x => x.Class.Kind == ObjectKind.Blog).Select(x => x.Summary));
            Assert.Equal(("DOC", "Handbook", pages["Home"].Id), (workspace.Key, workspace.Name, workspace.HomeId));
            Assert.Contains("All about it", workspace.Description);
            Assert.Null(pages["Guide"].ParentId);
            Assert.Equal(pages["Guide"].Id, pages["Deep"].ParentId);
            Assert.Equal(pages["Deep"].Id, pages["Deeper"].ParentId);
            Assert.Equal(AtlasHubFixture.ErikaId, pages["Guide"].CreatorId);
            Assert.Equal(new DateTime(2020, 1, 2, 2, 4, 5), pages["Guide"].Created);
            Assert.Equal(["howto"], db.ObjectTags.Select(x => x.Name));
        }

        [Fact]
        public void TextKeepsLinksPicturesAndCode()
        {
            Import();

            using var db = AtlasHubFixture.Open();
            var text = db.Objects.Single(x => x.Summary == "Guide").Description;

            Assert.Contains("/ks/document/" + db.Objects.Single(x => x.Summary == "Deeper").Key, text);
            Assert.Contains("/ks/preview?id=" + db.Attachments.Single().Id, text);
            Assert.Contains("a[b[1]] > 0", text);
            Assert.Contains("@ghost", text);
            Assert.DoesNotContain("older", text);
        }

        [Fact]
        public void RestrictedPagesAreClosedWithAllBelowThem()
        {
            Import();

            using var db = AtlasHubFixture.Open();

            Assert.Equal(["Below secret", "Closed by a lost list", "Closed by its own list", "Secret"], db.Objects.Where(x => x.SecurityLevelId != null).Select(x => x.Summary).ToList().Order());
        }

        [Fact]
        public void FilesAndCommentsArrive()
        {
            Import();

            using var db = AtlasHubFixture.Open();
            var file = db.Attachments.Single();
            var comments = db.Comments.OrderBy(x => x.Created).ToList();

            Assert.Equal(("a.png", "image/png", "png"), (file.FileName, file.ContentType, System.Text.Encoding.UTF8.GetString(file.Content)));
            Assert.Equal([null, comments[0].Id], comments.Select(x => x.ParentCommentId));
            Assert.Contains("this word", comments[0].Content);
            Assert.Contains("ghost", comments[1].Content);
            Assert.Equal(new DateTime(2020, 2, 1, 0, 0, 0), comments[0].Created);
        }

        /// <summary>
        /// The ids are those of the running Confluence, files included.
        /// </summary>
        [Fact]
        public void SecondRunAddsNothing()
        {
            Import();

            var job = Import();

            Assert.Equal([AtlasCount.Unchanged], job.Counts.Keys);

            using var db = AtlasHubFixture.Open();

            Assert.Equal(AtlasId.Of("wiki", "file", "att40", "2"), db.Attachments.Single().Id);
            Assert.Equal(AtlasId.Of("wiki", "content", "2"), db.Objects.Single(x => x.Summary == "Guide").Id);
        }

        [Fact]
        public void ExportWithoutFilesIsNamedOnce()
        {
            File.Delete(Path.Combine(_folder.Path, "space.zip"));
            _folder.Zip("space.zip", ("exportDescriptor.properties", Descriptor), ("entities.xml", Entities));

            var job = Import();

            Succeeded(job);
            Assert.Single(job.Notes, x => x.Key == "note.nofiles");
        }

        [Theory]
        [InlineData("exportType=space", "source=cloud", "problem.cloud")]
        [InlineData("8.5.6", "7.19.2", "problem.version")]
        public void UnfitExportIsRefused(string part, string other, string problem)
        {
            File.Delete(Path.Combine(_folder.Path, "space.zip"));
            _folder.Zip("space.zip", ("exportDescriptor.properties", Descriptor.Replace(part, other)), ("entities.xml", Entities));

            Assert.Equal(problem, Import().Problem?.Key);
            Assert.Empty(AtlasHub.ImportManager.GetSources());
        }
    }
}
