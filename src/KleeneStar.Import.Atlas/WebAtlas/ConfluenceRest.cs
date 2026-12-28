using KleeneStar.Import.Atlas.WebMarkup;
using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Reads a space from a running Confluence.
    /// </summary>
    internal sealed class ConfluenceRest : IConfluenceSource
    {
        private readonly AtlasClient _client;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="client">The client, which this source closes.</param>
        public ConfluenceRest(AtlasClient client)
        {
            _client = client;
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
        /// Returns the space.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The space.</returns>
        /// <exception cref="AtlasException">There is none.</exception>
        public JsonElement Space(string key)
        {
            return _client.Get($"rest/api/space/{Uri.EscapeDataString(key)}?expand=description.plain,homepage");
        }

        /// <summary>
        /// Lists the published contents of a type.
        /// </summary>
        /// <param name="spaceKey">The key of the space.</param>
        /// <param name="type"><c>page</c> or <c>blogpost</c>.</param>
        /// <returns>The contents without their texts.</returns>
        public IEnumerable<JsonElement> Contents(string spaceKey, string type)
        {
            return _client.List($"rest/api/content?type={type}&spaceKey={Uri.EscapeDataString(spaceKey)}&status=current&expand=ancestors,history,version,metadata.labels,restrictions.read.restrictions.user,restrictions.read.restrictions.group");
        }

        /// <summary>
        /// Reads the text of a page, blog post or comment. Comments are listed with theirs.
        /// </summary>
        /// <param name="content">The content as listed.</param>
        /// <returns>The nodes.</returns>
        public List<MarkupNode> Markup(JsonElement content)
        {
            var body = content.At("body", "storage").Exists() ? content : _client.Get($"rest/api/content/{content.Text("id")}?expand=body.storage");

            return MarkupNode.Parse(body.Text("body", "storage", "value"));
        }

        /// <summary>
        /// Returns who may read a page.
        /// </summary>
        /// <param name="content">The content as listed.</param>
        /// <returns>The users and groups, undefined when they cannot be told.</returns>
        public JsonElement Readers(JsonElement content)
        {
            var read = content.At("restrictions", "read", "restrictions");

            if (!read.Exists() && _client.Probe($"rest/api/content/{content.Text("id")}/restriction/byOperation/read?expand=restrictions.user,restrictions.group", out var answer) == HttpStatusCode.OK)
            {
                read = answer.At("restrictions").Exists() ? answer.At("restrictions") : answer.At("read", "restrictions");
            }

            return read;
        }

        /// <summary>
        /// Lists the files of a page.
        /// </summary>
        /// <param name="pageId">The page.</param>
        /// <returns>The files in their latest version.</returns>
        public IEnumerable<JsonElement> Files(string pageId)
        {
            return _client.List($"rest/api/content/{pageId}/child/attachment?expand=version", optional: true);
        }

        /// <summary>
        /// Lists the comments of a page, answers included.
        /// </summary>
        /// <param name="pageId">The page.</param>
        /// <returns>The comments.</returns>
        public IEnumerable<JsonElement> Comments(string pageId)
        {
            return _client.List($"rest/api/content/{pageId}/child/comment?depth=all&expand=body.storage,history,version,ancestors,extensions.inlineProperties", optional: true);
        }

        /// <summary>
        /// Returns the name a person is shown by.
        /// </summary>
        /// <param name="key">The key of the person, or <see langword="null"/>.</param>
        /// <param name="name">The user name, or <see langword="null"/>.</param>
        /// <returns>The name, or <see langword="null"/> when nobody is known by it.</returns>
        public string Person(string key, string name)
        {
            var query = key is not null ? $"key={Uri.EscapeDataString(key)}" : $"username={Uri.EscapeDataString(name ?? string.Empty)}";

            return _client.TryGet($"rest/api/user?{query}", out var user) ? AtlasPeople.Name(user) : null;
        }

        /// <summary>
        /// Checks whether the content of a file is at hand; only the download tells.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>Always true.</returns>
        public bool Has(JsonElement file)
        {
            return true;
        }

        /// <summary>
        /// Reads a file.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>The content, or <see langword="null"/> when it cannot be read.</returns>
        public byte[] Download(JsonElement file)
        {
            return _client.Download(file.Text("_links", "download"), file.Text("extensions", "mediaType") ?? file.Text("metadata", "mediaType"));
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
