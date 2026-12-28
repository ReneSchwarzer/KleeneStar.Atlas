using KleeneStar.Import.Atlas.WebMarkup;
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// What the import of a space reads: a running Confluence or an export of the space. Every
    /// element has the shape the REST interface of Confluence gives it, and the ids are the same
    /// either way.
    /// </summary>
    internal interface IConfluenceSource : IDisposable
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
        /// Returns the space.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The space.</returns>
        /// <exception cref="AtlasException">There is none.</exception>
        JsonElement Space(string key);

        /// <summary>
        /// Lists the published contents of a type.
        /// </summary>
        /// <param name="spaceKey">The key of the space.</param>
        /// <param name="type"><c>page</c> or <c>blogpost</c>.</param>
        /// <returns>The contents without their texts.</returns>
        IEnumerable<JsonElement> Contents(string spaceKey, string type);

        /// <summary>
        /// Reads the text of a page, blog post or comment.
        /// </summary>
        /// <param name="content">The content as listed.</param>
        /// <returns>The nodes.</returns>
        List<MarkupNode> Markup(JsonElement content);

        /// <summary>
        /// Returns who may read a page.
        /// </summary>
        /// <param name="content">The content as listed.</param>
        /// <returns>The users and groups, undefined when they cannot be told.</returns>
        JsonElement Readers(JsonElement content);

        /// <summary>
        /// Lists the files of a page.
        /// </summary>
        /// <param name="pageId">The page.</param>
        /// <returns>The files in their latest version.</returns>
        IEnumerable<JsonElement> Files(string pageId);

        /// <summary>
        /// Lists the comments of a page, answers included.
        /// </summary>
        /// <param name="pageId">The page.</param>
        /// <returns>The comments.</returns>
        IEnumerable<JsonElement> Comments(string pageId);

        /// <summary>
        /// Returns the name a person is shown by.
        /// </summary>
        /// <param name="key">The key of the person, or <see langword="null"/>.</param>
        /// <param name="name">The user name, or <see langword="null"/>.</param>
        /// <returns>The name, or <see langword="null"/> when nobody is known by it.</returns>
        string Person(string key, string name);

        /// <summary>
        /// Checks whether the content of a file is at hand, as far as that is known without
        /// reading it.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>False when it is certainly missing.</returns>
        bool Has(JsonElement file);

        /// <summary>
        /// Reads a file.
        /// </summary>
        /// <param name="file">The file.</param>
        /// <returns>The content, or <see langword="null"/> when it cannot be read.</returns>
        byte[] Download(JsonElement file);
    }
}
