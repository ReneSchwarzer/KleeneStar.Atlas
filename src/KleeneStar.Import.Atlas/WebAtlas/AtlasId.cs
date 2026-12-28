using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Derives the ids of the imported records from the ids of their originals.
    /// </summary>
    /// <remarks>
    /// The same issue, page, comment or file gets the same id in every run (a version 5 UUID of
    /// the connection and the original id). That is what makes an import repeatable without a
    /// table of its own, and what lets a link between two projects be drawn once both are here.
    /// </remarks>
    public static class AtlasId
    {
        private static readonly byte[] _namespace = Guid.Parse("5C1B8E0A-2F64-4B7D-9A35-6E1D0C4F7A21").ToByteArray(bigEndian: true);

        /// <summary>
        /// Returns the id of a record.
        /// </summary>
        /// <param name="connection">The name of the connection.</param>
        /// <param name="kind">What the record is, for example <c>issue</c>.</param>
        /// <param name="parts">What identifies it there.</param>
        /// <returns>The id.</returns>
        public static Guid Of(string connection, string kind, params string[] parts)
        {
            var name = Encoding.UTF8.GetBytes($"{connection.ToLowerInvariant()}\n{kind}\n{string.Join('\n', parts)}");
            var hash = SHA1.HashData([.. _namespace, .. name]);
            var bytes = hash.AsSpan(0, 16);

            BinaryPrimitives.WriteUInt16BigEndian(bytes[6..], (ushort)((BinaryPrimitives.ReadUInt16BigEndian(bytes[6..]) & 0x0FFF) | 0x5000));
            bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

            return new Guid(bytes, bigEndian: true);
        }
    }
}
