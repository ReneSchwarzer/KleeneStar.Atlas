![KleeneStar](https://raw.githubusercontent.com/kleenestar-project/.github/main/docs/assets/img/banner.png)

# Import from Jira and Confluence

The plugin `KleeneStar.Atlas` reads Atlassian Jira and Confluence, Server or Data Center from version 8, and writes projects and spaces into workspaces. It asks the running installation through its REST interface, or reads a backup: the XML backup of Jira, the XML export of a space of Confluence. An older version and a cloud installation are refused. The page is *Settings → Jira and Confluence*, for administrators of the installation only.

The plugin is optional. The KleeneStar host does not reference it, and neither the solution, the container image nor the install scripts of KleeneStar know it; it is installed as a [package](#package).

## Settings

Everything stands under `Plugins:kleenestar.atlas`:

|Key                                |Meaning
|-----------------------------------|----------------------------------------------------------------------
|`Connections:<name>:Product`       |`Jira` or `Confluence`
|`Connections:<name>:Url`           |Base address, with the context path when there is one
|`Connections:<name>:AccessToken`   |Personal access token, sent as `Bearer`. Keep it in an environment variable
|`Connections:<name>:UserName`, `Password` |For installations without personal access tokens
|`Connections:<name>:Backup`        |A ZIP file, or a folder that is searched for them; relative to the folder the server runs in
|`Connections:<name>:TimeZone`      |Time zone of the server the backup comes from, such as `Europe/Berlin`
|`Users:<Atlassian user name>`      |User name or e-mail address of the account here; empty says that there is none
|`MaxAttachmentMegabytes`           |Larger files are left out and named in the report (25)
|`PageSize`, `DelayMilliseconds`    |Entries per request (50), pause between two requests (0)

**The name of a connection is part of the identity of everything imported.** After renaming one, the next import creates everything a second time.

The import sees what the connected account may read. For a complete import, use an account that may browse the whole project or space, restricted content included.

## Installation or backup

A connection names an address, a backup or both. The page lists what each offers. The ids are the same either way: what came from the installation is found again in its backup and the other way round, as long as it is **the same connection**. A backup serves for a server that is switched off already, for a rehearsal, and where nobody may open a connection; everything else is easier from the running installation.

|             |Jira                                             |Confluence
|-------------|-------------------------------------------------|--------------------------------------------
|Create it    |*System → Backup system*                         |*Space settings → Export space → XML*, with attachments
|Holds        |All projects                                     |The space; a site export works too
|Attachments  |Not in it. Copy the folder `data/attachments` of the home directory beside the ZIP file as `attachments` |In it
|Transitions  |From the description of the workflow. The built-in one is not described; every way stays open and the report says so |-

- **Put the files into the folder on the server.** There is no upload, and no page takes a path: the folder is named in the settings alone. A new file is found without a restart, and nothing is changed or deleted in the folder.
- **A backup holds everything**, whatever the access rights in the source. Restrictions and security levels are taken over as with the installation, but the file itself, with the password hashes of everybody, needs protection. The import does not read those hashes. Delete the file once it is no longer needed.
- **Times carry no time zone** in a backup. `TimeZone` counts, else the zone an export of Confluence names, else the one of this server. The report names the zone used.
- **Reading a backup** for the list happens once per file in the background and takes minutes for several gigabytes. The texts of the chosen project or space are held in memory during the import.
- A backup of the cloud and one of a version before 8 are refused, as far as the file tells either.
- Texts of Jira are wiki markup in a backup, which the plugin reads itself; small differences from the text Jira shows are possible.
- Service projects: when a backup says about no comment whether customers may read it, all are imported as internal.

Atlassian documents neither format as an interface. The reading of the Confluence export was checked against exports from other installations, the one of the Jira backup against a rebuilt file only. **Rehearse the import of a Jira backup** and compare a few issues before relying on it.

## Recommended procedure

1. Create the accounts, or connect LDAP, first. People are recognized by `Users`, by e-mail address or by user name, never by display name. An import creates no accounts.
2. Pause automation rules and webhooks of an existing target workspace: they react to imported objects.
3. Import the Jira project, then the Confluence space, when both go into the same workspace. Issues keep their numbers that way, before pages take keys.
4. Read the report, assign the groups of the security levels, then grant access to the workspace.

## Target

A **new workspace** takes over key and name. It is given to the administrators alone before it is created. A key that is taken is refused; choose that workspace as the target instead. In an **existing workspace** its own permissions apply; an archived one is refused. An issue keeps its key when the prefix is the one of the workspace; otherwise it gets the next key and the original one is kept as an alias. The numbers of the Jira project are reserved from the start of the import, so whatever is created meanwhile gets a number behind them.

## What comes over

|Jira                         |KleeneStar
|-----------------------------|-------------------------------------------------------------------------
|Issue type                   |Class; a field is added once an issue fills it
|Statuses and transitions     |Workflow of the class, by status category. From a running Jira, transitions are sampled from an issue per status; a status without a sample leaves every way out open, and the report says so
|Issue                        |Object with key, state, assignee, creator, labels, creation time and time of last change
|Epic, parent, sub-task       |Hierarchy
|Issue links, remote links    |Relations and web links
|Security level               |Security level without groups: nobody sees those objects until groups are assigned
|Comments                     |Comments; restricted ones are left out, or become internal ones on request. Internal comments of a service project stay internal
|Attachments                  |Attachments, pictures in texts included

|Confluence                   |KleeneStar
|-----------------------------|-------------------------------------------------------------------------
|Page                         |Document, in the tree of the space
|Blog post                    |Blog post
|Start page                   |Home page of the workspace when it has none and the page is not restricted, else a document. A workspace filled from Jira before has one
|Read restriction, inherited ones included |Security level *Restricted (Confluence)* without groups
|Comments                     |Comments with one level of replies
|Labels, attachments          |Tags, attachments
|Page layouts, `section` and `column` |Columns beside each other, their widths as shares of twelve. Columns inside other columns, and more than six in a row, stand below each other; the report names the page
|`include`, `excerpt-include`  |The add-on `ks-include` with the key of the page. An excerpt includes the whole page, which the report names. A page that is not imported, one of another space included, becomes a link
|`children`, `pagetree`        |The add-on `ks-children` with its depth, at most six levels; a page tree shows the levels it opened with. A tree below another page lists the pages below its own page instead, which the report names
|Other macros                 |Converted where the editor has a counterpart; otherwise the text is kept and the macro named in the report

A person without an account stays readable: comments name their author, and an object lists its people in the field *Original people*.

**Not imported:** the history of issues and versions of pages, worklogs (only the time spent), watchers, sprints as records of their own, drafts and archived pages, page templates, and permissions of the source.

## Running and repeating

Imports run one after the other in the background. State and report live in memory; a restart of the server ends a running import, and starting it again continues it. Every record's id is derived from the connection and the Atlassian id (`AtlasId`), so a repeated import finds what it wrote:

- **Without update** only what is missing is added. Objects deleted here come back.
- **With update** title, text, fields, state and assignee are overwritten with the source, changes made here included. The time of last change is then the time of the import. A restriction is taken over but never lifted.
- An object moved to another workspace stays there.

## Package

`KleeneStar.Atlas.spec` describes the WebExpress package; a Release build on Windows writes it to `pkg/Release/` with the packager of a built KleeneStar host (`-p:PackageHost=<KleeneStar.exe>` names another one). The package holds the assembly of the plugin alone: core, model and framework are the host's, and a second copy beside them would bring types the host does not know. The project references therefore exclude their runtime assets.

Earlier versions of the KleeneStar host shipped the plugin under the name `KleeneStar.Import.Atlas`. An installation updated from one of them needs the package from then on, and what was set up under the old id `kleenestar.import.atlas` moves to `kleenestar.atlas`:

- Carry the connections, users and limits over from `kleenestar.import.atlas.settings.json` to `kleenestar.atlas.settings.json`, and delete the old file.
- Rename the environment variables of the access tokens to `WEBEXPRESS_Plugins__kleenestar.atlas__Connections__<name>__AccessToken`.
- Remove a package `KleeneStar.Import.Atlas` that was installed before.

Keep the names of the connections: the ids of everything imported are derived from them, not from the id of the plugin, so a repeated import finds its records again.

The server unpacks a package put into its `packages` folder and places the settings file in its settings folder, without overwriting one that is there. The plugin depends on KleeneStar, KleeneStar never on the plugin: it is granted no access to internals, uses the public types of core and model only, and opens the database through the public factory of the model (`AtlasHub.OpenDatabase`). It is compiled against these types, so host and package come from the same state of the sources.
