using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using System.Xml.Linq;

namespace KleeneStar.Import.Atlas.WebBackup
{
    /// <summary>
    /// A workflow as Jira stores it: the description of an OSWorkflow, whose steps stand for the
    /// statuses.
    /// </summary>
    internal sealed class JiraWorkflow
    {
        private readonly Dictionary<string, List<(string Name, string To)>> _transitions = [];

        private JiraWorkflow()
        {
        }

        /// <summary>
        /// Gets the ids of the statuses in the order of the steps.
        /// </summary>
        public IReadOnlyCollection<string> Statuses => _transitions.Keys;

        /// <summary>
        /// Returns the transitions that leave a status.
        /// </summary>
        /// <param name="status">The id of the status.</param>
        /// <returns>Names and target statuses, or <see langword="null"/> when the workflow does
        /// not have the status.</returns>
        public IReadOnlyList<(string Name, string To)> Transitions(string status)
        {
            return _transitions.GetValueOrDefault(status);
        }

        /// <summary>
        /// Reads a workflow.
        /// </summary>
        /// <param name="descriptor">The XML.</param>
        /// <returns>The workflow, or <see langword="null"/> when it cannot be read.</returns>
        public static JiraWorkflow Parse(string descriptor)
        {
            XElement root;

            try
            {
                using var reader = XmlReader.Create(new StringReader((descriptor ?? string.Empty).Trim()), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, CheckCharacters = false });

                root = XElement.Load(reader);
            }
            catch (XmlException)
            {
                return null;
            }

            var statuses = new Dictionary<string, string>();

            foreach (var step in root.Elements("steps").Elements("step"))
            {
                var status = step.Elements("meta").FirstOrDefault(x => x.Attribute("name")?.Value == "jira.status.id")?.Value.Trim();

                if (step.Attribute("id")?.Value is { } id && !string.IsNullOrEmpty(status))
                {
                    statuses[id] = status;
                }
            }

            if (statuses.Count == 0)
            {
                return null;
            }

            var workflow = new JiraWorkflow();
            var common = root.Elements("common-actions").Elements("action")
                .Where(x => x.Attribute("id") is not null)
                .GroupBy(x => x.Attribute("id").Value)
                .ToDictionary(x => x.Key, x => x.First());
            var global = root.Elements("global-actions").Elements("action").ToList();

            foreach (var step in root.Elements("steps").Elements("step").Where(x => statuses.ContainsKey(x.Attribute("id")?.Value ?? string.Empty)))
            {
                var from = statuses[step.Attribute("id").Value];
                var actions = step.Elements("actions").Elements("action")
                    .Concat(step.Elements("actions").Elements("common-action").Select(x => common.GetValueOrDefault(x.Attribute("id")?.Value ?? string.Empty)).Where(x => x is not null))
                    .Concat(global);

                // a step of -1 stays where it is; that is no way out
                workflow._transitions[from] =
                [
                    .. actions
                        .Select(x => (Name: x.Attribute("name")?.Value, To: statuses.GetValueOrDefault(x.Elements("results").Elements("unconditional-result").FirstOrDefault()?.Attribute("step")?.Value ?? string.Empty)))
                        .Where(x => !string.IsNullOrWhiteSpace(x.Name) && x.To is not null && x.To != from)
                        .Distinct()
                ];
            }

            return workflow;
        }
    }
}
