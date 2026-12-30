namespace KleeneStar.Import.Atlas.WebMarkup
{
    /// <summary>
    /// Finds what a text refers to: addresses, pictures, files, pages and people of the source.
    /// </summary>
    internal interface IMarkupResolver
    {
        /// <summary>
        /// Returns where a link leads now.
        /// </summary>
        /// <param name="address">The address in the source.</param>
        /// <returns>The address here, or the absolute address in the source.</returns>
        string Link(string address);

        /// <summary>
        /// Returns the address of a picture named by an address.
        /// </summary>
        /// <param name="address">The address in the source.</param>
        /// <returns>The address here, an address outside the source, or <see langword="null"/>
        /// when the picture is not imported.</returns>
        string Picture(string address);

        /// <summary>
        /// Returns the address of an attached file.
        /// </summary>
        /// <param name="fileName">The name of the file.</param>
        /// <param name="page">The title of the page it is attached to, or <see langword="null"/>
        /// for the text's own.</param>
        /// <param name="space">The space of that page, or <see langword="null"/>.</param>
        /// <param name="picture">Whether the file is shown rather than linked.</param>
        /// <returns>The address, or <see langword="null"/> when the file is not imported.</returns>
        string File(string fileName, string page, string space, bool picture);

        /// <summary>
        /// Returns the address of a page or blog post.
        /// </summary>
        /// <param name="title">The title.</param>
        /// <param name="space">The space, or <see langword="null"/> for the text's own.</param>
        /// <returns>The address here, or the one in the source.</returns>
        string Page(string title, string space);

        /// <summary>
        /// Returns the key a page or blog post has here.
        /// </summary>
        /// <param name="title">The title.</param>
        /// <param name="space">The space, or <see langword="null"/> for the text's own.</param>
        /// <returns>The key, or <see langword="null"/> when the page is not imported.</returns>
        string Key(string title, string space);

        /// <summary>
        /// Returns the address of an issue.
        /// </summary>
        /// <param name="key">The key.</param>
        /// <returns>The address, or <see langword="null"/> when the issue is not imported.</returns>
        string Issue(string key);

        /// <summary>
        /// Returns the name of a person.
        /// </summary>
        /// <param name="key">The user key, or <see langword="null"/>.</param>
        /// <param name="name">The user name, or <see langword="null"/>.</param>
        /// <returns>The name to show.</returns>
        string Person(string key, string name);

        /// <summary>
        /// Takes note of a macro that has no counterpart.
        /// </summary>
        /// <param name="macro">The name of the macro.</param>
        void Unknown(string macro);

        /// <summary>
        /// Takes note of something the text shows differently than its source.
        /// </summary>
        /// <param name="change">What changed.</param>
        /// <param name="subject">The page it is about, or <see langword="null"/>.</param>
        void Changed(MarkupChange change, string subject);
    }
}
