using KleeneStar.Core;
using KleeneStar.Core.WebRestApi;
using KleeneStar.Model;
using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using WebExpress.WebApp.WebRestApi;
using WebExpress.WebCore.Internationalization;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebMessage;
using WebExpress.WebIndex.Queries;
using WebExpress.WebIndex.Wql;

namespace KleeneStar.Import.Atlas.WWW.Api._1_.Atlas
{
    /// <summary>
    /// Offers the workspaces an import can write into, and a new one as the first entry.
    /// </summary>
    [Title("kleenestar.import.atlas:form.target")]
    public sealed class Workspaces : RestApiSelection<Workspace>
    {
        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        public Workspaces()
        {
        }

        /// <summary>
        /// Gets the query mode the database can translate.
        /// </summary>
        protected override WqlQueryMode QueryMode => WqlQueryMode.Translatable;

        /// <summary>
        /// Creates the context the query runs in.
        /// </summary>
        /// <returns>The database context.</returns>
        protected override IQueryContext CreateContext()
        {
            return ModelHub.CreateDbContext();
        }

        /// <summary>
        /// Narrows by the name.
        /// </summary>
        /// <param name="filter">The search text.</param>
        /// <param name="query">The query.</param>
        /// <param name="request">The request.</param>
        /// <returns>The narrowed query.</returns>
        protected override IQuery<Workspace> Filter(string filter, IQuery<Workspace> query, IRequest request)
        {
            return string.IsNullOrWhiteSpace(filter) || filter == "null" ? query : query.WhereContainsIgnoreCase(x => x.Name, filter);
        }

        /// <summary>
        /// Returns the workspaces that hold objects of their own.
        /// </summary>
        /// <param name="query">The query.</param>
        /// <param name="context">The query context.</param>
        /// <param name="request">The request.</param>
        /// <returns>The entries.</returns>
        protected override IEnumerable<RestApiSelectionItem> RetrieveItems(IQuery<Workspace> query, IQueryContext context, IRequest request)
        {
            if (!AccountAuthorization.IsAdministrator(request))
            {
                return [];
            }

            return
            [
                new RestApiSelectionItem { Id = Guid.Empty, Text = I18N.Translate(request, "kleenestar.import.atlas:form.target.new"), Icon = "fas fa-plus" },
                .. CoreHub.WorkspaceManager
                    .GetWorkspaces(query, context)
                    .AsEnumerable()
                    .Where(x => !x.Abstract && x.State == WorkspaceState.Active)
                    .Select(x => new RestApiSelectionItem { Id = x.Id, Text = $"{x.Name} ({x.Key})", Image = x.Icon?.Uri?.ToString() })
            ];
        }
    }
}
