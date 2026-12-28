using KleeneStar.Core;
using KleeneStar.Core.WebControl;
using KleeneStar.Core.WebPermission;
using KleeneStar.Core.WebRestApi;
using KleeneStar.Import.Atlas.WebAtlas;
using System;
using System.Linq;
using WebExpress.WebApp.WebApiControl;
using WebExpress.WebApp.WebControl;
using WebExpress.WebApp.WebData;
using WebExpress.WebApp.WebScope;
using WebExpress.WebApp.WebSettingPage;
using WebExpress.WebCore.Internationalization;
using WebExpress.WebCore.WebAttribute;
using WebExpress.WebCore.WebHtml;
using WebExpress.WebCore.WebMessage;
using WebExpress.WebCore.WebPage;
using WebExpress.WebCore.WebSettingPage;
using WebExpress.WebUI.WebControl;
using WebExpress.WebUI.WebIcon;

namespace KleeneStar.Import.Atlas.WWW.Settings.Atlas
{
    /// <summary>
    /// The settings page that connects Jira and Confluence, starts imports and shows how far they
    /// are. Administrators of the installation only.
    /// </summary>
    [Title("kleenestar.import.atlas:page.title")]
    [WebIcon<IconFileImport>]
    [SettingGroup<SettingGroupGeneralGeneral>()]
    [SettingSection(SettingSection.Primary)]
    [Policy<global::WebExpress.WebCore.WebPolicies.AuthenticatedAccessPolicy>]
    [Scope<IScopeAdmin>]
    public sealed class Index : ISettingPage<VisualTreeWebAppSetting>, IScopeAdmin
    {
        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        public Index()
        {
        }

        /// <summary>
        /// Builds the page.
        /// </summary>
        /// <param name="renderContext">The render context.</param>
        /// <param name="visualTree">The visual tree.</param>
        public void Process(IRenderContext renderContext, VisualTreeWebAppSetting visualTree)
        {
            if (!AccountAuthorization.IsAdministrator(renderContext.Request))
            {
                throw PageAuthorization.Refuse();
            }

            string Translate(string key) => I18N.Translate(renderContext, "kleenestar.import.atlas:" + key);

            var panel = visualTree.Content.MainPanel;
            var usable = AtlasHub.Settings.Usable;

            panel.AddPrimary(new ControlText()
            {
                Text = _ => Translate("page.description"),
                TextColor = _ => new PropertyColorText(TypeColorText.Secondary),
                Margin = _ => new PropertySpacingMargin(PropertySpacing.Space.None, PropertySpacing.Space.None, PropertySpacing.Space.Three, PropertySpacing.Space.Two)
            });

            if (usable.Count == 0)
            {
                panel.AddPrimary(new ControlAlert("kleenestar-atlas-unconfigured")
                {
                    Text = _ => Translate("page.unconfigured"),
                    BackgroundColor = _ => new PropertyColorBackgroundAlert(TypeColorBackgroundAlert.Warning),
                    Dismissibility = _ => TypeDismissibilityAlert.None
                });
            }

            if (AtlasHub.Settings.Connections.Count > 0)
            {
                AddConnections(panel, Translate, usable.Count > 0);
            }

            if (usable.Count > 0)
            {
                AddForm(panel);
            }

            AddJobs(panel, Translate);
        }

        /// <summary>
        /// Lists the connections in effect, never a token or password.
        /// </summary>
        private static void AddConnections(IControlWebAppMain panel, Func<string, string> translate, bool testable)
        {
            var table = new ControlTable("kleenestar-atlas-connections") { Striped = _ => TypeStripedTable.Row }
                .AddColumn(translate("connection.name"))
                .AddColumn(translate("connection.product"))
                .AddColumn(translate("connection.address"))
                .AddColumn(translate("connection.signin"))
                .AddColumn(translate("connection.backup"));

            foreach (var connection in AtlasHub.Settings.Connections.Values.Where(x => x is not null).OrderBy(x => x.Name))
            {
                var name = connection.Name;
                var product = connection.Product.ToString();
                var address = connection.BaseUri?.ToString() ?? "-";
                var signin = !connection.IsConfigured && connection.HasBackup && connection.BaseUri is null ? "-" : translate(!connection.IsConfigured ? "connection.missing" : string.IsNullOrWhiteSpace(connection.AccessToken) ? "connection.basic" : "connection.token");

                var backup = connection.HasBackup ? connection.Backup : "-";

                table.AddRow
                (
                    new ControlTableCell() { Text = _ => name },
                    new ControlTableCell() { Text = _ => product },
                    new ControlTableCell() { Text = _ => address },
                    new ControlTableCell() { Text = _ => signin },
                    new ControlTableCell() { Text = _ => backup }
                );
            }

            panel.AddPrimary(Heading("page.connections"));
            panel.AddPrimary(table);

            if (!testable)
            {
                return;
            }

            var form = new ControlDataForm("kleenestar-atlas-test-form")
            {
                ServiceFactory = _ => DataServiceDescriptor.FormData(CoreHub.GetUri<global::KleeneStar.Import.Atlas.WWW.Api._1_.Atlas.Connections>()?.ToString()),
                Method = _ => RequestMethod.POST
            };

            form.AddPrimaryButton(new ControlFormItemButtonSubmit()
            {
                Text = _ => "kleenestar.import.atlas:page.test",
                Icon = _ => new IconPlug()
            });
            panel.AddPrimary(form);
        }

        /// <summary>
        /// Adds the form that starts an import.
        /// </summary>
        private static void AddForm(IControlWebAppMain panel)
        {
            var form = new ControlDataForm("kleenestar-atlas-import-form")
            {
                ServiceFactory = _ => DataServiceDescriptor.FormData(CoreHub.GetUri<global::KleeneStar.Import.Atlas.WWW.Api._1_.Atlas.Index>()?.ToString()),
                Method = _ => RequestMethod.POST,
                SuccessAction = _ => TypeRestFormSuccess.FollowUri
            };

            form.Add(new ControlDataFormItemInputSelection("kleenestar-atlas-source")
            {
                Name = _ => "source",
                Label = _ => "kleenestar.import.atlas:form.source",
                Help = _ => "kleenestar.import.atlas:form.source.help",
                Required = _ => true,
                ServiceFactory = _ => DataServiceDescriptor.QueryData(CoreHub.GetUri<global::KleeneStar.Import.Atlas.WWW.Api._1_.Atlas.Sources>()?.ToString())
            });
            form.Add(new ControlDataFormItemInputSelection("kleenestar-atlas-target")
            {
                Name = _ => "target",
                Label = _ => "kleenestar.import.atlas:form.target",
                Help = _ => "kleenestar.import.atlas:form.target.help",
                StickySelection = _ => true,
                ServiceFactory = _ => DataServiceDescriptor.QueryData(CoreHub.GetUri<global::KleeneStar.Import.Atlas.WWW.Api._1_.Atlas.Workspaces>()?.ToString())
            });

            foreach (var name in new[] { "attachments", "comments", "restricted", "update" })
            {
                form.Add(new ControlFormItemInputCheck("kleenestar-atlas-" + name)
                {
                    Name = _ => name,
                    Label = _ => "kleenestar.import.atlas:form." + name,
                    Help = _ => $"kleenestar.import.atlas:form.{name}.help",
                    Layout = _ => TypeLayoutCheck.Switch
                });
            }

            form.AddPrimaryButton(new ControlFormItemButtonSubmit()
            {
                Text = _ => "kleenestar.import.atlas:form.start",
                Icon = _ => new IconFileImport(),
                Color = _ => new PropertyColorButton(TypeColorButton.Primary)
            });

            panel.AddPrimary(Heading("form.heading"));
            panel.AddPrimary(form);
        }

        /// <summary>
        /// Adds the element the script draws the imports into.
        /// </summary>
        private static void AddJobs(IControlWebAppMain panel, Func<string, string> translate)
        {
            var host = new HtmlElementTextContentDiv() { Class = "wx-kleenestar-atlas-jobs ks-transfer" };

            host.AddUserAttribute("data-uri", CoreHub.GetUri<global::KleeneStar.Import.Atlas.WWW.Api._1_.Atlas.Index>()?.ToString());

            foreach (var label in new[] { "none", "cancel", "open", "notes" })
            {
                host.AddUserAttribute("data-label-" + label, translate("jobs." + label));
            }

            panel.AddPrimary(Heading("jobs.heading"));
            panel.AddPrimary(new ControlNode(host, "kleenestar-atlas-jobs"));
        }

        private static ControlText Heading(string key)
        {
            return new ControlText()
            {
                Text = _ => "kleenestar.import.atlas:" + key,
                Format = _ => TypeFormatText.H5,
                Margin = _ => new PropertySpacingMargin(PropertySpacing.Space.None, PropertySpacing.Space.None, PropertySpacing.Space.Four, PropertySpacing.Space.Two)
            };
        }
    }
}
