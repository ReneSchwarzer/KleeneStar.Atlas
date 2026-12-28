using KleeneStar.Import.Atlas.WebMarkup;
using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Translates the fields of a Jira issue into fields and values of its class. A field appears
    /// in a class once the first issue fills it, so the many fields a project never uses stay away.
    /// </summary>
    internal sealed partial class JiraFields
    {
        /// <summary>
        /// The key of the field that names the people without an account here.
        /// </summary>
        public const string People = "people";

        /// <summary>
        /// The fields that are read elsewhere, computed by Jira or say nothing outside of it.
        /// </summary>
        private static readonly HashSet<string> _handled =
        [
            "summary", "description", "issuetype", "project", "status", "priority", "assignee", "reporter", "creator", "created", "updated", "labels", "attachment", "comment", "issuelinks",
            "subtasks", "parent", "security", "votes", "watches", "worklog", "progress", "aggregateprogress", "timetracking", "aggregatetimeoriginalestimate", "aggregatetimeestimate",
            "aggregatetimespent", "workratio", "lastViewed", "thumbnail", "issuekey", "archiveddate", "archivedby", "statuscategorychangedate"
        ];

        private static readonly Dictionary<string, string> _hours = new()
        {
            ["timeoriginalestimate"] = "Original estimate (h)",
            ["timeestimate"] = "Remaining estimate (h)",
            ["timespent"] = "Time spent (h)"
        };

        /// <summary>The custom fields that say nothing outside of Jira.</summary>
        private static readonly string[] _internal =
        [
            "gh-lexo-rank", "gh-global-rank", "gh-epic-color", "gh-epic-status", "devsummary", "devsummarycf", "gh-epic-link", "jpo-custom-field-parent", "vp-origin", "sd-request-participants",
            "sd-customer-organizations"
        ];

        private readonly Dictionary<string, (string Name, JsonElement Schema)> _known;
        private readonly AtlasJob _job;
        private readonly AtlasPeople _people;
        private readonly ImportTarget _target;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="fields">The answer of <c>/rest/api/2/field</c>.</param>
        /// <param name="target">The workspace.</param>
        /// <param name="people">Finds the accounts.</param>
        /// <param name="job">The import.</param>
        public JiraFields(JsonElement fields, ImportTarget target, AtlasPeople people, AtlasJob job)
        {
            _known = fields.Entries().Where(x => x.Text("id") is not null).DistinctBy(x => x.Text("id")).ToDictionary(x => x.Text("id"), x => (x.Text("name"), x.At("schema")));
            _target = target;
            _people = people;
            _job = job;
        }

        /// <summary>
        /// Returns the ids of the fields that name the parent of an issue: the epic link of the
        /// boards and the parent link of the portfolio.
        /// </summary>
        public IEnumerable<string> ParentFields => _known.Where(x => Custom(x.Value.Schema) is "gh-epic-link" or "jpo-custom-field-parent").Select(x => x.Key);

        /// <summary>
        /// Fills the values of an issue.
        /// </summary>
        /// <param name="issue">The issue.</param>
        /// <param name="item">The object to fill.</param>
        /// <param name="convert">Writes a rendered text as a stored document.</param>
        public void Apply(JsonElement issue, ImportObject item, Func<string, string> convert)
        {
            var strangers = new List<string>();
            var fields = issue.At("fields");

            if (fields.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            foreach (var (role, id) in new[] { ("Reporter", "reporter"), ("Creator", "creator"), ("Assignee", "assignee") })
            {
                var person = fields.At(id);

                if (person.Exists() && _people.Find(person) is null)
                {
                    strangers.Add($"{role}: {AtlasPeople.Name(person)}");
                }
            }

            // a user field holds the name of the account, as the forms store it
            Set(item, "reporter", "Reporter", FieldType.User, _people.Find(fields.At("reporter"))?.Name);

            foreach (var member in fields.EnumerateObject().Where(x => !_handled.Contains(x.Name)))
            {
                var (name, schema) = _known.GetValueOrDefault(member.Name, (member.Name, default));

                if (_internal.Contains(Custom(schema)))
                {
                    continue;
                }

                if (!member.Value.Exists() || (member.Value.ValueKind == JsonValueKind.Array && member.Value.GetArrayLength() == 0))
                {
                    Clear(item, member.Name);

                    continue;
                }

                Field(item, member.Name, name ?? member.Name, schema, member.Value, issue.Text("renderedFields", member.Name), convert, strangers);
            }

            Set(item, People, "Original people", FieldType.Text, string.Join("; ", strangers.Distinct()));
        }

        /// <summary>
        /// Translates one field.
        /// </summary>
        private void Field(ImportObject item, string id, string name, JsonElement schema, JsonElement value, string rendered, Func<string, string> convert, List<string> strangers)
        {
            var type = schema.Text("type");
            var items = schema.Text("items");
            var custom = Custom(schema);

            if (_hours.TryGetValue(id, out var title))
            {
                Set(item, id, title, FieldType.Number, (value.Number() / 3600d).ToString("0.##", CultureInfo.InvariantCulture));
            }
            else if (custom == "gh-sprint")
            {
                Choose(item, id, name, true, value.Entries().Select(Sprint));
            }
            else if (custom == "labels")
            {
                Set(item, id, name, FieldType.Tag, string.Join(',', value.Entries().Select(x => x.Text()?.Replace(',', ' ')).Where(x => !string.IsNullOrWhiteSpace(x))), true);
            }
            else if (custom == "textarea" || id == "environment")
            {
                Set(item, id, name, FieldType.RichText, rendered is null ? value.Text() : convert(rendered));
            }
            else if (type is "date" or "datetime")
            {
                Set(item, id, name, FieldType.Date, value.Moment()?.ToString("o", CultureInfo.InvariantCulture));
            }
            else if (type == "number")
            {
                Set(item, id, name, FieldType.Number, value.ValueKind == JsonValueKind.Number ? value.GetDouble().ToString(CultureInfo.InvariantCulture) : null);
            }
            else if (type == "user" || items == "user")
            {
                var people = value.ValueKind == JsonValueKind.Array ? value.Entries().ToList() : [value];
                var found = people.Select(x => (Person: x, Identity: _people.Find(x))).ToList();

                strangers.AddRange(found.Where(x => x.Identity is null).Select(x => $"{name}: {AtlasPeople.Name(x.Person)}"));
                Set(item, id, name, FieldType.User, string.Join(';', found.Where(x => x.Identity is not null).Select(x => x.Identity.Name).Distinct()), items == "user");
            }
            else if (type == "option-with-child")
            {
                var child = value.Text("child", "value");

                Set(item, id, name, FieldType.Text, child is null ? value.Text("value") : $"{value.Text("value")} / {child}");
            }
            else if (type is "option" or "resolution" or "version")
            {
                Choose(item, id, name, false, [value.Text("value") ?? value.Text("name")]);
            }
            else if (items is "option" or "version" or "component")
            {
                Choose(item, id, name, true, value.Entries().Select(x => x.Text("value") ?? x.Text("name")));
            }
            else if (Plain(value) is { Length: > 0 } text)
            {
                Set(item, id, name, FieldType.Text, text);
            }
            else
            {
                _job.Note("field", name);
            }
        }

        private void Set(ImportObject item, string id, string name, FieldType type, string value, bool multiple = false)
        {
            if (string.IsNullOrEmpty(value))
            {
                Clear(item, id);

                return;
            }

            item.Values[_target.Field(item.Class, id, name, type, multiple).Id] = value;
        }

        private void Choose(ImportObject item, string id, string name, bool multiple, IEnumerable<string> choices)
        {
            var names = choices.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();

            if (names.Count == 0)
            {
                Clear(item, id);

                return;
            }

            var field = _target.Field(item.Class, id, name, FieldType.Selection, multiple);

            item.Values[field.Id] = ImportTarget.Choose(item.Class, field, names);
        }

        /// <summary>
        /// Empties a field that exists, for an issue whose field was emptied since the last run.
        /// </summary>
        private void Clear(ImportObject item, string id)
        {
            var fieldId = _target.FieldId(item.Class, id);

            if (item.Class.Fields.ContainsKey(fieldId))
            {
                item.Values[fieldId] = string.Empty;
            }
        }

        /// <summary>
        /// Returns the last part of the type of a custom field, the one its plugin gave it.
        /// </summary>
        private static string Custom(JsonElement schema)
        {
            return schema.Text("custom")?.Split(':')[^1] ?? string.Empty;
        }

        /// <summary>
        /// Returns the name of a sprint, which Jira 8 writes as the text of a Java object.
        /// </summary>
        private static string Sprint(JsonElement value)
        {
            return value.Text("name") ?? SprintName().Match(value.Text() ?? string.Empty).Groups[1].Value;
        }

        /// <summary>
        /// Returns a value of an unknown type when it has an obvious text.
        /// </summary>
        private static string Plain(JsonElement value)
        {
            return value.ValueKind switch
            {
                JsonValueKind.Array => string.Join(", ", value.EnumerateArray().Select(Plain).Where(x => !string.IsNullOrEmpty(x))),
                JsonValueKind.Object => value.Text("value") ?? value.Text("name") ?? value.Text("displayName"),
                _ => value.Text()
            };
        }

        [GeneratedRegex(@"[\[,]name=(.*?)(?:,(?:startDate|endDate|goal|completeDate|activatedDate|sequence|state|rapidViewId|autoStartStop|synced|id)=|\]$)")]
        private static partial Regex SprintName();
    }
}
