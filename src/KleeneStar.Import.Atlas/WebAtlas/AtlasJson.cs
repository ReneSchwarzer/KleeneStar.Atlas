using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Reads answers whose members may be missing: an absent member is an undefined element, a
    /// member of one is undefined again.
    /// </summary>
    internal static class AtlasJson
    {
        /// <summary>
        /// Returns a member, following a path.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <param name="path">The names of the members.</param>
        /// <returns>The member, or an undefined element.</returns>
        public static JsonElement At(this JsonElement element, params string[] path)
        {
            foreach (var name in path)
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out element))
                {
                    return default;
                }
            }

            return element;
        }

        /// <summary>
        /// Checks whether the element carries a value.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <returns>True unless it is undefined or null.</returns>
        public static bool Exists(this JsonElement element)
        {
            return element.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
        }

        /// <summary>
        /// Returns a member as text.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <param name="path">The names of the members.</param>
        /// <returns>The text of a string, number or boolean, or <see langword="null"/>.</returns>
        public static string Text(this JsonElement element, params string[] path)
        {
            var value = element.At(path);

            return value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
                _ => null
            };
        }

        /// <summary>
        /// Returns a member as a whole number.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <param name="path">The names of the members.</param>
        /// <returns>The number, 0 when there is none.</returns>
        public static long Number(this JsonElement element, params string[] path)
        {
            return long.TryParse(element.Text(path), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : 0;
        }

        /// <summary>
        /// Returns a member as a time in UTC.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <param name="path">The names of the members.</param>
        /// <returns>The time, or <see langword="null"/>.</returns>
        public static DateTime? Moment(this JsonElement element, params string[] path)
        {
            return ParseMoment(element.Text(path));
        }

        /// <summary>
        /// Reads a time as Atlassian writes it (<c>2021-03-04T10:15:30.000+0200</c>).
        /// </summary>
        /// <param name="text">The text.</param>
        /// <returns>The time in UTC, or <see langword="null"/>.</returns>
        public static DateTime? ParseMoment(string text)
        {
            return DateTimeOffset.TryParseExact(text, ["yyyy-MM-dd'T'HH:mm:ss.FFFzzz", "yyyy-MM-dd'T'HH:mm:ss.FFFK", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment)
                || DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out moment)
                    ? moment.UtcDateTime
                    : null;
        }

        /// <summary>
        /// Returns the entries of a member that is an array.
        /// </summary>
        /// <param name="element">The element.</param>
        /// <param name="path">The names of the members.</param>
        /// <returns>The entries; none when it is no array.</returns>
        public static IEnumerable<JsonElement> Entries(this JsonElement element, params string[] path)
        {
            var value = element.At(path);

            return value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
        }
    }
}
