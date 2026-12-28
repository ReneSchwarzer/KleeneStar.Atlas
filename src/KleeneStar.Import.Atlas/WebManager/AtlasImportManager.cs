using KleeneStar.Core;
using KleeneStar.Core.WebManager;
using KleeneStar.Import.Atlas.WebAtlas;
using KleeneStar.Import.Atlas.WebBackup;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WebExpress.WebCore;
using WebExpress.WebCore.WebComponent;

namespace KleeneStar.Import.Atlas.WebManager
{
    /// <summary>
    /// Runs the imports on a worker of its own, one after the other.
    /// </summary>
    public sealed class AtlasImportManager : IAtlasImportManager
    {
        /// <summary>
        /// How many finished imports are kept for the page.
        /// </summary>
        private const int History = 20;

        private static readonly TimeSpan _sourceLifetime = TimeSpan.FromMinutes(5);

        /// <summary>How long a page waits for a backup that is being read for the first time.</summary>
        private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

        private readonly ConcurrentDictionary<Guid, AtlasJob> _jobs = new();
        private readonly ConcurrentDictionary<string, (DateTime Read, IReadOnlyList<AtlasSource> Sources)> _sources = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentQueue<AtlasJob> _queue = new();
        private readonly SemaphoreSlim _signal = new(0);
        private readonly CancellationTokenSource _stop = new();
        private readonly object _gate = new();
        private Task _worker;

        /// <summary>
        /// Initializes a new instance of the class. Invoked by WebExpress via reflection.
        /// </summary>
        /// <param name="componentHub">The component hub.</param>
        /// <param name="httpServerContext">The server context.</param>
        [SuppressMessage("CodeQuality", "IDE0051:Remove unused private members", Justification = "Used via Reflection.")]
        private AtlasImportManager(IComponentHub componentHub, IHttpServerContext httpServerContext)
        {
        }

        /// <summary>
        /// Lists the projects and spaces of every connection and its backups. An installation is
        /// asked again after a few minutes, a backup is read again when the file changed. What
        /// cannot be read is left out here and named by the test of the connections.
        /// </summary>
        /// <returns>The sources by connection and name.</returns>
        public IReadOnlyList<AtlasSource> GetSources()
        {
            var result = new List<AtlasSource>();

            foreach (var connection in AtlasHub.Settings.Usable)
            {
                foreach (var (file, info) in BackupCatalog.Read(connection, _patience))
                {
                    result.AddRange((info?.Entries ?? []).Select(x => new AtlasSource(AtlasId.Of(connection.Name, "source", x.Key, file), connection.Name, connection.Product, x.Key, x.Name, file)));
                }

                if (!connection.IsConfigured)
                {
                    continue;
                }

                if (!_sources.TryGetValue(connection.Name, out var known) || DateTime.UtcNow - known.Read > _sourceLifetime)
                {
                    try
                    {
                        known = (DateTime.UtcNow, Read(connection));
                    }
                    catch (AtlasException)
                    {
                        // tried again soon, but not for every letter typed into the search
                        known = (DateTime.UtcNow - _sourceLifetime + TimeSpan.FromSeconds(20), []);
                    }

                    _sources[connection.Name] = known;
                }

                result.AddRange(known.Sources);
            }

            return result;
        }

        /// <summary>
        /// Returns a source.
        /// </summary>
        /// <param name="id">The id.</param>
        /// <returns>The source, or <see langword="null"/>.</returns>
        public AtlasSource GetSource(Guid id)
        {
            return GetSources().FirstOrDefault(x => x.Id == id);
        }

        /// <summary>
        /// Asks an installation for its version, as a test of address and credentials.
        /// </summary>
        /// <param name="connection">The connection.</param>
        /// <returns>The version, or <see langword="null"/> when it does not tell.</returns>
        /// <exception cref="AtlasException">The installation cannot be read.</exception>
        public string Test(AtlasConnection connection)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var client = new AtlasClient(connection, AtlasHub.Settings, timeout.Token);

            try
            {
                var version = client.Version();

                // both answer a wrong token as a visitor; only a page of its own tells who asks
                if (connection.Product == AtlasProduct.Jira)
                {
                    client.Get("rest/api/2/myself");
                }
                else if (client.Get("rest/api/user/current").Text("type") == "anonymous")
                {
                    throw new AtlasException("credentials", connection.Name);
                }

                return version;
            }
            catch (OperationCanceledException)
            {
                throw new AtlasException("unreachable", connection.Name, string.Empty);
            }
        }

        /// <summary>
        /// Checks the backups of a connection.
        /// </summary>
        /// <param name="connection">The connection.</param>
        /// <returns>What to tell about each, and whether it can be used.</returns>
        public IReadOnlyList<(bool Usable, AtlasNote Note)> TestBackups(AtlasConnection connection)
        {
            if (!connection.HasBackup)
            {
                return [];
            }

            var backups = BackupCatalog.Read(connection, _patience);

            if (backups.Count == 0)
            {
                return [(false, new AtlasNote("problem.nofile", connection.Name, connection.Backup))];
            }

            return
            [
                .. backups.Select(x => x.Info is null ? (true, new AtlasNote("test.reading", connection.Name, x.File))
                    : x.Info.Problem is { } problem ? (false, problem)
                    : (true, new AtlasNote("test.backup", connection.Name, x.File, string.Join(", ", x.Info.Entries.Take(10).Select(y => y.Key)) + (x.Info.Entries.Count > 10 ? ", …" : string.Empty))))
            ];
        }

        /// <summary>
        /// Queues an import.
        /// </summary>
        /// <param name="options">What to import and where to.</param>
        /// <param name="ownerId">The account that acts for it.</param>
        /// <returns>The run.</returns>
        public AtlasJob Start(AtlasImportOptions options, Guid ownerId)
        {
            var job = new AtlasJob { Options = options, OwnerId = ownerId };

            foreach (var old in GetJobs().Where(x => !x.IsActive).Skip(History))
            {
                _jobs.TryRemove(old.Id, out _);
            }

            _jobs[job.Id] = job;
            _queue.Enqueue(job);

            lock (_gate)
            {
                _worker ??= Task.Factory.StartNew(Work, _stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            _signal.Release();

            return job;
        }

        /// <summary>
        /// Runs an import at once, on the calling thread.
        /// </summary>
        /// <param name="job">The import.</param>
        public void Run(AtlasJob job)
        {
            try
            {
                if (job.OwnerId == Guid.Empty)
                {
                    throw new AtlasException("owner");
                }

                var connection = AtlasHub.Settings.Usable.FirstOrDefault(x => string.Equals(x.Name, job.Options.Connection, StringComparison.OrdinalIgnoreCase))
                    ?? throw new AtlasException("connection", job.Options.Connection ?? string.Empty);

                using var identity = CoreHub.SessionManager.BeginIdentity(job.OwnerId);

                // restricted issues and pages arrive with a closed level, which hides them from the
                // administrator who imports them too; the import must find them again
                using var unrestricted = CoreHub.SecurityLevelManager.BeginUnrestricted();
                using var silent = CoreHub.BeginSilentNotifications();
                using var batch = ObjectChangeNotices.Batch();

                if (connection.Product == AtlasProduct.Jira)
                {
                    using var source = Open<IJiraSource>(connection, job, x => new JiraBackup(x, connection, AtlasHub.Settings, job), x => new JiraRest(x, AtlasHub.Settings));

                    new JiraImport(source, connection, AtlasHub.Settings, job).Run();
                }
                else
                {
                    using var source = Open<IConfluenceSource>(connection, job, x => new ConfluenceBackup(x, connection, AtlasHub.Settings, job), x => new ConfluenceRest(x));

                    new ConfluenceImport(source, connection, AtlasHub.Settings, job).Run();
                }

                job.Finish(AtlasJobState.Finished);
            }
            catch (AtlasException ex)
            {
                job.Finish(AtlasJobState.Failed, ex.Problem);
            }
            catch (OperationCanceledException)
            {
                job.Finish(AtlasJobState.Cancelled);
            }
            catch (Exception ex)
            {
                AtlasHub.Log?.Exception(ex);
                job.Finish(AtlasJobState.Failed, new AtlasNote("problem.unexpected", (ex.InnerException ?? ex).Message));
            }
        }

        /// <summary>
        /// Returns an import.
        /// </summary>
        /// <param name="id">The id.</param>
        /// <returns>The import, or <see langword="null"/>.</returns>
        public AtlasJob GetJob(Guid id)
        {
            return _jobs.GetValueOrDefault(id);
        }

        /// <summary>
        /// Returns the imports since the last start, the latest first.
        /// </summary>
        /// <returns>The imports.</returns>
        public IReadOnlyList<AtlasJob> GetJobs()
        {
            return [.. _jobs.Values.OrderByDescending(x => x.Created)];
        }

        /// <summary>
        /// Stops the worker and the import it is at.
        /// </summary>
        public void Dispose()
        {
            _stop.Cancel();

            foreach (var job in _jobs.Values.Where(x => x.IsActive))
            {
                job.Cancel();
            }
        }

        /// <summary>
        /// Opens what an import reads: the backup it names, else the installation.
        /// </summary>
        private static T Open<T>(AtlasConnection connection, AtlasJob job, Func<string, T> backup, Func<AtlasClient, T> rest)
        {
            if (job.Options.Backup is { } name)
            {
                job.Advance(0, "backup", name, "0");

                // the name is looked up, never made a path of
                return backup(BackupCatalog.Files(connection).FirstOrDefault(x => string.Equals(Path.GetFileName(x), name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new AtlasException("nofile", connection.Name, name));
            }

            if (!connection.IsConfigured)
            {
                throw new AtlasException("connection", connection.Name);
            }

            var client = new AtlasClient(connection, AtlasHub.Settings, job.Token);

            try
            {
                job.Advance(0, "connect", connection.Name);
                client.Version();

                return rest(client);
            }
            catch
            {
                client.Dispose();

                throw;
            }
        }

        /// <summary>
        /// Reads the projects or spaces of a connection.
        /// </summary>
        private static IReadOnlyList<AtlasSource> Read(AtlasConnection connection)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var client = new AtlasClient(connection, AtlasHub.Settings, timeout.Token);

            try
            {
                var entries = connection.Product == AtlasProduct.Jira
                    ? client.Get("rest/api/2/project").Entries()
                    : client.List("rest/api/space?status=current");

                return
                [
                    .. entries
                        .Where(x => x.Text("key") is not null)
                        .Select(x => new AtlasSource(AtlasId.Of(connection.Name, "source", x.Text("key")), connection.Name, connection.Product, x.Text("key"), x.Text("name") ?? x.Text("key")))
                        .DistinctBy(x => x.Id)
                        .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                ];
            }
            catch (OperationCanceledException)
            {
                throw new AtlasException("unreachable", connection.Name, string.Empty);
            }
        }

        private void Work()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    _signal.Wait(_stop.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                while (_queue.TryDequeue(out var job))
                {
                    Run(job);
                }
            }
        }
    }
}
