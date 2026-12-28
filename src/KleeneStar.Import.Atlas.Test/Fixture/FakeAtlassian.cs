using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Web;

namespace KleeneStar.Import.Atlas.Test.Fixture
{
    /// <summary>
    /// A Jira at <c>https://atlas.example/jira</c> and a Confluence at <c>…/wiki</c> that answer
    /// from memory, as far as the import asks them.
    /// </summary>
    internal sealed class FakeAtlassian : HttpMessageHandler
    {
        public string JiraVersion { get; set; } = "8.5.4";

        public string WikiVersion { get; set; } = "7.19.0-wrong-until-set";

        /// <summary>The requests as path and query.</summary>
        public List<string> Requests { get; } = [];

        /// <summary>The credentials sent per host.</summary>
        public HashSet<string> Credentials { get; } = [];

        /// <summary>How many of the next requests are refused as too many.</summary>
        public int Busy { get; set; }

        /// <summary>
        /// Gets or sets what happens when an address is asked for, to do something during an import.
        /// </summary>
        public Action<string> Asked { get; set; }

        public JsonArray Issues { get; } = [];

        public JsonArray Contents { get; } = [];

        /// <summary>Answers by path, which win over the ones made up here.</summary>
        public Dictionary<string, JsonNode> Answers { get; } = [];

        public Dictionary<string, (byte[] Content, string Type)> Files { get; } = [];

        public static JsonObject Person(string name, string display) => new() { ["name"] = name, ["username"] = name, ["displayName"] = display };

        public static JsonNode Parse(string json) => JsonNode.Parse(json);

        /// <summary>
        /// Adds an issue of project ABC.
        /// </summary>
        public JsonObject Issue(int number, string type, string status, string summary, string description = "", string json = null)
        {
            var fields = json is null ? [] : Parse(json).AsObject();
            var names = new Dictionary<string, (string Name, string Category)> { ["1"] = ("Open", "new"), ["2"] = ("In Work", "indeterminate"), ["3"] = ("Closed", "done") };
            var rendered = new JsonObject { ["description"] = description };

            fields["summary"] = summary;
            fields["issuetype"] = new JsonObject { ["id"] = type, ["name"] = type == "10" ? "Bug" : type == "11" ? "Epic" : "Sub-task", ["subtask"] = type == "12" };
            fields["status"] = new JsonObject { ["id"] = status, ["name"] = names[status].Name, ["statusCategory"] = new JsonObject { ["key"] = names[status].Category } };
            fields["created"] ??= "2020-01-02T03:04:05.000+0100";
            fields["updated"] ??= "2021-01-02T03:04:05.000+0000";
            fields["creator"] ??= Person("erika", "Erika M.");

            var issue = new JsonObject { ["id"] = (1000 + number).ToString(), ["key"] = $"ABC-{number}", ["fields"] = fields, ["renderedFields"] = rendered };

            Issues.Add((JsonNode)issue);

            return issue;
        }

        /// <summary>
        /// Adds a page or blog post of space DOC.
        /// </summary>
        public JsonObject Page(string id, string title, string storage, string[] ancestors = null, int readers = 0, string type = "page")
        {
            var page = new JsonObject
            {
                ["id"] = id,
                ["type"] = type,
                ["title"] = title,
                ["ancestors"] = new JsonArray([.. (ancestors ?? []).Select(x => (JsonNode)new JsonObject { ["id"] = x })]),
                ["history"] = new JsonObject { ["createdBy"] = Person("erika", "Erika M."), ["createdDate"] = "2019-05-06T07:08:09.000Z" },
                ["version"] = new JsonObject { ["when"] = "2019-06-06T07:08:09.000Z", ["number"] = 3 },
                ["metadata"] = new JsonObject { ["labels"] = new JsonObject { ["results"] = new JsonArray(new JsonObject { ["name"] = "guide" }) } },
                ["restrictions"] = new JsonObject
                {
                    ["read"] = new JsonObject
                    {
                        ["restrictions"] = new JsonObject
                        {
                            ["user"] = new JsonObject { ["size"] = readers, ["results"] = new JsonArray() },
                            ["group"] = new JsonObject { ["size"] = 0, ["results"] = new JsonArray() }
                        }
                    }
                },
                ["body"] = new JsonObject { ["storage"] = new JsonObject { ["value"] = storage } }
            };

            Contents.Add((JsonNode)page);

            return page;
        }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Answer(request);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(Answer(request));
        }

        private HttpResponseMessage Answer(HttpRequestMessage request)
        {
            var uri = request.RequestUri;
            var path = uri.AbsolutePath;
            var query = HttpUtility.ParseQueryString(uri.Query);

            Assert.Equal(HttpMethod.Get, request.Method);
            Requests.Add(HttpUtility.UrlDecode(uri.PathAndQuery));
            Asked?.Invoke(path);
            Credentials.Add($"{uri.Host} {request.Headers.Authorization}");

            if (Busy > 0)
            {
                Busy--;

                return new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { { "Retry-After", "0" } } };
            }

            if (Files.TryGetValue(path, out var file))
            {
                var content = new ByteArrayContent(file.Content);

                content.Headers.ContentType = new(file.Type);

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
            }

            if (path == "/wiki/rest/applinks/1.0/manifest")
            {
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"<manifest><id>x</id><typeId>confluence</typeId><version>{WikiVersion}</version></manifest>", Encoding.UTF8, "application/xml") };
            }

            var answer = Answers.TryGetValue(path, out var fixedAnswer) ? fixedAnswer : path.StartsWith("/jira/") ? Jira(path[6..], query) : Wiki(path[6..], query);

            return answer is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") };
        }

        private JsonNode Jira(string path, System.Collections.Specialized.NameValueCollection query)
        {
            const string statuses = """[{"id":"1","name":"Open","statusCategory":{"key":"new"}},{"id":"2","name":"In Work","statusCategory":{"key":"indeterminate"}},{"id":"3","name":"Closed","statusCategory":{"key":"done"}}]""";

            return path switch
            {
                "rest/api/2/serverInfo" => new JsonObject { ["version"] = JiraVersion, ["deploymentType"] = "Server" },
                "rest/api/2/project" => Parse("""[{"key":"ABC","name":"Alphabet"},{"key":"XYZ","name":"Other"}]"""),
                "rest/api/2/project/ABC" => Parse("""{"key":"ABC","name":"Alphabet","description":"Letters","projectTypeKey":"service_desk"}"""),
                "rest/api/2/project/ABC/statuses" => Parse($$"""[{"id":"10","name":"Bug","statuses":{{statuses}}},{"id":"11","name":"Epic","statuses":{{statuses}}},{"id":"12","name":"Sub-task","subtask":true,"statuses":{{statuses}}}]"""),
                "rest/api/2/priority" => Parse("""[{"id":"1","name":"High"},{"id":"2","name":"Low"}]"""),
                "rest/api/2/field" => Parse("""
                    [{"id":"summary","name":"Summary"},{"id":"duedate","name":"Due Date","schema":{"type":"date","system":"duedate"}},
                     {"id":"fixVersions","name":"Fix Version/s","schema":{"type":"array","items":"version","system":"fixVersions"}},
                     {"id":"timespent","name":"Time Spent","schema":{"type":"number"}},
                     {"id":"customfield_1","name":"Epic Link","schema":{"type":"any","custom":"com.pyxis.greenhopper.jira:gh-epic-link"}},
                     {"id":"customfield_2","name":"Sprint","schema":{"type":"array","items":"string","custom":"com.pyxis.greenhopper.jira:gh-sprint"}},
                     {"id":"customfield_3","name":"Rank","schema":{"type":"any","custom":"com.pyxis.greenhopper.jira:gh-lexo-rank"}},
                     {"id":"customfield_4","name":"Severity","schema":{"type":"option","custom":"com.atlassian.jira.plugin.system.customfieldtypes:select"}},
                     {"id":"customfield_5","name":"Steps","schema":{"type":"string","custom":"com.atlassian.jira.plugin.system.customfieldtypes:textarea"}},
                     {"id":"customfield_6","name":"Reviewers","schema":{"type":"array","items":"user","custom":"com.atlassian.jira.plugin.system.customfieldtypes:multiuserpicker"}}]
                    """),
                "rest/api/2/search" => Search(query),
                _ => null
            };
        }

        private JsonNode Search(System.Collections.Specialized.NameValueCollection query)
        {
            var jql = query["jql"];
            var found = Issues.AsEnumerable();

            foreach (var (pattern, member) in new[] { (@"issuetype = (\d+)", "issuetype"), (@"status = (\d+)", "status") })
            {
                if (Regex.Match(jql, pattern) is { Success: true } match)
                {
                    found = found.Where(x => x["fields"][member]["id"].ToString() == match.Groups[1].Value);
                }
            }

            found = jql.EndsWith("DESC") ? found.Reverse() : found;

            var list = found.ToList();

            return new JsonObject
            {
                ["total"] = list.Count,
                ["issues"] = new JsonArray([.. list.Skip(int.Parse(query["startAt"] ?? "0")).Take(int.Parse(query["maxResults"])).Select(x => x.DeepClone())])
            };
        }

        private JsonNode Wiki(string path, System.Collections.Specialized.NameValueCollection query)
        {
            if (path == "rest/api/space/DOC")
            {
                return Parse("""{"key":"DOC","name":"Documentation","homepage":{"id":"1"}}""");
            }

            if (path == "rest/api/content")
            {
                return Paged(Contents.Where(x => x["type"].ToString() == query["type"]), query, "body");
            }

            if (Regex.Match(path, @"^rest/api/content/(\d+)$") is { Success: true } page)
            {
                return Contents.FirstOrDefault(x => x["id"].ToString() == page.Groups[1].Value)?.DeepClone();
            }

            return null;
        }

        /// <summary>
        /// Answers a page of a list, one entry shorter than asked for, as a server with a lower
        /// limit does.
        /// </summary>
        public static JsonNode Paged(IEnumerable<JsonNode> items, System.Collections.Specialized.NameValueCollection query, string without)
        {
            var start = int.Parse(query["start"]);
            var all = items.ToList();
            var part = all.Skip(start).Take(Math.Max(1, int.Parse(query["limit"]) - 1)).Select(x => x.DeepClone().AsObject()).ToList();

            part.ForEach(x => x.Remove(without));

            return new JsonObject
            {
                ["results"] = new JsonArray([.. part]),
                ["_links"] = start + part.Count < all.Count ? new JsonObject { ["next"] = "/rest/api/content?more" } : new JsonObject()
            };
        }
    }
}
