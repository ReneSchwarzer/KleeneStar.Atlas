namespace KleeneStar.Import.Atlas.WebMarkup
{
    /// <summary>
    /// What a converted text shows differently than its source; the report names each
    /// (<c>note.{value}</c>).
    /// </summary>
    internal enum MarkupChange
    {
        /// <summary>
        /// Columns stand below each other: the document has none in their place.
        /// </summary>
        Layout,

        /// <summary>
        /// A page is included as a whole where the source showed an excerpt of it.
        /// </summary>
        Excerpt,

        /// <summary>
        /// A link stands in the place of an included page that is not imported.
        /// </summary>
        Include,

        /// <summary>
        /// The pages below the page itself are listed where the source listed those below another.
        /// </summary>
        Tree
    }
}
