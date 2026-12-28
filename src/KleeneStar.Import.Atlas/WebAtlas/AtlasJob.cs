using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// What an import takes and where it goes.
    /// </summary>
    public sealed class AtlasImportOptions
    {
        /// <summary>
        /// Gets the name of the connection.
        /// </summary>
        public string Connection { get; init; }

        /// <summary>
        /// Gets the key of the Jira project or Confluence space.
        /// </summary>
        public string Key { get; init; }

        /// <summary>
        /// Gets the name of the backup to read, or <see langword="null"/> to ask the installation.
        /// </summary>
        public string Backup { get; init; }

        /// <summary>
        /// Gets the workspace the import writes into, or <see langword="null"/> for one of its own.
        /// </summary>
        public Guid? WorkspaceId { get; init; }

        /// <summary>
        /// Gets a value indicating whether objects of an earlier run are brought up to date.
        /// </summary>
        public bool Update { get; init; }

        /// <summary>
        /// Gets a value indicating whether attachments are taken.
        /// </summary>
        public bool Attachments { get; init; } = true;

        /// <summary>
        /// Gets a value indicating whether comments are taken.
        /// </summary>
        public bool Comments { get; init; } = true;

        /// <summary>
        /// Gets a value indicating whether comments restricted to a group or role are taken as
        /// internal ones. Otherwise they are left out.
        /// </summary>
        public bool RestrictedComments { get; init; }
    }

    /// <summary>
    /// Where an import stands.
    /// </summary>
    public enum AtlasJobState
    {
        /// <summary>It waits for the one before.</summary>
        Queued,

        /// <summary>It runs.</summary>
        Running,

        /// <summary>It came to its end.</summary>
        Finished,

        /// <summary>It stopped at a problem.</summary>
        Failed,

        /// <summary>Somebody stopped it.</summary>
        Cancelled
    }

    /// <summary>
    /// What an import counts.
    /// </summary>
    public enum AtlasCount
    {
        /// <summary>Objects created.</summary>
        Created,

        /// <summary>Objects brought up to date.</summary>
        Updated,

        /// <summary>Objects left as they are.</summary>
        Unchanged,

        /// <summary>Objects that could not be taken.</summary>
        Skipped,

        /// <summary>Comments added.</summary>
        Comments,

        /// <summary>Restricted comments left out.</summary>
        Restricted,

        /// <summary>Files added.</summary>
        Attachments,

        /// <summary>Relations and web links added.</summary>
        Relations
    }

    /// <summary>
    /// One run of an import with its progress and report. It lives in memory: after a restart the
    /// import is started again and goes on where the objects end.
    /// </summary>
    public sealed class AtlasJob
    {
        /// <summary>
        /// How many notes are kept; more are only counted.
        /// </summary>
        public const int NoteLimit = 200;

        private readonly object _gate = new();
        private readonly Dictionary<AtlasCount, int> _counts = [];
        private readonly List<AtlasNote> _notes = [];
        private readonly HashSet<string> _noted = new(StringComparer.Ordinal);
        private readonly CancellationTokenSource _stop = new();

        /// <summary>
        /// Gets the id.
        /// </summary>
        public Guid Id { get; } = Guid.NewGuid();

        /// <summary>
        /// Gets the account that started the import and acts for it.
        /// </summary>
        public Guid OwnerId { get; init; }

        /// <summary>
        /// Gets what is imported.
        /// </summary>
        public AtlasImportOptions Options { get; init; }

        /// <summary>
        /// Gets when the import was started.
        /// </summary>
        public DateTime Created { get; } = DateTime.UtcNow;

        /// <summary>
        /// Gets when the import ended, or <see langword="null"/>.
        /// </summary>
        public DateTime? Finished { get; private set; }

        /// <summary>
        /// Gets the state.
        /// </summary>
        public AtlasJobState State { get; private set; } = AtlasJobState.Queued;

        /// <summary>
        /// Gets the share done, from 0 to 1.
        /// </summary>
        public double Progress { get; private set; }

        /// <summary>
        /// Gets what is being done.
        /// </summary>
        public AtlasNote Phase { get; private set; } = new("phase.queued");

        /// <summary>
        /// Gets the problem that ended the import, or <see langword="null"/>.
        /// </summary>
        public AtlasNote Problem { get; private set; }

        /// <summary>
        /// Gets the id of the workspace written into, once it is known.
        /// </summary>
        public Guid? WorkspaceId { get; internal set; }

        /// <summary>
        /// Gets a value indicating whether the import still waits or runs.
        /// </summary>
        public bool IsActive => State is AtlasJobState.Queued or AtlasJobState.Running;

        /// <summary>
        /// Gets what ends the import early.
        /// </summary>
        internal CancellationToken Token => _stop.Token;

        /// <summary>
        /// Gets the counts that are not zero.
        /// </summary>
        public IReadOnlyDictionary<AtlasCount, int> Counts
        {
            get
            {
                lock (_gate)
                {
                    return new Dictionary<AtlasCount, int>(_counts);
                }
            }
        }

        /// <summary>
        /// Gets what the reader should know, each once.
        /// </summary>
        public IReadOnlyList<AtlasNote> Notes
        {
            get
            {
                lock (_gate)
                {
                    return _noted.Count > _notes.Count
                        ? [.. _notes, new AtlasNote("note.more", (_noted.Count - _notes.Count).ToString())]
                        : [.. _notes];
                }
            }
        }

        /// <summary>
        /// Asks the import to stop; what it wrote stays.
        /// </summary>
        public void Cancel()
        {
            _stop.Cancel();
        }

        /// <summary>
        /// Tells what is being done.
        /// </summary>
        /// <param name="share">The share done; it never goes back.</param>
        /// <param name="phase">The last part of the i18n key.</param>
        /// <param name="arguments">The arguments of the placeholders.</param>
        internal void Advance(double share, string phase, params string[] arguments)
        {
            Token.ThrowIfCancellationRequested();

            lock (_gate)
            {
                State = AtlasJobState.Running;
                Progress = Math.Clamp(Math.Max(Progress, share), 0, 1);
                Phase = new AtlasNote("phase." + phase, arguments);
            }
        }

        /// <summary>
        /// Counts something.
        /// </summary>
        /// <param name="count">What.</param>
        /// <param name="number">How many.</param>
        internal void Count(AtlasCount count, int number = 1)
        {
            lock (_gate)
            {
                _counts[count] = _counts.GetValueOrDefault(count) + number;
            }
        }

        /// <summary>
        /// Adds a note to the report, unless it is there already.
        /// </summary>
        /// <param name="name">The last part of the i18n key.</param>
        /// <param name="arguments">The arguments of the placeholders.</param>
        internal void Note(string name, params string[] arguments)
        {
            lock (_gate)
            {
                if (_noted.Add(name + "\n" + string.Join('\n', arguments)) && _notes.Count < NoteLimit)
                {
                    _notes.Add(new AtlasNote("note." + name, [.. arguments.Select(x => x ?? string.Empty)]));
                }
            }
        }

        /// <summary>
        /// Ends the import.
        /// </summary>
        /// <param name="state">How it ended.</param>
        /// <param name="problem">The problem, or <see langword="null"/>.</param>
        internal void Finish(AtlasJobState state, AtlasNote problem = null)
        {
            lock (_gate)
            {
                State = state;
                Problem = problem;
                Phase = new AtlasNote("phase." + state.ToString().ToLowerInvariant());
                Progress = state == AtlasJobState.Finished ? 1 : Progress;
                Finished = DateTime.UtcNow;
            }
        }
    }
}
