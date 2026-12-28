using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// A class of the target workspace that the import writes objects of.
    /// </summary>
    internal sealed class ImportClass
    {
        /// <summary>
        /// Gets the class.
        /// </summary>
        public Class Class { get; init; }

        /// <summary>
        /// Gets a value indicating whether this run created it.
        /// </summary>
        public bool IsNew { get; init; }

        /// <summary>
        /// Gets the fields of the class by id.
        /// </summary>
        public Dictionary<Guid, Field> Fields { get; } = [];

        /// <summary>
        /// Gets the fields this run created, in order.
        /// </summary>
        public List<Field> Added { get; } = [];

        /// <summary>
        /// Gets the fields whose list of options grew.
        /// </summary>
        public HashSet<Guid> Grown { get; } = [];

        /// <summary>
        /// Gets the names of the statuses of the workflow.
        /// </summary>
        public HashSet<string> Statuses { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// An issue, page or blog post, ready to be written.
    /// </summary>
    internal sealed class ImportObject
    {
        /// <summary>
        /// Gets the id derived from the original.
        /// </summary>
        public Guid Id { get; init; }

        /// <summary>
        /// Gets the class.
        /// </summary>
        public ImportClass Class { get; init; }

        /// <summary>
        /// Gets the key it had, or <see langword="null"/> when it had none.
        /// </summary>
        public string OriginalKey { get; init; }

        /// <summary>
        /// Gets the key set aside for it, or <see langword="null"/>.
        /// </summary>
        public string ReservedKey { get; init; }

        /// <summary>
        /// Gets the title.
        /// </summary>
        public string Summary { get; init; }

        /// <summary>
        /// Gets the text as a stored document.
        /// </summary>
        public string Description { get; init; }

        /// <summary>
        /// Gets the parent; it must have been written before.
        /// </summary>
        public Guid? ParentId { get; init; }

        /// <summary>
        /// Gets the security level.
        /// </summary>
        public Guid? SecurityLevelId { get; init; }

        /// <summary>
        /// Gets the author.
        /// </summary>
        public Guid? CreatorId { get; init; }

        /// <summary>
        /// Gets the assignee.
        /// </summary>
        public Guid? AssigneeId { get; init; }

        /// <summary>
        /// Gets when the original was created.
        /// </summary>
        public DateTime? Created { get; init; }

        /// <summary>
        /// Gets when the original was changed last.
        /// </summary>
        public DateTime? Updated { get; init; }

        /// <summary>
        /// Gets the values by field; an empty one clears the field.
        /// </summary>
        public Dictionary<Guid, string> Values { get; } = [];
    }
}
