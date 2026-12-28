using KleeneStar.Import.Atlas.Test.Fixture;
using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Core;
using KleeneStar.Core.WebControl;
using KleeneStar.Core.WebRestApi;
using KleeneStar.Model.Entities;
using Microsoft.EntityFrameworkCore;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using WebExpress.WebApp.WebRelation;

namespace KleeneStar.Import.Atlas.Test.WebAtlas
{
    /// <summary>
    /// Tests the import of a Jira project against an installation that answers from memory.
    /// </summary>
    [Collection("NonParallelTests")]
    public class UnitTestJiraImport
    {
        private static FakeAtlassian Project()
        {
            var jira = AtlasHubFixture.Initialize(Guid.NewGuid().ToString());

            // the sub-task and the bug name a parent that comes later
            jira.Issue(1, "10", "2", "Broken", """<p>See <a href="https://atlas.example/jira/browse/ABC-3">ABC-3</a> <img src="/jira/secure/attachment/77/shot.png"/></p>""", """
                {"customfield_1":"ABC-3","customfield_2":["com.atlassian.greenhopper.service.sprint.Sprint@1[id=5,rapidViewId=1,state=CLOSED,name=Sprint 1,startDate=x]"],
                 "customfield_3":"0|i0001","customfield_4":{"value":"Major"},"customfield_5":"raw","customfield_6":[{"name":"erika","displayName":"Erika M."},{"name":"ghost","displayName":"Gone Person"}],
                 "duedate":"2020-05-01","fixVersions":[{"name":"1.0"},{"name":"1.1"}],"timespent":5400,"labels":["red","blue"],
                 "priority":{"id":"1","name":"High"},"assignee":{"name":"erika","displayName":"Erika M."},"reporter":{"name":"ghost","displayName":"Gone Person"},
                 "attachment":[{"id":"77","filename":"shot.png","mimeType":"image/png","size":3,"created":"2020-01-03T00:00:00.000+0000","content":"https://atlas.example/jira/secure/attachment/77/shot.png"},
                               {"id":"78","filename":"big.zip","mimeType":"application/zip","size":99999999,"content":"https://atlas.example/jira/secure/attachment/78/big.zip"},
                               {"id":"79","filename":"evil.txt","mimeType":"text/plain","size":1,"content":"https://other.example/evil.txt"}],
                 "issuelinks":[{"id":"900","type":{"name":"Blocks","inward":"is blocked by","outward":"blocks"},"outwardIssue":{"id":"1002","key":"ABC-2"}},
                               {"id":"901","type":{"name":"Relates","inward":"relates to","outward":"relates to"},"inwardIssue":{"id":"5000","key":"XYZ-9"}}]}
                """)["renderedFields"]["customfield_5"] = "<p>one<br/>two</p>";
            jira.Issue(2, "12", "1", "Part", json: """{"parent":{"id":"1001","key":"ABC-1"},"issuelinks":[{"id":"900","type":{"name":"Blocks","inward":"is blocked by","outward":"blocks"},"inwardIssue":{"id":"1001","key":"ABC-1"}}]}""");
            jira.Issue(3, "11", "3", "Big plan", json: """{"security":{"id":"4","name":"Board"}}""");

            jira.Files["/jira/secure/attachment/77/shot.png"] = ([1, 2, 3], "image/png");
            jira.Answers["/jira/rest/api/2/issue/1001/transitions"] = FakeAtlassian.Parse("""{"transitions":[{"id":"5","name":"Finish","to":{"id":"3"}},{"id":"6","name":"Return","to":{"id":"1"}}]}""");
            jira.Answers["/jira/rest/api/2/issue/1001/remotelink"] = FakeAtlassian.Parse("""[{"id":1,"object":{"url":"https://x.example/doc","title":"Doc"}},{"id":2,"object":{"url":"javascript:alert(1)","title":"No"}}]""");
            jira.Answers["/jira/rest/api/2/issue/1001/comment"] = FakeAtlassian.Parse("""
                {"comments":[{"id":"1","author":{"name":"erika","displayName":"Erika M."},"created":"2020-02-01T00:00:00.000+0000","renderedBody":"<p>public</p>"},
                             {"id":"2","author":{"name":"ghost","displayName":"Gone Person"},"created":"2020-02-02T00:00:00.000+0000","renderedBody":"<p>among us</p>"},
                             {"id":"3","author":{"name":"erika"},"created":"2020-02-03T00:00:00.000+0000","renderedBody":"<p>secret</p>","visibility":{"type":"role","value":"Administrators"}}]}
                """);
            jira.Answers["/jira/rest/api/2/comment/2/properties/sd.public.comment"] = FakeAtlassian.Parse("""{"key":"sd.public.comment","value":{"internal":true}}""");

            return jira;
        }

        private static void Succeeded(AtlasJob job)
        {
            Assert.True(job.State == AtlasJobState.Finished, job.Problem?.ToString() + string.Join("", job.Problem?.Arguments ?? []));
            Assert.DoesNotContain(job.Notes, x => x.Key == "note.object");
        }

        [Fact]
        public void IssuesKeepKeyHistoryAndPlace()
        {
            Project();

            var job = AtlasHubFixture.Import("jira", "ABC");

            Succeeded(job);

            using var db = AtlasHubFixture.Open();
            var workspace = db.Workspaces.Single();
            var issues = db.Objects.Include(x => x.Class).Where(x => x.Class.Kind == ObjectKind.Issue).ToDictionary(x => x.Key);

            Assert.Equal(("ABC", "Alphabet"), (workspace.Key, workspace.Name));
            Assert.Equal(["ABC-1", "ABC-2", "ABC-3"], issues.Keys.Order());
            Assert.Equal(["Bug", "Epic", "Sub-task"], issues.Values.Select(x => x.Class.Name).Order());
            Assert.Equal(new DateTime(2020, 1, 2, 2, 4, 5), issues["ABC-1"].Created);
            Assert.Equal(AtlasHubFixture.ErikaId, issues["ABC-1"].CreatorId);
            Assert.Equal(AtlasHubFixture.ErikaId, issues["ABC-1"].AssigneeId);
            Assert.Equal(issues["ABC-3"].Id, issues["ABC-1"].ParentId);
            Assert.Equal(issues["ABC-1"].Id, issues["ABC-2"].ParentId);
            Assert.Equal(["blue", "red"], db.ObjectTags.Where(x => x.ObjectId == issues["ABC-1"].Id).Select(x => x.Name).ToList().Order());

            // the home page came after the issues and took none of their keys
            Assert.NotNull(workspace.HomeId);
            Assert.Equal("ABC-4", db.Objects.Single(x => x.Id == workspace.HomeId).Key);
        }

        [Fact]
        public void NewWorkspaceIsClosedBeforeItExists()
        {
            Project();

            var closed = new List<(Guid Id, bool Exists)>();

            ImportTarget.Close = id =>
            {
                closed.Add((id, CoreHub.WorkspaceManager.GetWorkspace(id) is not null));

                return true;
            };
            AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();

            Assert.Equal([(db.Workspaces.Single().Id, false)], closed);
        }

        [Fact]
        public void WorkspaceThatCannotBeClosedIsNotCreated()
        {
            Project();
            ImportTarget.Close = _ => false;

            Assert.Equal("problem.grant", AtlasHubFixture.Import("jira", "ABC").Problem?.Key);

            using var db = AtlasHubFixture.Open();

            Assert.Empty(db.Workspaces);
            Assert.Empty(db.Objects);
        }

        [Fact]
        public void FieldsBecomeValues()
        {
            Project();

            var job = AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();
            var bug = db.Objects.Single(x => x.Key == "ABC-1");
            var values = db.Values.Include(x => x.Field).Where(x => x.ObjectId == bug.Id).ToDictionary(x => x.Field.Name, x => x.Data);

            Assert.Equal("In Work", values["Status"]);
            Assert.Equal("High", values["Priority"]);
            Assert.Equal("Sprint 1", values["Sprint"]);
            Assert.Equal("Major", values["Severity"]);
            Assert.Equal("1.0;1.1", values["Fix Version/s"]);
            Assert.Equal("1.5", values["Time spent (h)"]);
            Assert.StartsWith("2020-05-01", values["Due Date"]);
            Assert.Equal("Erika Mustermann", values["Reviewers"]);
            Assert.Equal("Reporter: Gone Person; Reviewers: Gone Person", values["Original people"]);
            Assert.Contains("two", ProseText.ToPlainText(values["Steps"]));
            Assert.DoesNotContain("Rank", values.Keys);
            Assert.DoesNotContain("Epic Link", values.Keys);
            Assert.Equal(["1.0", "1.1"], db.Fields.Single(x => x.Name == "Fix Version/s").Options);
            Assert.Contains(job.Notes, x => x.Key == "note.person" && x.Arguments[1] == "ghost");

            // the fields stand in the forms, the state not in the one that creates
            var forms = db.Forms.Include(x => x.Tabs).ThenInclude(x => x.Elements).Where(x => x.ClassId == bug.ClassId).ToDictionary(x => x.FormType, x => x.Tabs.Sum(y => y.Elements.Count));

            Assert.Equal(forms[FormType.Edit] - 1, forms[FormType.Create]);
            Assert.Equal(forms[FormType.Edit], forms[FormType.View]);
        }

        [Fact]
        public void WorkflowShowsWhatIssuesMayDo()
        {
            Project();

            var job = AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();
            var bug = db.Classes.Single(x => x.Name == "Bug");
            var workflow = db.Workflows.Include(x => x.WorkflowStatuses).ThenInclude(x => x.Status).ThenInclude(x => x.Category).Include(x => x.Transitions).ThenInclude(x => x.Source).Single(x => x.ClassId == bug.Id);

            Assert.Equal("Open", workflow.WorkflowStatuses.Single(x => x.IsStart).Status.Name);
            Assert.Equal("Closed", workflow.WorkflowStatuses.Single(x => x.IsEnd).Status.Name);
            Assert.Equal("InProgress", workflow.WorkflowStatuses.Single(x => x.Status.Name == "In Work").Status.Category.Name);
            Assert.Equal(["Finish", "Return"], workflow.Transitions.Where(x => x.Source.Name == "In Work").Select(x => x.Name).Order());

            // no bug is open, so nothing is known about the ways out of there: all of them are
            Assert.Equal(2, workflow.Transitions.Count(x => x.Source.Name == "Open"));
            Assert.Contains(job.Notes, x => x.Key == "note.workflow" && x.Arguments.SequenceEqual(["Bug", "Open"]));
            Assert.Equal(workflow.Transitions.Count, workflow.Transitions.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }

        [Fact]
        public void TextsLeadHere()
        {
            Project();
            AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();
            var bug = db.Objects.Single(x => x.Key == "ABC-1");
            var file = db.Attachments.Single();

            Assert.Contains("/ks/issue/ABC-3", bug.Description);
            Assert.Contains($"/ks/preview?id={file.Id}", bug.Description);
            Assert.Equal([1, 2, 3], file.Content);
            Assert.Equal(new DateTime(2020, 1, 3), file.Created);
        }

        [Fact]
        public void FilesOutOfReachAreNamed()
        {
            var jira = Project();
            var job = AtlasHubFixture.Import("jira", "ABC");

            Assert.Equal(["big.zip", "evil.txt"], job.Notes.Where(x => x.Key == "note.file").Select(x => x.Arguments[0]));

            // the credentials went to the configured host only
            Assert.Equal(["atlas.example Bearer secret"], jira.Credentials);
        }

        [Fact]
        public void CommentsKeepTheirAudience()
        {
            Project();

            var job = AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();
            var comments = db.Comments.OrderBy(x => x.Created).ToList();

            Assert.Equal([CommentVisibility.Public, CommentVisibility.InternalTeam], comments.Select(x => x.Visibility));
            Assert.Equal([AtlasHubFixture.ErikaId, AtlasHubFixture.AdminId], comments.Select(x => x.AuthorId));
            Assert.Contains("Gone Person", ProseText.ToPlainText(comments[1].Content));
            Assert.Equal(1, job.Counts[AtlasCount.Restricted]);
        }

        [Fact]
        public void RestrictedCommentsOnRequestOnly()
        {
            Project();
            AtlasHubFixture.Import("jira", "ABC", restricted: true);

            using var db = AtlasHubFixture.Open();

            Assert.Equal(CommentVisibility.InternalTeam, db.Comments.ToList().Single(x => ProseText.ToPlainText(x.Content).Contains("secret")).Visibility);
        }

        [Fact]
        public void SecurityLevelIsClosed()
        {
            Project();
            AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();
            var epic = db.Objects.Include(x => x.SecurityLevel).Single(x => x.Key == "ABC-3");

            Assert.Equal("Board", epic.SecurityLevel.Name);
            Assert.Empty(epic.SecurityLevel.PermittedGroupIds);

            using (CoreHub.SessionManager.BeginIdentity(AtlasHubFixture.ErikaId))
            {
                Assert.Null(CoreHub.ObjectManager.GetObject(epic.Id));
            }
        }

        [Fact]
        public void LinksBecomeRelations()
        {
            Project();

            var job = AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();
            var keys = db.Objects.ToDictionary(x => x.Id, x => x.Key);
            var blocks = db.ObjectRelations.Single(x => x.TypeKey == RelationType.Blocks);
            var web = db.ObjectRelations.Single(x => x.TypeKey == RelationType.WebLink);

            Assert.Equal(("ABC-1", "ABC-2"), (keys[blocks.SourceObjectId], keys[blocks.TargetObjectId.Value]));
            Assert.Equal("https://x.example/doc", web.TargetUri);
            Assert.Equal(2, db.ObjectRelations.Count());
            Assert.Contains(job.Notes, x => x.Key == "note.links" && x.Arguments[0] == "1");
        }

        [Fact]
        public void SecondRunAddsNothing()
        {
            Project();
            AtlasHubFixture.Import("jira", "ABC");

            int[] Count()
            {
                using var db = AtlasHubFixture.Open();

                return [db.Workspaces.Count(), db.Classes.Count(), db.Fields.Count(), db.Statuses.Count(), db.Transitions.Count(), db.Priorities.Count(), db.SecurityLevels.Count(), db.Objects.Count(), db.Comments.Count(), db.Attachments.Count(), db.ObjectRelations.Count(), db.ObjectTags.Count(), db.ObjectViews.Count(), db.Commits.Count(), db.FormElements.Count()];
            }

            var before = Count();
            var again = AtlasHubFixture.Import("jira", "ABC");
            var update = AtlasHubFixture.Import("jira", "ABC", update: true);

            Succeeded(again);
            Succeeded(update);
            Assert.Equal(before, Count());
            Assert.Equal(3, again.Counts[AtlasCount.Unchanged]);
            Assert.Equal(3, update.Counts[AtlasCount.Unchanged]);
        }

        [Fact]
        public void UpdateTakesChangesOnRequest()
        {
            var jira = Project();

            AtlasHubFixture.Import("jira", "ABC");

            var fields = jira.Issues[0]["fields"];

            fields["summary"] = "Repaired";
            fields["duedate"] = null;
            fields["status"] = FakeAtlassian.Parse("""{"id":"3","name":"Closed","statusCategory":{"key":"done"}}""");
            jira.Issue(4, "10", "1", "New one");

            AtlasHubFixture.Import("jira", "ABC");

            using (var db = AtlasHubFixture.Open())
            {
                Assert.Equal("Broken", db.Objects.Single(x => x.Key == "ABC-1").Summary);

                // the home page holds ABC-4 by now: the issue moves on, and the report says so
                Assert.Equal("ABC-5", db.Objects.Single(x => x.Summary == "New one").Key);
            }

            var job = AtlasHubFixture.Import("jira", "ABC", update: true);

            Succeeded(job);

            using (var db = AtlasHubFixture.Open())
            {
                var bug = db.Objects.Single(x => x.Key == "ABC-1");
                var values = db.Values.Include(x => x.Field).Where(x => x.ObjectId == bug.Id).ToDictionary(x => x.Field.Name, x => x.Data);

                Assert.Equal("Repaired", bug.Summary);
                Assert.Equal("Closed", values["Status"]);
                Assert.True(string.IsNullOrEmpty(values["Due Date"]));
                Assert.Equal(1, job.Counts[AtlasCount.Updated]);
            }
        }

        [Fact]
        public void OtherWorkspaceKeepsTheFormerKeys()
        {
            Project();

            var workspace = new Workspace { Id = Guid.NewGuid(), Key = "OPS", Name = "Operations" };

            CoreHub.WorkspaceManager.Add(workspace);
            CoreHub.ClassManager.Add(new Class { Id = Guid.NewGuid(), Name = "Bug", WorkspaceId = workspace.Id, Kind = ObjectKind.Issue });

            var job = AtlasHubFixture.Import("jira", "ABC", workspaceId: workspace.Id);

            Succeeded(job);

            using var db = AtlasHubFixture.Open();

            Assert.Equal("Broken", CoreHub.ObjectManager.GetObjectByKey("ABC-1").Summary);
            Assert.StartsWith("OPS-", CoreHub.ObjectManager.GetObjectByKey("ABC-1").Key);
            Assert.Contains("Bug (Jira)", db.Classes.Select(x => x.Name));
        }

        [Fact]
        public void TakenKeyIsRefusedBeforeAnythingIsWritten()
        {
            Project();
            CoreHub.WorkspaceManager.Add(new Workspace { Id = Guid.NewGuid(), Key = "ABC", Name = "Mine" });

            var job = AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();

            Assert.Equal((AtlasJobState.Failed, "problem.taken"), (job.State, job.Problem.Key));
            Assert.Empty(db.Classes);
            Assert.Empty(db.Objects);
        }

        [Theory]
        [InlineData("7.13.0", "problem.version")]
        [InlineData("8.0.0", null)]
        [InlineData("10.3.1", null)]
        public void VersionIsChecked(string version, string problem)
        {
            Project().JiraVersion = version;

            Assert.Equal(problem, AtlasHubFixture.Import("jira", "ABC").Problem?.Key);
        }

        [Fact]
        public void BusyServerIsAskedAgain()
        {
            Project().Busy = 3;

            Succeeded(AtlasHubFixture.Import("jira", "ABC"));
        }

        [Fact]
        public void CancelledImportGoesOnLater()
        {
            Project();

            var job = new AtlasJob { OwnerId = AtlasHubFixture.AdminId, Options = new AtlasImportOptions { Connection = "jira", Key = "ABC" } };

            job.Cancel();
            AtlasHub.ImportManager.Run(job);

            Assert.Equal(AtlasJobState.Cancelled, job.State);
            Succeeded(AtlasHubFixture.Import("jira", "ABC"));
        }

        [Fact]
        public void PeopleAreAssignedBySettings()
        {
            Project();
            AtlasHub.Settings.Users["ghost"] = "erika";
            AtlasHub.Settings.Users["erika"] = "";
            AtlasHubFixture.Import("jira", "ABC");

            using var db = AtlasHubFixture.Open();
            var bug = db.Objects.Single(x => x.Key == "ABC-1");

            Assert.Null(bug.AssigneeId);
            Assert.Equal("Erika Mustermann", db.Values.Include(x => x.Field).Single(x => x.ObjectId == bug.Id && x.Field.Name == "Reporter").Data);
        }

        /// <summary>
        /// The switches of the form arrive as booleans, those of other clients as text.
        /// </summary>
        [Theory]
        [InlineData("""{"source":"x","update":true,"attachments":false}""", true, false)]
        [InlineData("""{"source":"x","update":"true","attachments":"false"}""", true, false)]
        [InlineData("""{"source":"x","update":null}""", false, false)]
        public void SwitchesOfTheFormAreRead(string json, bool update, bool attachments)
        {
            var payload = JsonSerializer.Deserialize<global::KleeneStar.Import.Atlas.WWW.Api._1_.Atlas.Index.Payload>(json, JsonApi.JsonOptions);

            Assert.Equal("x", payload.Source);
            Assert.Equal(update, global::KleeneStar.Import.Atlas.WWW.Api._1_.Atlas.Index.IsSet(payload.Update));
            Assert.Equal(attachments, global::KleeneStar.Import.Atlas.WWW.Api._1_.Atlas.Index.IsSet(payload.Attachments));
        }

        /// <summary>
        /// Whatever is created while an import runs, such as the home page the server adds at its
        /// start, does not take the number of an issue still to come.
        /// </summary>
        [Fact]
        public void NumbersOfTheSourceStayReserved()
        {
            var jira = Project();
            var next = new List<string>();

            jira.Asked = path =>
            {
                if (path.EndsWith("/issue/1001/comment"))
                {
                    next.Add(CoreHub.ObjectManager.NextObjectKey(CoreHub.WorkspaceManager.GetWorkspaceByKey("ABC").Id));
                }
            };

            var job = AtlasHubFixture.Import("jira", "ABC");

            Succeeded(job);
            Assert.Equal(["ABC-4"], next);
        }

        [Fact]
        public void SourcesAreListed()
        {
            Project();

            Assert.Equal(["ABC", "XYZ"], AtlasHub.ImportManager.GetSources().Where(x => x.Connection == "jira").Select(x => x.Key));
        }
    }
}
