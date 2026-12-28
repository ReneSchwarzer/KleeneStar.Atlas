using KleeneStar.Core.WebRestApi;
using KleeneStar.Import.Atlas.WebAtlas;
using System.Collections.Generic;
using System.Linq;
using WebExpress.WebApp.WebRestApi;
using WebExpress.WebCore.Internationalization;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebMessage;
using WebExpress.WebCore.WebRestApi;

namespace KleeneStar.Import.Atlas.WWW.Api._1_.Atlas
{
    /// <summary>
    /// Tests address, credentials and backups of every connection.
    /// </summary>
    [Title("kleenestar.import.atlas:page.test")]
    public sealed class Connections : IRestApi
    {
        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        public Connections()
        {
        }

        /// <summary>
        /// Answers the load of the form, which has no fields.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The answer.</returns>
        [Method(RequestMethod.GET)]
        public IResponse Retrieve(IRequest request)
        {
            return AccountAuthorization.IsAdministrator(request) ? JsonApi.EmptyForm() : new ResponseForbidden();
        }

        /// <summary>
        /// Signs in to every installation.
        /// </summary>
        /// <param name="request">The request.</param>
        /// <returns>The versions, or what went wrong.</returns>
        [Method(RequestMethod.POST)]
        public IResponse Test(IRequest request)
        {
            if (!AccountAuthorization.IsAdministrator(request))
            {
                return new ResponseForbidden();
            }

            string Translate(string key) => I18N.Translate(request, key);

            var connections = AtlasHub.Settings.Usable;

            if (connections.Count == 0)
            {
                return JsonApi.Refuse(Translate("kleenestar.import.atlas:page.unconfigured"));
            }

            var good = new List<string>();
            var bad = new List<string>();

            foreach (var connection in connections)
            {
                foreach (var (usable, note) in AtlasHub.ImportManager.TestBackups(connection))
                {
                    (usable ? good : bad).Add(note.Text(Translate));
                }

                if (!connection.IsConfigured)
                {
                    continue;
                }

                try
                {
                    var version = AtlasHub.ImportManager.Test(connection);

                    good.Add(new AtlasNote(version is null ? "test.unknown" : "test.ok", connection.Name, version ?? string.Empty).Text(Translate));
                }
                catch (AtlasException ex)
                {
                    bad.Add(ex.Problem.Text(Translate));
                }
            }

            return bad.Count > 0
                ? JsonApi.Refuse(string.Join(" ", bad.Concat(good)))
                : new RestApiCrudResultUpdate { Message = string.Join(" ", good) }.ToResponse();
        }
    }
}
