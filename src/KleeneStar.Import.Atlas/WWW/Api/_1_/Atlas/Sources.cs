using KleeneStar.Core.WebRestApi;
using KleeneStar.Import.Atlas.WebManager;
using System;
using System.Collections.Generic;
using System.Linq;
using WebExpress.WebApp.WebRestApi;
using WebExpress.WebCore.Internationalization;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebMessage;
using WebExpress.WebIndex.Queries;

namespace KleeneStar.Import.Atlas.WWW.Api._1_.Atlas
{
    /// <summary>
    /// Offers the projects and spaces of the connected installations and backups, searched by name and key.
    /// </summary>
    [Title("kleenestar.import.atlas:form.source")]
    public sealed class Sources : RestApiSelection<AtlasSource>
    {
        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        public Sources()
        {
        }

        /// <summary>
        /// Returns the sources on the page asked for. The chosen one is looked up without a page.
        /// </summary>
        /// <param name="query">The query with the paging.</param>
        /// <param name="context">The query context.</param>
        /// <param name="request">The request.</param>
        /// <returns>The entries.</returns>
        protected override IEnumerable<RestApiSelectionItem> RetrieveItems(IQuery<AtlasSource> query, IQueryContext context, IRequest request)
        {
            if (!AccountAuthorization.IsAdministrator(request))
            {
                return [];
            }

            var search = request.GetParameter("q")?.Value?.Trim();
            var sources = AtlasHub.ImportManager.GetSources()
                .Where(x => string.IsNullOrEmpty(search) || search == "null"
                    || x.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || x.Key.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || x.Backup?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
            var backup = I18N.Translate(request, "kleenestar.import.atlas:connection.backup");

            return
            [
                .. query.Apply(sources.AsQueryable()).AsEnumerable().Select(x => new RestApiSelectionItem
                {
                    Id = x.Id,
                    Text = $"{x.Name} ({x.Key}) · {x.Connection}" + (x.Backup is null ? string.Empty : $" · {backup} {x.Backup}"),
                    Icon = x.Product == WebAtlas.AtlasProduct.Jira ? "fas fa-list-check" : "fas fa-book"
                })
            ];
        }
    }
}
