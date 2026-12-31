![KleeneStar](https://raw.githubusercontent.com/kleenestar-project/.github/main/docs/assets/img/banner.png)

# KleeneStar.Import.Atlas - Import from Jira and Confluence

**KleeneStar.Import.Atlas** is an optional plugin that imports projects from Atlassian Jira and spaces from Atlassian Confluence into **KleeneStar**, preserving structure, relations, attachments and metadata. It is not part of the KleeneStar host: an installation that wants it installs the package. It reads **Server and Data Center from version 8**, from the running installation or from a backup; cloud installations are not supported. The source is only read, never changed.

## What It Offers

- **Jira** - a project becomes a workspace: issue types become classes with fields and workflows, issues keep their keys, comments, attachments, links and hierarchy.
- **Confluence** - pages become documents in their tree, blog posts become posts, with labels, comments, attachments and converted macros.
- **Two sources** - the REST interface of the installation, or its backup: the XML backup of Jira, the XML space export of Confluence. What came from one is recognized in the other.
- **Repeatable** - a second run adds what is missing instead of duplicating it, and overwrites earlier imports on request only.
- **Closed by default** - a new workspace is open to administrators only, and restricted issues and pages stay restricted.
- **A report** - whatever has no counterpart is named, not dropped silently.

## Installing

A Release build writes the package described by `KleeneStar.Import.Atlas.spec`. The repository is cloned beside the workspace folder `KleeneStar`, which holds the repositories of the host (its `install.sh` and `install.ps1` create it); the project references name that folder:

```
git clone -b develop https://github.com/ReneSchwarzer/KleeneStar.Atlas.git
dotnet build KleeneStar/KleeneStar/src/KleeneStar -c Release
dotnet build KleeneStar.Atlas/src/KleeneStar.Import.Atlas -c Release
```

Copy `KleeneStar.Atlas/pkg/Release/KleeneStar.Import.Atlas.<version>.wxp` into the `packages` folder of the server. The host and the package have to come from the same state of the sources. The first build provides the packager, which is part of every WebExpress host; packing runs on Windows.

Earlier versions of the KleeneStar host brought the plugin along. After an update of such an installation the package has to be installed; the plugin keeps its id, so its settings, the access tokens in the environment and everything imported stay valid.

## Connecting

The package places `kleenestar.import.atlas.settings.json` in the settings folder of the server, unless one is there already. Name the installations there and pass the personal access token by environment variable, then restart:

```json
"Connections": {
  "jira": { "Product": "Jira", "Url": "https://jira.example.com" },
  "wiki": { "Product": "Confluence", "Url": "https://wiki.example.com/confluence" }
}
```

```
WEBEXPRESS_Plugins__kleenestar.import.atlas__Connections__jira__AccessToken=<token>
WEBEXPRESS_Plugins__kleenestar.import.atlas__Connections__wiki__AccessToken=<token>
```

To read a backup, name the folder its ZIP files are put into instead of the address, or beside it. The attachments of Jira are not part of its backup; copy its folder `data/attachments` beside the ZIP file as `attachments`:

```json
"jira": { "Product": "Jira", "Backup": "data/atlas/jira", "TimeZone": "Europe/Berlin" },
"wiki": { "Product": "Confluence", "Backup": "data/atlas/confluence" }
```

*Settings → Jira and Confluence* tests the connections, starts an import and shows its report. Details, limits and the recommended order are in `docs/kleenestar.import.atlas.md`.

## For Developers

| Path                                        | Content
|---------------------------------------------|--------------------------------------------------------------
| `KleeneStar.Import.Atlas.spec`              | The WebExpress package
| `src/KleeneStar.Import.Atlas/WebAtlas`      | Client, settings, reading of Jira and Confluence, writing into KleeneStar
| `src/KleeneStar.Import.Atlas/WebBackup`     | Reading of the backups, in the shape the REST interfaces answer
| `src/KleeneStar.Import.Atlas/WebMarkup`     | Conversion of HTML, the storage format and wiki markup into editor documents
| `src/KleeneStar.Import.Atlas/WebManager`    | The queue of imports
| `src/KleeneStar.Import.Atlas/WWW`           | The settings page and its endpoints
| `src/KleeneStar.Import.Atlas.Test`          | Tests against a simulated Jira and Confluence

```
dotnet build KleeneStar.Atlas/src/KleeneStar.Import.Atlas.slnx
KleeneStar.Atlas/src/KleeneStar.Import.Atlas.Test/bin/Debug/net11.0/KleeneStar.Import.Atlas.Test.exe
```

## Legal & Licensing

**KleeneStar.Import.Atlas** is released under the `MIT License`. Atlassian, Jira and Confluence are trademarks of Atlassian; this project is not affiliated with Atlassian.

# AI transparency notice

Parts of this software, its documentation, and its assets were created with the assistance of AI-based tools, including large language models. AI-assisted contributions are reviewed by the project maintainer before they are included.
