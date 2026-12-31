using KleeneStar.Atlas.WebAtlas;
using KleeneStar.Core.WebManager;
using KleeneStar.Model;
using KleeneStar.Model.Entities;
using KleeneStar.Model.Settings;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Collections.Concurrent;
using System.Reflection;
using WebExpress.WebCore;
using WebExpress.WebCore.WebComponent;

namespace KleeneStar.Atlas.Test.Fixture
{
    /// <summary>
    /// Sets the managers up on an in-memory database and connects a Jira and a Confluence that
    /// answer from memory.
    /// </summary>
    internal static class AtlasHubFixture
    {
        /// <summary>The administrator who imports.</summary>
        public static readonly Guid AdminId = Guid.Parse("4C000000-0000-0000-0000-000000000001");

        /// <summary>An account that also exists in the source.</summary>
        public static readonly Guid ErikaId = Guid.Parse("4C000000-0000-0000-0000-000000000002");

        /// <summary>
        /// Prepares the hubs.
        /// </summary>
        /// <param name="database">The name of the database, one per test.</param>
        /// <returns>The installations.</returns>
        public static FakeAtlassian Initialize(string database)
        {
            ObjectPathIndex.Disable();

            AtlasHub.Database = new DatabaseSettings
            {
                Assembly = typeof(AtlasHubFixture).Assembly.GetName().Name,
                ConnectionString = database
            };

            // the managers of the core read theirs from ModelHub, which is internal to the model
            typeof(KleeneStarDbContext).Assembly.GetType("KleeneStar.Model.ModelHub", throwOnError: true)
                .GetProperty("DatabaseSettings", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                .SetValue(null, AtlasHub.Database);

            foreach (var hub in new[] { typeof(CoreHub), typeof(AtlasHub) })
            {
                foreach (var field in hub.GetFields(BindingFlags.NonPublic | BindingFlags.Static))
                {
                    var ctor = field.FieldType.IsClass && !field.FieldType.IsAbstract && typeof(IComponentManager).IsAssignableFrom(field.FieldType)
                        ? field.FieldType.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(IComponentHub), typeof(IHttpServerContext)], null)
                        : null;

                    if (ctor is not null)
                    {
                        field.SetValue(null, ctor.Invoke([null, null]));
                    }
                }
            }

            AtlasHub.Settings = new AtlasSettings
            {
                Connections =
                {
                    ["jira"] = new AtlasConnection { Product = AtlasProduct.Jira, Url = "https://atlas.example/jira", AccessToken = "secret" },
                    ["wiki"] = new AtlasConnection { Product = AtlasProduct.Confluence, Url = "https://atlas.example/wiki", UserName = "importer", Password = "secret" }
                },
                PageSize = 2,
                MaxAttachmentMegabytes = 1
            }.Name();

            AtlasAddresses.Object = (kind, key) => $"/ks/{kind}/{key}";
            AtlasAddresses.File = (id, picture) => $"/ks/{(picture ? "preview" : "download")}?id={id}";

            using (var db = InMemoryDbContextFactory.Create(database))
            {
                db.Identities.AddRange
                (
                    new Identity { Id = AdminId, Name = "Admin", UserName = "admin", Email = "admin@example.com" },
                    new Identity { Id = ErikaId, Name = "Erika Mustermann", UserName = "erika", Email = "erika@example.com" }
                );
                db.StatusCategories.AddRange
                (
                    new StatusCategory { Id = Guid.NewGuid(), Name = "ToDo", Color = "#fff", IsDefault = true },
                    new StatusCategory { Id = Guid.NewGuid(), Name = "InProgress", Color = "#fff" },
                    new StatusCategory { Id = Guid.NewGuid(), Name = "Done", Color = "#fff" }
                );
                db.SaveChanges();
            }

            ImportTarget.Close = _ => true;

            var fake = new FakeAtlassian();

            AtlasClient.Transport = () => fake;

            return fake;
        }

        /// <summary>
        /// Runs an import to its end.
        /// </summary>
        public static AtlasJob Import(string connection, string key, bool update = false, bool restricted = false, Guid? workspaceId = null)
        {
            var job = new AtlasJob
            {
                OwnerId = AdminId,
                Options = new AtlasImportOptions { Connection = connection, Key = key, Update = update, RestrictedComments = restricted, WorkspaceId = workspaceId }
            };

            AtlasHub.ImportManager.Run(job);

            return job;
        }

        /// <summary>
        /// Opens the database of the test.
        /// </summary>
        public static KleeneStarDbContext Open()
        {
            return AtlasHub.OpenDatabase();
        }
    }

    /// <summary>
    /// The database provider of the tests, found by the name of this assembly.
    /// </summary>
    public static class InMemoryDbContextFactory
    {
        private static readonly ConcurrentDictionary<string, DbContextOptions<KleeneStarDbContext>> _options = new();

        /// <summary>
        /// Opens a context.
        /// </summary>
        /// <param name="connectionString">The name of the database.</param>
        /// <returns>The context.</returns>
        public static KleeneStarDbContext Create(string connectionString)
        {
            return new KleeneStarDbContext(_options.GetOrAdd(connectionString, name => new DbContextOptionsBuilder<KleeneStarDbContext>()
                .UseInMemoryDatabase(name)
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options));
        }
    }
}
