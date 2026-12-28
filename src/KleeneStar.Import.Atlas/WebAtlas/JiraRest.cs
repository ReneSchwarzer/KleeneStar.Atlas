using KleeneStar.Import.Atlas.WebMarkup;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Reads a project from a running Jira.
    /// </summary>
    internal sealed class JiraRest : IJiraSource
    {
        private readonly AtlasClient _client;
        private readonly AtlasSettings _settings;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="client">The client, which this source closes.</param>
        /// <param name="settings">The settings.</param>
        public JiraRest(AtlasClient client, AtlasSettings settings)
        {
            _client = client;
            _settings = settings;
        }

        /// <summary>
        /// Gets the address of the installation.
        /// </summary>
        public AtlasSite Site => _client.Site;

        /// <summary>
        /// Gets a value indicating whether the source holds the contents of files at all.
        /// </summary>
        public bool HasFiles => true;

        /// <summary>
        /// Returns the project.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The project.</returns>
        /// <exception cref="AtlasException">There is none.</exception>
        public JsonElement Project(string key)
        {
            return _client.Get($"rest/api/2/project/{Uri.EscapeDataString(key)}");
        }

        /// <summary>
        /// Lists the issue types of the project with their statuses.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The types.</returns>
        public JsonElement Types(string projectKey)
        {
            return _client.Get($"rest/api/2/project/{Uri.EscapeDataString(projectKey)}/statuses");
        }

        /// <summary>
        /// Lists the priorities.
        /// </summary>
        /// <returns>The priorities in their order.</returns>
        public JsonElement Priorities()
        {
            return _client.Get("rest/api/2/priority");
        }

        /// <summary>
        /// Lists the fields.
        /// </summary>
        /// <returns>The definitions.</returns>
        public JsonElement Fields()
        {
            return _client.Get("rest/api/2/field");
        }

        /// <summary>
        /// Returns the highest number an issue of the project has.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The number, 0 without an issue.</returns>
        public int Highest(string projectKey)
        {
            var jql = Uri.EscapeDataString($"project = \"{projectKey}\" ORDER BY key DESC");
            var key = _client.Get($"rest/api/2/search?jql={jql}&startAt=0&maxResults=1&fields=summary").Entries("issues").Select(x => x.Text("key")).FirstOrDefault();

            return int.TryParse(key?.Split('-')[^1], out var number) ? number : 0;
        }

        /// <summary>
        /// Reads the issues page by page, the oldest first.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The issues, each with the number of all.</returns>
        public IEnumerable<(JsonElement Issue, long Total)> Issues(string projectKey)
        {
            var jql = Uri.EscapeDataString($"project = \"{projectKey}\" ORDER BY key ASC");
            var size = Math.Clamp(_settings.PageSize, 1, 100);
            var done = 0;

            while (true)
            {
                var page = _client.Get($"rest/api/2/search?jql={jql}&startAt={done}&maxResults={size}&fields=*all&expand=renderedFields");
                var issues = page.Entries("issues").ToList();

                foreach (var issue in issues)
                {
                    yield return (issue, page.Number("total"));
                }

                done += issues.Count;

                if (issues.Count == 0 || done >= page.Number("total"))
                {
                    yield break;
                }
            }
        }

        /// <summary>
        /// Returns the transitions that leave a status. Jira shows a workflow to its
        /// administrators only, but every issue tells where it may go; so one in the status is
        /// asked.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <param name="typeId">The issue type.</param>
        /// <param name="statusId">The status.</param>
        /// <returns>Names and target statuses, or <see langword="null"/> without an issue that
        /// tells them.</returns>
        public IReadOnlyList<(string Name, string To)> Transitions(string projectKey, string typeId, string statusId)
        {
            var jql = Uri.EscapeDataString($"project = \"{projectKey}\" AND issuetype = {typeId} AND status = {statusId}");
            var sample = _client.TryGet($"rest/api/2/search?jql={jql}&maxResults=1&fields=status", out var page)
                ? page.Entries("issues").Select(x => x.Text("id")).FirstOrDefault()
                : null;
            var found = sample is not null && _client.TryGet($"rest/api/2/issue/{sample}/transitions", out var answer)
                ? answer.Entries("transitions").Where(x => x.Text("to", "id") is not null).Select(x => (x.Text("name"), x.Text("to", "id"))).ToList()
                : [];

            return found.Count > 0 ? found : null;
        }

        /// <summary>
        /// Lists the web links of an issue.
        /// </summary>
        /// <param name="issueId">The issue.</param>
        /// <returns>The links.</returns>
        public IEnumerable<JsonElement> RemoteLinks(string issueId)
        {
            return _client.TryGet($"rest/api/2/issue/{issueId}/remotelink", out var links) ? links.Entries() : [];
        }

        /// <summary>
        /// Lists the comments of an issue.
        /// </summary>
        /// <param name="issueId">The issue.</param>
        /// <returns>The comments.</returns>
        public IEnumerable<JsonElement> Comments(string issueId)
        {
            return _client.TryGet($"rest/api/2/issue/{issueId}/comment?expand=renderedBody&maxResults=5000", out var answer) ? answer.Entries("comments") : [];
        }

        /// <summary>
        /// Checks whether a comment of a service project is hidden from the customer. Whatever
        /// cannot be told counts as hidden.
        /// </summary>
        /// <param name="comment">The comment.</param>
        /// <returns>True when only the team may read it.</returns>
        public bool IsInternal(JsonElement comment)
        {
            if (comment.At("jsdPublic").Exists())
            {
                return comment.Text("jsdPublic") != "true";
            }

            return _client.Probe($"rest/api/2/comment/{comment.Text("id")}/properties/sd.public.comment", out var property) switch
            {
                HttpStatusCode.NotFound => false,
                HttpStatusCode.OK => property.Text("value", "internal") != "false",
                _ => true
            };
        }

        /// <summary>
        /// Checks whether the content of an attachment is at hand; only the download tells.
        /// </summary>
        /// <param name="file">The attachment.</param>
        /// <returns>Always true.</returns>
        public bool Has(JsonElement file)
        {
            return true;
        }

        /// <summary>
        /// Reads an attachment.
        /// </summary>
        /// <param name="file">The attachment.</param>
        /// <returns>The content, or <see langword="null"/> when it cannot be read.</returns>
        public byte[] Download(JsonElement file)
        {
            return _client.Download(file.Text("content"), file.Text("mimeType"));
        }

        /// <summary>
        /// Reads a text, which Jira has rendered.
        /// </summary>
        /// <param name="text">The HTML.</param>
        /// <returns>The nodes.</returns>
        public List<MarkupNode> Markup(string text)
        {
            return MarkupNode.Parse(text);
        }

        /// <summary>
        /// Closes the client.
        /// </summary>
        public void Dispose()
        {
            _client.Dispose();
        }
    }
}
