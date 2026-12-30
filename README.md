# MCP Launcher

[Русский](README.ru.md)

Windows tray app to launch and manage MCP servers for 1C:Enterprise / 1C:EDT projects: per-project Docker stacks, presets, ports, and Cursor (`mcp.json`) setup.

## Features

- **Project list** with MCP server status (green / yellow / red)
- **Automatic availability checks** on a configurable interval
- **Per-server launch mode** in the catalog: Local Docker, 1C:EDT, or External. The main window groups preset servers into “Project servers” and “Multi-project servers” (by the “Multi-project stack” flag)
- **Start servers only**: Start never opens Grok Build / Cursor; it starts unavailable preset servers (local Docker containers and 1C:EDT with the project workspace)
- **Open in Grok Build** as a separate action; if servers are down, the launcher can offer to start them first
- **No PowerShell scripts**: Docker work is built in (`DockerControl.cs`, docker CLI)
- **Start only needed containers**: `docker start` for unavailable preset containers (and dependencies such as `neo4j__<project>`); other projects are left alone
- **Stop**: `docker stop` only for the project’s own containers (and their neo4j); multi-project containers and 1C:EDT are not closed by default (multi-project stop requires confirmation)
- **Several projects at once**: each project has its own host ports (see Port layout)
- **Run at Windows startup** via the registry
- **One Docker Desktop group per project**: project containers use compose project `mcp-<slug>`
- **Single instance**: a second launch focuses the existing tray app
- **Minimize to tray**, collapsible operation log, remembered window layout
- **Project stack scaffolding**: on save, missing stack folders/files (`config.env`, start/stop scripts, `graph\docker-compose.yml`, `metadata` / `bases`) are created; `.cursor\mcp.json` is created only if missing

Default paths such as `D:\MCP` and `D:\EDT\...` are **examples and configurable** — set them in settings / project cards for your machine.

## Download

Download the latest release from [GitHub Releases](https://github.com/Mikuslas/mcp-launcher/releases/latest): unzip the zip to any folder and run `MCPLauncher.exe`. The exe is not code-signed, so Windows SmartScreen may show a warning. You can also [build from source](#build) with `build.bat`.

## Screenshots

![Main window](docs/screenshots/main-window.png)

Main window: project list and the project's MCP servers with status.

![MCP server catalog](docs/screenshots/catalog.png)

MCP server catalog: key and URL templates.

## Requirements

- Windows 7 / 8 / 10 / 11
- .NET Framework 4.x (already included in Windows 10/11; build uses `csc.exe`)
- Docker Desktop (for projects with local Docker MCP servers)
- Grok Build (Cursor)

## Build

Open **cmd** in the project folder and run:

```cmd
build.bat
```

The script locates the C# compiler from .NET Framework and produces `MCPLauncher.exe`:

```
C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
```

or the 32-bit Framework path if the 64-bit compiler is missing.

## Install

1. Copy `MCPLauncher.exe` (from the [release zip](https://github.com/Mikuslas/mcp-launcher/releases/latest) or your own [build](#build)) anywhere
2. On first run, `MCPLauncher.settings.json` is created next to the exe with defaults
3. Or copy `MCPLauncher.settings.example.json` to `MCPLauncher.settings.json` and edit paths for your machine

Do **not** commit real `MCPLauncher.settings.json`, `MCPLauncher.catalog.json`, or `config.env` / `.env` files — they hold local paths and secrets.

## Settings

`MCPLauncher.settings.json` lives **next to the exe**. Example:

```json
{
  "McpRootPath": "D:\\MCP",
  "GrokBuildPath": "%LOCALAPPDATA%\\Programs\\cursor\\Cursor.exe",
  "RunAtStartup": false,
  "PollIntervalSeconds": 5,
  "StartTimeoutSeconds": 180,
  "MinimizeToTray": true,
  "EdtExePath": "",
  "Projects": [
    {
      "Name": "MyProject",
      "ProjectFolder": "D:\\EDT\\MyProject\\GIT",
      "StackFolder": "",
      "EdtWorkspacePath": "D:\\EDT\\MyProject\\EDT"
    }
  ]
}
```

### Global parameters

| Parameter | Description | Default |
|-----------|-------------|---------|
| `McpRootPath` | MCP root (stacks under `stack/projects/<name>`) | `D:\MCP` (configurable) |
| `GrokBuildPath` | Path to Cursor / Grok Build | `%LOCALAPPDATA%\Programs\cursor\Cursor.exe` |
| `RunAtStartup` | Start with Windows | `false` |
| `PollIntervalSeconds` | Status poll interval | `5` |
| `StartTimeoutSeconds` | Wait timeout when starting servers | `180` |
| `MinimizeToTray` | Minimize to tray instead of the taskbar | `true` |
| `EdtExePath` | Path to `1cedt.exe` when the workspace is not in 1C:EDT Start | auto-detected when possible |

### Project parameters

| Parameter | Description |
|-----------|-------------|
| `Name` | Display name |
| `ProjectFolder` | Project folder (contains `.cursor/mcp.json`) |
| `StackFolder` | Optional stack folder (default `<McpRoot>/stack/projects/<Name>`) |
| `EdtWorkspacePath` | 1C:EDT workspace (folder with `.metadata`, e.g. `D:\EDT\MyProject\EDT`) |
| `Presets` | Presets: name + catalog server Ids |
| `ActivePreset` | Selected preset |
| `ServerKeys` | Server Id → exact key in `mcp.json` |
| `UrlOverrides` | Server Id → exact URL when it differs from the catalog template |
| `Parameters` | Name/value pairs for `{NAME}` substitution in URLs/keys (e.g. `CODE_METADATA_PORT` = `8100`, `PROJECT` = `myproject`) |

## Server catalog and presets

`MCPLauncher.catalog.json` next to the exe is the catalog of unique MCP servers. Each entry has `Id`, `Name`, `BaseKey` (key template for `mcp.json`), `LaunchMode`, `Kind`, `IsMultiProject`, and `UrlTemplate`.

**LaunchMode:**

| LaunchMode | UI | Behavior |
|------------|-----|----------|
| `LocalDocker` | Local Docker | Starts a container on this machine |
| `Edt` | 1C:EDT | Opens 1C:EDT with the project workspace; MCP runs inside EDT |
| `External` | External | Nothing to start (remote host such as `mcp.test.com`, or Docker you do not manage) |

**Multi-project stack** (`IsMultiProject`): shared containers are started with `docker start` and are not stopped with the project’s Stop button (unless you confirm stopping multi-project servers). Project-owned containers start and stop with the project; ports come from the project’s Parameters table.

`BaseKey` and `UrlTemplate` may contain `{NAME}` placeholders filled from project Parameters (then safe keys from `config.env`, then stack defaults). Example: `http://localhost:{CODE_METADATA_PORT}/mcp`, `1c-code-metadata-mcp-{PROJECT_KEY}`.

Never put real tokens in the catalog. For headers use env placeholders, e.g. `Authorization = Bearer ${env:MY_MCP_TOKEN}` (replace with your variable name; put the real token in the environment, not in git).

### Project Parameters and `{NAME}`

On the project card → **Parameters** tab: editable name/value table. Substitution order for each `{NAME}`:

1. Project Parameters table
2. Safe keys from `stack\projects\<Project>\config.env` (`*_PORT`, `PATH_*`, `PROJECT_SLUG`, `CODE_METADATA_*` — **not** `LICENSE_KEY` / tokens / passwords)
3. Stack defaults (`CODE_METADATA_PORT` 8000, `GRAPH_PORT` 8006, `EDT_MCP_PORT` 8765, `NEO4J_HTTP_PORT` 7474, `NEO4J_BOLT_PORT` 7687)

Missing port parameters are allocated as free ports with respect to other projects. Do not store secrets in Parameters — settings are plain text.

### Applying a preset

**Apply preset** and **Open in Grok Build** rebuild `<ProjectFolder>\.cursor\mcp.json` from the selected preset (keys/headers from catalog rules; content is written only when it actually changes). Entries removed by a preset are kept in `.cursor\mcp.launcher-store.json` (added to the project repo’s `.git\info\exclude`). Access tokens never go into the launcher catalog and are never logged.

## Which MCP servers it works with

The launcher is **not tied to any vendor**. It works with any MCP server reachable by URL. The launcher itself needs no third-party Docker images or licenses.

### Connect your own server

Example: a server at `http://localhost:9000/mcp`.

1. Open the **server catalog** and add an entry.
2. Fill **Name**, **Key in mcp.json (template)**, and **Address (template)** — e.g. `http://localhost:9000/mcp`.
3. Choose **Launch mode**:

**Local Docker** — set **Docker container (optional)** to your container’s name. The launcher starts and stops that existing container. Create it once yourself, for example:

```cmd
docker create --name my-mcp-server -p 9000:9000 your-org/your-mcp-image:tag
```

If the container does not exist, Start reports that the launcher does not know how to create it. From scratch, the launcher can create only the built-in stack containers listed below.

**External** — run the server however you like (Docker is optional). The launcher only writes it to `mcp.json` and shows whether the URL responds.

If **Multi-project stack** is on, a project’s **Stop** does not stop that server unless you confirm.

stdio servers in `mcp.json` (entries with `command` instead of `url`) are recognized and shown, but the launcher does not start or HTTP-check them — the editor client does.

### Ready-made 1C servers (comol)

For these, the launcher can also **create** the containers. Images and license variable names below are taken from the code. Each server needs its own license key from the author: [vibecoding1c.ru/mcp_server](https://vibecoding1c.ru/mcp_server) (docs: [docs.onerpa.ru/mcp-servery-1c](https://docs.onerpa.ru/mcp-servery-1c)). Put keys in `stack\shared\config.env` — **do not commit** that file. This project is not affiliated with their author and does not distribute the images or keys.

| Server | Docker image | License variable |
|--------|--------------|------------------|
| Code Metadata | `comol/1c_code_metadata_mcp` | `LICENSE_KEY_CODEMETADATA` |
| Graph Metadata (+ Neo4j) | `comol/1c_graph_metadata` | `LICENSE_KEY_GRAPH` |
| SyntaxCheck | `comol/1c_syntaxcheck_mcp` | `LICENSE_KEY_SYNTAX` |
| Help/Docs | `comol/1c_help_mcp` | `LICENSE_KEY_HELP` |
| Templates | `comol/template-search-mcp` | `LICENSE_KEY_TEMPLATES` |
| CodeChecker | `comol/1c-code-checker` | `LICENSE_KEY_CODECHECKER` |
| SSL/BSP | `comol/mcp_ssl_server` | `LICENSE_KEY_SSL` |
| QA | `comol/qa_mcp` (or `QA_IMAGE`) | `LICENSE_KEY_QA` |
| KD20 | `comol/1c_conversion_data_mcp` | `LICENSE_KEY_KD20` |

CodeChecker also needs a separate env file for its 1C AI token (`ONEC_AI_TOKEN_ENV_FILE`, default `%USERPROFILE%\.mcp-secrets\1c-code-checker.env`). KD20 also needs `KD20_WORKSPACE`.

Before using the graph server, copy this repo’s `stack\projects\_template` folder to `<McpRootPath>\stack\projects\_template`. The release zip with the exe does not include it.

## Project stack layout

Under `McpRootPath` (default `D:\MCP`, configurable):

```
D:\MCP\
├── stack\
│   ├── shared\
│   │   └── config.env          # shared licenses / tokens (local only; not in git)
│   └── projects\
│       ├── _template\          # copy from this repo (graph compose example)
│       │   └── graph\
│       │       └── docker-compose.yml
│       └── <Project>\
│           ├── config.env      # project ports and PATH_* (local only)
│           ├── graph\
│           │   └── docker-compose.yml
│           └── ...
└── bases\
    └── <Project>\              # project data volumes
```

Project EDT sources typically live under a configurable tree such as `D:\EDT\<Name>\GIT` with workspace `D:\EDT\<Name>\EDT`.

## Port layout (example)

Each project should use its own host ports (Parameters / `config.env`). Example layout:

| Project | CodeMetadata | Graph | Neo4j HTTP / Bolt |
|---------|--------------|-------|-------------------|
| ProjectA | 8100 | 8106 | 7174 / 7187 |
| ProjectB | 8200 | 8206 | 7274 / 7287 |
| MyProject | 8300 | 8306 | 7374 / 7387 |

Container ownership uses names like `1c_code_metadata_mcp__projecta` and compose labels `mcp-projecta` / `mcp_graph_projecta`. If a port answers but belongs to another project, status shows **Busy: \<project\>**.

## How MCP checks work

1. Read `<ProjectFolder>\.cursor\mcp.json`
2. For each `url` server, send an HTTP request (3s timeout) **including** `headers` from mcp.json / catalog
3. Any HTTP response (including 401/404/405) means reachable
4. Connection errors / timeouts mean unavailable
5. `${env:VAR}` in headers is resolved from process env, then HKCU/HKLM Environment; if a variable is missing, the request is **not** sent
6. Header **values** are never logged (they may contain tokens)

For a remote server (e.g. `https://mcp.test.com/mcp`), put the token in an environment variable such as `MY_MCP_TOKEN=<TOKEN>` and reference it from headers as `${env:MY_MCP_TOKEN}`.

## Start / Stop / Open in Grok Build

- **Start**: starts unavailable local Docker / 1C:EDT servers for the active preset; does not open Grok Build
- **Stop**: stops project-owned containers; multi-project-only stop asks for confirmation
- **Open in Grok Build**: refreshes `mcp.json`, optionally starts missing local servers, then opens Cursor on the project folder

Containers created by the launcher use `--restart no` so they start only via the launcher, not automatically with Docker Desktop.

**CLI check (no start):** `MCPLauncher.exe /containers [Project]` writes `%TEMP%\MCPLauncher-containers.txt`.

## Contributing

Please read [CONTRIBUTING.md](CONTRIBUTING.md).

- Target **C# 5** for the built-in Windows `csc.exe` (no string interpolation `$""`, no `?.`, `nameof`, tuples, or `out var`)
- JSON via `System.Web.Extensions.JavaScriptSerializer`
- Keep client/personal data out of the tree: use neutral examples (`MyProject`, `ProjectA`, `<TOKEN>`)
- Do not commit real settings, catalogs, or env files
- Prefer small, focused changes; update both `README.md` and `README.ru.md` when docs change

## License

MIT License. Copyright (c) 2026 Nicholas Mikuslas.

See [LICENSE](LICENSE).
