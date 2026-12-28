using KleeneStar.Core;
using KleeneStar.Import.Atlas.Test.Fixture;
using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Import.Atlas.WebBackup;
using KleeneStar.Model.Entities;
using Microsoft.EntityFrameworkCore;

namespace KleeneStar.Import.Atlas.Test.WebBackup
{
    /// <summary>
    /// Tests the import of a project from a backup of Jira. The backup is modelled on the tables
    /// Jira documents for its own project import.
    /// </summary>
    [Collection("NonParallelTests")]
    public sealed class UnitTestJiraBackup : IDisposable
    {
        private const string Entities = """
            <?xml version="1.0" encoding="UTF-8"?>
            <entity-engine-xml>
                <Action id="1" issue="1001" author="JIRAUSER1" type="comment" created="2020-02-01 01:00:00.0"><body><![CDATA[*public*]]></body></Action>
                <Action id="2" issue="1001" author="ghost" type="comment" body="among us" created="2020-02-02 01:00:00.0"/>
                <Action id="3" issue="1001" author="JIRAUSER1" type="comment" body="secret" rolelevel="10002" created="2020-02-03 01:00:00.0"/>
                <Action id="9" issue="7001" author="JIRAUSER1" type="comment" body="of another project" created="2020-02-03 01:00:00.0"/>
                <ApplicationUser id="1" userKey="JIRAUSER1" lowerUserName="erika"/>
                <Component id="50" project="10" name="Engine"/>
                <CustomField id="1" customfieldtypekey="com.pyxis.greenhopper.jira:gh-sprint" name="Sprint"/>
                <CustomField id="2" customfieldtypekey="com.atlassian.jira.plugin.system.customfieldtypes:select" name="Severity"/>
                <CustomField id="3" customfieldtypekey="com.atlassian.jira.plugin.system.customfieldtypes:textarea" name="Steps"/>
                <CustomField id="4" customfieldtypekey="com.atlassian.jira.plugin.system.customfieldtypes:multiuserpicker" name="Reviewers"/>
                <CustomField id="5" customfieldtypekey="com.atlassian.jira.plugin.system.customfieldtypes:float" name="Points"/>
                <CustomField id="6" customfieldtypekey="com.atlassian.jira.plugin.system.customfieldtypes:cascadingselect" name="Place"/>
                <CustomField id="7" customfieldtypekey="com.atlassian.jira.plugin.system.customfieldtypes:labels" name="Themes"/>
                <CustomField id="8" customfieldtypekey="com.pyxis.greenhopper.jira:gh-lexo-rank" name="Rank"/>
                <CustomFieldOption id="300" customfield="2" value="Major"/>
                <CustomFieldOption id="301" customfield="6" value="Europe"/>
                <CustomFieldOption id="302" customfield="6" parentoptionid="301" value="Berlin"/>
                <CustomFieldValue id="1" issue="1001" customfield="1" stringvalue="5"/>
                <CustomFieldValue id="2" issue="1001" customfield="2" stringvalue="300"/>
                <CustomFieldValue id="3" issue="1001" customfield="3"><textvalue><![CDATA[# one
            # two]]></textvalue></CustomFieldValue>
                <CustomFieldValue id="4" issue="1001" customfield="4" stringvalue="JIRAUSER1"/>
                <CustomFieldValue id="5" issue="1001" customfield="4" stringvalue="ghost"/>
                <CustomFieldValue id="6" issue="1001" customfield="5" numbervalue="3.5"/>
                <CustomFieldValue id="7" issue="1001" customfield="6" stringvalue="301"/>
                <CustomFieldValue id="8" issue="1001" customfield="6" parentkey="301" stringvalue="302"/>
                <CustomFieldValue id="9" issue="1001" customfield="8" stringvalue="0|i0001"/>
                <EntityProperty id="1" entityName="sd.comment.property" entityId="2" key="sd.public.comment" value="{&quot;internal&quot;: true}"/>
                <EntityProperty id="2" entityName="sd.comment.property" entityId="1" key="sd.public.comment" value="{&quot;internal&quot;: false}"/>
                <FileAttachment id="77" issue="1001" mimetype="image/png" filename="shot.png" created="2020-01-03 01:00:00.0" filesize="3" author="JIRAUSER1"/>
                <FileAttachment id="78" issue="1001" mimetype="text/plain" filename="lost.txt" created="2020-01-03 01:00:00.0" filesize="3" author="JIRAUSER1"/>
                <Issue id="1001" key="ABC-1" number="1" project="10" reporter="ghost" assignee="JIRAUSER1" creator="JIRAUSER1" type="10" summary="Broken &#x1c;" priority="1" status="2" resolution="1" created="2020-01-02 03:04:05.0" updated="2020-01-02 03:04:05.0" duedate="2020-05-01 00:00:00.0" timespent="5400" environment="raw">
                    <description><![CDATA[See ABC-3 and [docs|https://jira.example/browse/ABC-2] !shot.png! by [~erika]]]></description>
                </Issue>
                <Issue id="1002" key="ABC-2" number="2" project="10" type="12" summary="Part" status="1" created="2020-01-02 03:04:05.0"/>
                <Issue id="1003" number="3" project="10" type="11" summary="Big plan" status="3" security="4" created="2020-01-02 03:04:05.0"/>
                <Issue id="7001" key="XYZ-9" number="9" project="20" type="10" summary="Elsewhere" status="1" created="2020-01-02 03:04:05.0"/>
                <IssueLink id="900" linktype="1" source="1001" destination="1002"/>
                <IssueLink id="901" linktype="2" source="1001" destination="1002"/>
                <IssueLink id="902" linktype="3" source="1003" destination="1001"/>
                <IssueLink id="903" linktype="1" source="7001" destination="1001"/>
                <IssueLinkType id="1" linkname="Blocks" inward="is blocked by" outward="blocks"/>
                <IssueLinkType id="2" linkname="jira_subtask_link" inward="i" outward="o" style="jira_subtask"/>
                <IssueLinkType id="3" linkname="Epic-Story Link" inward="i" outward="o" style="jira_gh_epic_story"/>
                <IssueType id="10" name="Bug"/>
                <IssueType id="11" name="Epic"/>
                <IssueType id="12" name="Sub-task" style="jira_subtask"/>
                <Label id="1" issue="1001" label="red"/>
                <Label id="2" issue="1001" label="blue" fieldid="7"/>
                <NodeAssociation sourceNodeId="10" sourceNodeEntity="Project" sinkNodeId="60" sinkNodeEntity="WorkflowScheme" associationType="ProjectScheme"/>
                <NodeAssociation sourceNodeId="1001" sourceNodeEntity="Issue" sinkNodeId="50" sinkNodeEntity="Component" associationType="IssueComponent"/>
                <NodeAssociation sourceNodeId="1001" sourceNodeEntity="Issue" sinkNodeId="70" sinkNodeEntity="Version" associationType="IssueFixVersion"/>
                <OSPropertyEntry id="1" entityName="jira.properties" entityId="1" propertyKey="jira.baseurl" type="5"/>
                <OSPropertyEntry id="2" entityName="jira.properties" entityId="1" propertyKey="jira.version.patched" type="5"/>
                <OSPropertyString id="1" value="https://jira.example"/>
                <OSPropertyString id="2" value="822006"/>
                <Priority id="1" sequence="1" name="High"/>
                <Project id="10" key="ABC" originalkey="OLD" name="Alphabet" projecttype="service_desk"/>
                <Project id="20" key="XYZ" name="Other"/>
                <RemoteIssueLink id="1" issueid="1001" url="https://x.example/doc" title="Doc"/>
                <Resolution id="1" name="Fixed"/>
                <SchemeIssueSecurityLevels id="4" scheme="1" name="Board"/>
                <Status id="1" name="Open" statuscategory="2"/>
                <Status id="2" name="In Work" statuscategory="4"/>
                <Status id="3" name="Closed" statuscategory="3"/>
                <User id="1" directoryId="1" userName="erika" lowerUserName="erika" active="1" displayName="Erika M." emailAddress="erika@example.com" credential="{PKCS5S2}hash"/>
                <Version id="70" project="10" name="1.0"/>
                <Workflow id="1" name="Mine"><descriptor><![CDATA[<?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE workflow PUBLIC "-//OpenSymphony Group//DTD OSWorkflow 2.8//EN" "http://www.opensymphony.com/osworkflow/workflow_2_8.dtd">
            <workflow>
              <global-actions><action id="9" name="Close"><results><unconditional-result old-status="x" status="x" step="3"/></results></action></global-actions>
              <common-actions><action id="5" name="Return"><results><unconditional-result old-status="x" status="x" step="1"/></results></action></common-actions>
              <steps>
                <step id="1" name="Open"><meta name="jira.status.id">1</meta><actions><action id="4" name="Start"><results><unconditional-result step="2"/></results></action></actions></step>
                <step id="2" name="In Work"><meta name="jira.status.id">2</meta><actions><common-action id="5"/></actions></step>
                <step id="3" name="Closed"><meta name="jira.status.id">3</meta></step>
              </steps>
            </workflow>]]></descriptor></Workflow>
                <WorkflowSchemeEntity id="1" scheme="60" workflow="Mine" issuetype="0"/>
            </entity-engine-xml>
            """;

        private const string Boards = """
            <?xml version="1.0" encoding="UTF-8"?>
            <backup xmlns="http://www.atlassian.com/ao" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
              <table name="AO_60DB71_SPRINT"><column name="ID"/></table>
              <data tableName="AO_1_OTHER"><column name="ID"/><row><integer>5</integer></row></data>
              <data tableName="AO_60DB71_SPRINT"><column name="CLOSED"/><column name="GOAL"/><column name="ID"/><column name="NAME"/>
                <row><boolean>false</boolean><string xsi:nil="true"/><integer>5</integer><string>Sprint 1</string></row>
              </data>
            </backup>
            """;

        private readonly BackupFolder _folder = new();
        private readonly FakeAtlassian _jira;

        /// <summary>
        /// Initializes a new instance of the class: a backup with the attachments beside it.
        /// </summary>
        public UnitTestJiraBackup()
        {
            _jira = AtlasHubFixture.Initialize(Guid.NewGuid().ToString());
            _folder.Zip("jira.zip", ("entities.xml", Entities), ("activeobjects.xml", Boards));
            _folder.File("attachments/OLD/10000/OLD-1/77", "png");
            _folder.File("attachments/OLD/10000/OLD-1/thumbs/_thumb_77.png", "small");
            AtlasHub.Settings.Connections["jira"] = new AtlasConnection { Name = "jira", Product = AtlasProduct.Jira, Backup = _folder.Path, TimeZone = "Europe/Berlin" };
        }

        /// <summary>
        /// Removes the backup.
        /// </summary>
        public void Dispose()
        {
            _folder.Dispose();
        }

        private static AtlasJob Import(bool restricted = false, bool update = false, string backup = "jira.zip", string key = "ABC")
        {
            var job = new AtlasJob
            {
                OwnerId = AtlasHubFixture.AdminId,
                Options = new AtlasImportOptions { Connection = "jira", Backup = backup, Key = key, RestrictedComments = restricted, Update = update }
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
        public void BackupsAreOffered()
        {
            Assert.Equal([("ABC", "Alphabet", "jira.zip"), ("XYZ", "Other", "jira.zip")], AtlasHub.ImportManager.GetSources().Select(x => (x.Key, x.Name, x.Backup)));
            Assert.Equal((true, "test.backup"), AtlasHub.ImportManager.TestBackups(AtlasHub.Settings.Connections["jira"]).Select(x => (x.Usable, x.Note.Key)).Single());
        }

        [Fact]
        public void IssuesArriveWithTheirFields()
        {
            var job = Import();

            Succeeded(job);

            using var db = AtlasHubFixture.Open();
            var issues = db.Objects.Include(x => x.Class).Where(x => x.Class.Kind == ObjectKind.Issue).ToDictionary(x => x.Key);
            var bug = issues["ABC-1"];
            var values = db.Values.Include(x => x.Field).Where(x => x.ObjectId == bug.Id).ToDictionary(x => x.Field.Name, x => x.Data);

            Assert.Equal(["ABC-1", "ABC-2", "ABC-3"], issues.Keys.Order());
            Assert.Equal("Broken", bug.Summary.Trim());
            Assert.Equal(new DateTime(2020, 1, 2, 2, 4, 5), bug.Created);
            Assert.Equal((AtlasHubFixture.ErikaId, AtlasHubFixture.ErikaId), (bug.CreatorId, bug.AssigneeId));
            Assert.Equal(issues["ABC-3"].Id, bug.ParentId);
            Assert.Equal(bug.Id, issues["ABC-2"].ParentId);
            Assert.NotNull(issues["ABC-3"].SecurityLevelId);
            Assert.Null(bug.SecurityLevelId);
            Assert.Equal(["red"], db.ObjectTags.Where(x => x.ObjectId == bug.Id).Select(x => x.Name));

            Assert.Equal("In Work", values["Status"]);
            Assert.Equal("High", values["Priority"]);
            Assert.Equal("Fixed", values["Resolution"]);
            Assert.Equal("Sprint 1", values["Sprint"]);
            Assert.Equal("Major", values["Severity"]);
            Assert.Contains("\"ol\"", values["Steps"]);
            Assert.Equal("Erika Mustermann", values["Reviewers"]);
            Assert.Equal("3.5", values["Points"]);
            Assert.Equal("Europe / Berlin", values["Place"]);
            Assert.Equal("blue", values["Themes"]);
            Assert.Equal("Engine", values["Component/s"]);
            Assert.Equal("1.0", values["Fix Version/s"]);
            Assert.Equal("1.5", values["Time spent (h)"]);
            Assert.StartsWith("2020-05-01", values["Due Date"]);
            Assert.Equal("Reporter: ghost; Reviewers: ghost", values["Original people"]);
            Assert.DoesNotContain("Rank", values.Keys);
        }

        [Fact]
        public void TextsAreReadAsMarkup()
        {
            Import();

            var text = CoreHub.ObjectManager.GetObjectByKey("ABC-1").Description;

            Assert.Contains("/ks/issue/ABC-3", text);
            Assert.Contains("/ks/issue/ABC-2", text);
            Assert.Contains("/ks/preview?id=" + AtlasId.Of("jira", "attachment", "77"), text);
            Assert.Contains("@Erika M.", text);
        }

        [Fact]
        public void WorkflowComesFromItsDescription()
        {
            var job = Import();

            Assert.DoesNotContain(job.Notes, x => x.Key == "note.workflow");

            using var db = AtlasHubFixture.Open();
            var bug = db.Classes.Single(x => x.Name == "Bug");
            var workflow = db.Workflows.Include(x => x.Transitions).ThenInclude(x => x.Source).Include(x => x.Transitions).ThenInclude(x => x.Target).Single(x => x.ClassId == bug.Id);

            Assert.Equal(["In Work > Closed", "In Work > Open", "Open > Closed", "Open > In Work"], workflow.Transitions.Select(x => $"{x.Source.Name} > {x.Target.Name}").Order());
            Assert.Contains("Start", workflow.Transitions.Select(x => x.Name));
        }

        [Fact]
        public void CommentsAndFilesArrive()
        {
            var job = Import(restricted: true);

            using var db = AtlasHubFixture.Open();
            var comments = db.Comments.OrderBy(x => x.Created).ToList();

            Assert.Equal([CommentVisibility.Public, CommentVisibility.InternalTeam, CommentVisibility.InternalTeam], comments.Select(x => x.Visibility));
            Assert.Contains("\"bold\"", comments[0].Content);
            Assert.Equal(new DateTime(2020, 2, 1, 0, 0, 0), comments[0].Created);
            Assert.Equal("png", System.Text.Encoding.UTF8.GetString(db.Attachments.Single().Content));
            Assert.Contains(job.Notes, x => x.Key == "note.file" && x.Arguments[0] == "lost.txt");
            Assert.DoesNotContain(job.Notes, x => x.Key == "note.nofiles");
            Assert.Equal(["https://x.example/doc"], db.ObjectRelations.Where(x => x.TargetUri != null).Select(x => x.TargetUri));
            Assert.Single(db.ObjectRelations.Where(x => x.TargetObjectId != null));
        }

        [Fact]
        public void RestrictedCommentsAreLeftOut()
        {
            var job = Import();

            using var db = AtlasHubFixture.Open();

            Assert.Equal(2, db.Comments.Count());
            Assert.Equal(1, job.Counts[AtlasCount.Restricted]);
        }

        /// <summary>
        /// A service project whose backup says about no comment whether customers read it.
        /// </summary>
        [Fact]
        public void UnknownVisibilityCountsAsInternal()
        {
            _folder.Zip("silent.zip", ("entities.xml", Entities.Replace("sd.public.comment", "other")));

            var job = Import(backup: "silent.zip");

            using var db = AtlasHubFixture.Open();

            Assert.Equal(2, db.Comments.Count());
            Assert.All(db.Comments, x => Assert.Equal(CommentVisibility.InternalTeam, x.Visibility));
            Assert.Contains(job.Notes, x => x.Key == "note.internal");
        }

        /// <summary>
        /// The ids are those of the running Jira, so the one goes on where the other stopped.
        /// </summary>
        [Fact]
        public void RunningJiraAndBackupMeet()
        {
            AtlasHub.Settings.Connections["jira"].Url = "https://atlas.example/jira";
            AtlasHub.Settings.Connections["jira"].AccessToken = "secret";
            _jira.Issue(1, "10", "2", "Broken there", json: """{"attachment":[{"id":"77","filename":"shot.png","mimeType":"image/png","size":3,"created":"2020-01-03T00:00:00.000+0000","content":"https://atlas.example/jira/secure/attachment/77/shot.png"}]}""");
            _jira.Files["/jira/secure/attachment/77/shot.png"] = ([1, 2, 3], "image/png");

            Succeeded(AtlasHubFixture.Import("jira", "ABC"));

            var job = Import(update: true);

            Succeeded(job);

            using var db = AtlasHubFixture.Open();

            Assert.Equal((1, 2), (job.Counts[AtlasCount.Updated], job.Counts[AtlasCount.Created]));
            Assert.Single(db.Workspaces);
            Assert.Single(db.Attachments);
            Assert.Equal("Broken", db.Objects.Single(x => x.Key == "ABC-1").Summary.Trim());
        }

        [Fact]
        public void SecondRunAddsNothing()
        {
            Import();

            var job = Import();

            Assert.Equal(3, job.Counts[AtlasCount.Unchanged]);
            Assert.False(job.Counts.ContainsKey(AtlasCount.Created));
            Assert.False(job.Counts.ContainsKey(AtlasCount.Comments));
            Assert.False(job.Counts.ContainsKey(AtlasCount.Attachments));
        }

        [Fact]
        public void MissingFilesAreNamedOnce()
        {
            Directory.Delete(Path.Combine(_folder.Path, "attachments"), true);

            var job = Import();

            Succeeded(job);
            Assert.Single(job.Notes, x => x.Key == "note.nofiles");
            Assert.DoesNotContain(job.Notes, x => x.Key == "note.file");
        }

        [Theory]
        [InlineData("822006", "713000", "problem.version")]
        [InlineData("https://jira.example", "https://team.atlassian.net", "problem.cloud")]
        [InlineData("entity-engine-xml", "hibernate-generic", "problem.backupkind")]
        [InlineData("</entity-engine-xml>", "", "problem.damaged")]
        [InlineData("key=\"ABC\"", "key=\"DEF\"", "problem.notfound")]
        public void UnfitBackupIsRefusedBeforeAnythingIsWritten(string part, string other, string problem)
        {
            _folder.Zip("other.zip", ("entities.xml", Entities.Replace(part, other)));

            Assert.Equal(problem, Import(backup: "other.zip").Problem?.Key);

            using var db = AtlasHubFixture.Open();

            Assert.Empty(db.Workspaces);

            if (problem != "problem.notfound")
            {
                Assert.Contains(AtlasHub.ImportManager.TestBackups(AtlasHub.Settings.Connections["jira"]), x => !x.Usable && x.Note.Key == problem);
            }
        }

        /// <summary>
        /// Only the files of the folder the operator named are backups.
        /// </summary>
        [Theory]
        [InlineData("none.zip")]
        [InlineData("../jira.zip")]
        [InlineData("attachments/OLD/10000/OLD-1/77")]
        public void OtherFilesAreNoBackup(string name)
        {
            Assert.Equal("problem.nofile", Import(backup: name).Problem?.Key);
        }

        [Fact]
        public void FileThatIsNoArchiveIsRefused()
        {
            _folder.File("text.zip", "no archive");
            _folder.Zip("empty.zip", ("readme.txt", "x"));

            Assert.Equal("problem.damaged", Import(backup: "text.zip").Problem?.Key);
            Assert.Equal("problem.nobackup", Import(backup: "empty.zip").Problem?.Key);
        }

        [Fact]
        public void UnknownZoneIsRefused()
        {
            AtlasHub.Settings.Connections["jira"].TimeZone = "Nowhere";

            Assert.Equal("problem.timezone", Import().Problem?.Key);
        }

        /// <summary>
        /// A backup holds the password hashes of everybody; they are not even read.
        /// </summary>
        [Fact]
        public void CredentialsAreNotRead()
        {
            using var archive = new BackupArchive(Path.Combine(_folder.Path, "jira.zip"), default);
            using var xml = archive.Open("User:id userName");
            var user = xml.Next();

            Assert.Equal("erika", user["userName"]);
            Assert.Null(user["credential"]);

            var code = string.Concat(Directory.GetFiles(Path.Combine(AtlasSource(), "WebBackup"), "*.cs").Select(File.ReadAllText));

            Assert.DoesNotContain("credential\"", code);
            Assert.DoesNotMatch(@"""(?:Internal)?User:[^""]*credential", code);
        }

        private static string AtlasSource([System.Runtime.CompilerServices.CallerFilePath] string path = null)
        {
            return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), "..", "..", "KleeneStar.Import.Atlas"));
        }
    }
}
