using KleeneStar.Import.Atlas.WebMarkup;
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// What the import of a project reads: a running Jira or a backup of one. Every element has
    /// the shape the REST interface of Jira gives it, and the ids are the same either way, so a
    /// project may be read from the one and later from the other.
    /// </summary>
    internal interface IJiraSource : IDisposable
    {
        /// <summary>
        /// Gets the address of the installation.
        /// </summary>
        AtlasSite Site { get; }

        /// <summary>
        /// Gets a value indicating whether the source holds the contents of files at all.
        /// </summary>
        bool HasFiles { get; }

        /// <summary>
        /// Returns the project.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The project.</returns>
        /// <exception cref="AtlasException">There is none.</exception>
        JsonElement Project(string key);

        /// <summary>
        /// Lists the issue types of the project with their statuses.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The types.</returns>
        JsonElement Types(string projectKey);

        /// <summary>
        /// Lists the priorities.
        /// </summary>
        /// <returns>The priorities in their order.</returns>
        JsonElement Priorities();

        /// <summary>
        /// Lists the fields.
        /// </summary>
        /// <returns>The definitions.</returns>
        JsonElement Fields();

        /// <summary>
        /// Returns the highest number an issue of the project has.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The number, 0 without an issue.</returns>
        int Highest(string projectKey);

        /// <summary>
        /// Reads the issues, the oldest first.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <returns>The issues, each with the number of all.</returns>
        IEnumerable<(JsonElement Issue, long Total)> Issues(string projectKey);

        /// <summary>
        /// Returns the transitions that leave a status.
        /// </summary>
        /// <param name="projectKey">The key.</param>
        /// <param name="typeId">The issue type.</param>
        /// <param name="statusId">The status.</param>
        /// <returns>Names and target statuses, or <see langword="null"/> when they cannot be
        /// told.</returns>
        IReadOnlyList<(string Name, string To)> Transitions(string projectKey, string typeId, string statusId);

        /// <summary>
        /// Lists the web links of an issue.
        /// </summary>
        /// <param name="issueId">The issue.</param>
        /// <returns>The links.</returns>
        IEnumerable<JsonElement> RemoteLinks(string issueId);

        /// <summary>
        /// Lists the comments of an issue.
        /// </summary>
        /// <param name="issueId">The issue.</param>
        /// <returns>The comments.</returns>
        IEnumerable<JsonElement> Comments(string issueId);

        /// <summary>
        /// Checks whether a comment of a service project is hidden from the customer. Whatever
        /// cannot be told counts as hidden.
        /// </summary>
        /// <param name="comment">The comment.</param>
        /// <returns>True when only the team may read it.</returns>
        bool IsInternal(JsonElement comment);

        /// <summary>
        /// Checks whether the content of an attachment is at hand, as far as that is known
        /// without reading it.
        /// </summary>
        /// <param name="file">The attachment.</param>
        /// <returns>False when it is certainly missing.</returns>
        bool Has(JsonElement file);

        /// <summary>
        /// Reads an attachment.
        /// </summary>
        /// <param name="file">The attachment.</param>
        /// <returns>The content, or <see langword="null"/> when it cannot be read.</returns>
        byte[] Download(JsonElement file);

        /// <summary>
        /// Reads a text of an issue or comment.
        /// </summary>
        /// <param name="text">The text as the source writes it.</param>
        /// <returns>The nodes.</returns>
        List<MarkupNode> Markup(string text);
    }
}
