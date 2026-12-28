using System;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// An import or a request that cannot go on, told in the reader's language.
    /// </summary>
    public sealed class AtlasException : Exception
    {
        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="name">The last part of the i18n key (<c>problem.…</c>).</param>
        /// <param name="arguments">The arguments of the placeholders.</param>
        public AtlasException(string name, params string[] arguments)
            : base($"{name} {string.Join(" ", arguments)}".Trim())
        {
            Problem = new AtlasNote("problem." + name, arguments);
        }

        /// <summary>
        /// Gets the message for the reader.
        /// </summary>
        public AtlasNote Problem { get; }
    }

    /// <summary>
    /// A message of an import: an i18n key of the plugin and its arguments.
    /// </summary>
    /// <param name="Key">The key without the plugin prefix.</param>
    /// <param name="Arguments">The arguments of the placeholders.</param>
    public sealed record AtlasNote(string Key, params string[] Arguments)
    {
        /// <summary>
        /// Returns the text in a language.
        /// </summary>
        /// <param name="translate">Translates a key.</param>
        /// <returns>The text.</returns>
        public string Text(Func<string, string> translate)
        {
            var text = translate("kleenestar.import.atlas:" + Key) ?? Key;

            for (var i = 0; i < Arguments.Length; i++)
            {
                text = text.Replace("{" + i + "}", Arguments[i]);
            }

            return text;
        }
    }
}
