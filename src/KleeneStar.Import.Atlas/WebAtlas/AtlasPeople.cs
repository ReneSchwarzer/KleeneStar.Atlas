using KleeneStar.Core;
using KleeneStar.Model.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using WebExpress.WebIndex.Queries;

namespace KleeneStar.Import.Atlas.WebAtlas
{
    /// <summary>
    /// Finds the accounts of the people an answer names.
    /// </summary>
    /// <remarks>
    /// Somebody is recognized by the assignment in the settings, by the e-mail address or by the
    /// user name - never by the display name, which two people may share. Nobody gets an account
    /// through an import.
    /// </remarks>
    internal sealed class AtlasPeople
    {
        private readonly Dictionary<string, Identity> _byName;
        private readonly Dictionary<string, Identity> _byMail;
        private readonly AtlasSettings _settings;
        private readonly AtlasJob _job;

        /// <summary>
        /// Initializes a new instance of the class.
        /// </summary>
        /// <param name="settings">The settings with the assignments.</param>
        /// <param name="job">The import whose report names who was not found.</param>
        public AtlasPeople(AtlasSettings settings, AtlasJob job)
        {
            var identities = CoreHub.IdentityManager.GetIdentities(new Query<Identity>()).ToList();

            _settings = settings;
            _job = job;
            _byName = Index(identities, x => x.UserName);
            _byMail = Index(identities, x => x.Email);
        }

        /// <summary>
        /// Returns the account of a person.
        /// </summary>
        /// <param name="person">The person as Jira or Confluence describes them.</param>
        /// <returns>The account, or <see langword="null"/>.</returns>
        public Identity Find(JsonElement person)
        {
            if (!person.Exists())
            {
                return null;
            }

            var name = Login(person);
            var mail = person.Text("emailAddress") ?? person.Text("email");
            Identity identity;

            if (name is not null && _settings.Users.TryGetValue(name, out var assigned))
            {
                // an empty assignment says that the name belongs to nobody here
                identity = string.IsNullOrWhiteSpace(assigned) ? null : Lookup(assigned.Trim(), assigned.Trim());
            }
            else
            {
                identity = Lookup(name, mail);
            }

            if (identity is null)
            {
                _job.Note("person", Name(person), name ?? string.Empty);
            }

            return identity;
        }

        /// <summary>
        /// Returns the account of a person who can be given work.
        /// </summary>
        /// <param name="person">The person.</param>
        /// <returns>The account when it is active, or <see langword="null"/>.</returns>
        public Identity FindActive(JsonElement person)
        {
            return Find(person) is { State: IdentityState.Active } identity ? identity : null;
        }

        /// <summary>
        /// Returns the name a person is shown by.
        /// </summary>
        /// <param name="person">The person.</param>
        /// <returns>The name.</returns>
        public static string Name(JsonElement person)
        {
            return person.Text("displayName") ?? Login(person) ?? "?";
        }

        private static string Login(JsonElement person)
        {
            return person.Text("name") ?? person.Text("username") ?? person.Text("key") ?? person.Text("userKey");
        }

        private Identity Lookup(string name, string mail)
        {
            return (mail is not null ? _byMail.GetValueOrDefault(mail) : null) ?? (name is not null ? _byName.GetValueOrDefault(name) : null);
        }

        /// <summary>
        /// Lists the accounts by a value; a value two of them share identifies nobody.
        /// </summary>
        private static Dictionary<string, Identity> Index(IEnumerable<Identity> identities, Func<Identity, string> value)
        {
            return identities
                .Where(x => !string.IsNullOrWhiteSpace(value(x)))
                .GroupBy(x => value(x).Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(x => x.Count() == 1)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        }
    }
}
