using KleeneStar.Core;
using KleeneStar.Core.WebParameter;
using KleeneStar.Core.WebRestApi;
using KleeneStar.Import.Atlas.WebAtlas;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WebExpress.WebCore.Internationalization;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebMessage;
using WebExpress.WebCore.WebRestApi;

namespace KleeneStar.Import.Atlas.WWW.Api._1_.Atlas
{
    /// <summary>
    /// The imports: <c>GET</c> lists them with progress and report, <c>POST</c> starts one,
    /// <c>DELETE ?id=</c> stops one. Administrators of the installation only.
    /// </summary>
    [Title("kleenestar.import.atlas:api.title")]
    public sealed class Index : IRestApi
    {
        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        public Index()
        {
        }

        /// <summary>
        /// The fields of the form. Its switches arrive as JSON booleans, from other clients also as
        /// text; a type that takes only one of them would make the whole payload unreadable.
        /// </summary>
        public sealed class Payload
        {
            /// <summary>Gets or sets the id of the project or space.</summary>
            public string Source { get; set; }

            /// <summary>Gets or sets the id of the workspace, empty for a new one.</summary>
            public string Target { get; set; }

            /// <summary>Gets or sets whether known objects are brought up to date.</summary>
            public JsonElement Update { get; set; }

            /// <summary>Gets or sets whether files are taken.</summary>
            public JsonElement Attachments { get; set; }

            /// <summary>Gets or sets whether comments are taken.</summary>
            public JsonElement Comments { get; set; }

            /// <summary>Gets or sets whether restricted comments are taken as internal ones.</summary>
            public JsonElement Restricted { get; set; }
        }

        /// <summary>
        /// Lists the imports, or answers the presets of the form.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        [Method(RequestMethod.GET)]
        public IResponse Retrieve(IRequest request)
        {
            if (!AccountAuthorization.IsAdministrator(request))
            {
                return new ResponseForbidden();
            }

            if (JsonApi.IsFormLoad(request))
            {
                return JsonApi.Json(new
                {
                    data = new { source = string.Empty, target = Guid.Empty.ToString(), update = false, attachments = true, comments = true, restricted = false }
                });
            }

            return JsonApi.Json(new { jobs = AtlasHub.ImportManager.GetJobs().Select(x => Describe(x, request)) });
        }

        /// <summary>
        /// Starts an import.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer; it leads back to the page, which shows the progress.</returns>
        [Method(RequestMethod.POST)]
        public IResponse Start(IRequest request)
        {
            if (!AccountAuthorization.IsAdministrator(request))
            {
                return new ResponseForbidden();
            }

            var payload = JsonApi.Read<Payload>(request);
            var source = JsonApi.ParseId(payload?.Source) is { } sourceId ? AtlasHub.ImportManager.GetSource(sourceId) : null;

            if (source is null)
            {
                return Refuse(request, "source");
            }

            var target = JsonApi.ParseId(payload.Target) is { } targetId && targetId != Guid.Empty ? targetId : (Guid?)null;

            if (target is not null && CoreHub.WorkspaceManager.GetWorkspace(target.Value) is null)
            {
                return Refuse(request, "workspace");
            }

            if (AtlasHub.ImportManager.GetJobs().Any(x => x.IsActive && x.Options.Connection == source.Connection && x.Options.Key == source.Key))
            {
                return Refuse(request, "busy");
            }

            var job = AtlasHub.ImportManager.Start(new AtlasImportOptions
            {
                Connection = source.Connection,
                Key = source.Key,
                Backup = source.Backup,
                WorkspaceId = target,
                Update = IsSet(payload.Update),
                Attachments = IsSet(payload.Attachments),
                Comments = IsSet(payload.Comments),
                RestrictedComments = IsSet(payload.Restricted)
            }, CoreHub.SessionManager.GetCurrentIdentityId(request));

            return new RestApiCreatedResult
            {
                Data = new { id = job.Id },
                Uri = CoreHub.GetUri<global::KleeneStar.Import.Atlas.WWW.Settings.Atlas.Index>()?.ToString()
            }.ToResponse();
        }

        /// <summary>
        /// Stops an import. What it wrote stays.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        [Method(RequestMethod.DELETE)]
        public IResponse Cancel(IRequest request)
        {
            if (!AccountAuthorization.IsAdministrator(request))
            {
                return new ResponseForbidden();
            }

            if (JsonApi.ParseId(request.GetParameter("id")?.Value) is not { } id || AtlasHub.ImportManager.GetJob(id) is not { } job)
            {
                return new ResponseNotFound();
            }

            job.Cancel();

            return new ResponseNoContent();
        }

        /// <summary>
        /// Describes an import in the reader's language.
        /// </summary>
        private static object Describe(AtlasJob job, IRequest request)
        {
            string Translate(string key) => I18N.Translate(request, key);

            var workspace = job.WorkspaceId is { } id ? CoreHub.WorkspaceManager.GetWorkspace(id) : null;
            var counts = job.Counts;

            return new
            {
                id = job.Id,
                title = $"{job.Options.Connection} · {job.Options.Key}",
                state = job.State.ToString().ToLowerInvariant(),
                active = job.IsActive,
                progress = Math.Round(job.Progress * 100),
                phase = job.Phase.Text(Translate),
                problem = job.Problem?.Text(Translate),
                counts = Enum.GetValues<AtlasCount>()
                    .Where(x => counts.GetValueOrDefault(x) > 0)
                    .Select(x => new { label = Translate("kleenestar.import.atlas:count." + x.ToString().ToLowerInvariant()), value = counts[x] }),
                notes = job.Notes.Select(x => x.Text(Translate)),
                workspace = workspace is null ? null : new
                {
                    name = workspace.Name,
                    uri = CoreHub.GetUri<global::KleeneStar.Core.WWW.Workspaces._workspacekey_.Index>()?.BindParameters(new WorkspaceKeyParameter(workspace.Key))?.ToString()
                }
            };
        }

        private static IResponse Refuse(IRequest request, string problem)
        {
            return JsonApi.Refuse(I18N.Translate(request, "kleenestar.import.atlas:problem." + problem));
        }

        internal static bool IsSet(JsonElement value)
        {
            return value.ToString().Trim().ToLowerInvariant() is "true" or "on" or "1";
        }
    }
}
