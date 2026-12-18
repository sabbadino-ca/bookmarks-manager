# Bookmarks Manager

One place for all bookmarks (Edge, Chrome, personal and work profiles), on desktop and Android.

- Add a bookmark with a bookmarklet (desktop) or with the Android **Share** menu (installed PWA).
- A background worker makes an AI recap of each page: the server reads the page, and Claude Opus 5.5 writes the recap from the full text (`claude -p --agent bookmark-recap`).
- AI search: a Claude Code agent with only read tools (Read, Grep, Glob) searches a copy of your bookmark files (`claude -p --agent bookmark-search`).
- Tree view: create, rename, move (drag and drop or "Move to…"), delete.

Claude access: **no Anthropic API key**. The app runs Claude Code in headless mode with a long-lived OAuth token (`CLAUDE_CODE_OAUTH_TOKEN`, from `claude setup-token`, Claude subscription).

The design and the decisions are in [PLAN.md](PLAN.md).

## Structure

| Path | Content |
|---|---|
| `src/BookmarksManager.Api` | ASP.NET Core 10 minimal API. Serves the frontend from `wwwroot`. Starts the Claude Code CLI. |
| `src/BookmarksManager.Web` | React + Vite + Mantine PWA. `npm run build` writes into the API `wwwroot`. |
| `tests/BookmarksManager.Tests` | xUnit tests (store, tree rules, recap worker, search, CLI runner, HTTP API). |
| `agents/` | The Claude Code agents: `bookmark-recap.md`, `bookmark-search.md`. |
| `Dockerfile` | Container image: .NET runtime + API + frontend + pinned Claude Code + agent files. |
| `tools/make-icons.mjs` | Makes the PWA PNG icons. |

## Storage

Each user has one folder on disk (`Storage:LocalPath`, production `/home/data`). It is the master copy of the data:

```
/README.md                 layout description for the search agent
/folders/{id}.json         folder (parentId gives the tree)
/bookmarks/{id}.json       bookmark
/recaps/{bookmarkId}.json  AI recap (or the error, with all the details, if it failed)
```

The API keeps an in-memory cache. Run only **one** App Service instance.

`Storage:Mode`: `Local` (production and development) or `InMemory` (tests).

## Claude Code

- **Token:** on a computer with a Claude subscription, run `claude setup-token`. The token is valid for about one year: make a new one before it expires. Set it as `CLAUDE_CODE_OAUTH_TOKEN`. Do **not** set `ANTHROPIC_API_KEY` or `ANTHROPIC_AUTH_TOKEN` (the CLI would use them in place of the token).
- **Agents:** the CLI finds the agents in `<HOME>/.claude/agents/`. The app starts the CLI with `HOME` = `Claude:CliHome` (container: `/app/claude-home`; empty: the HOME of the app user).
- **Tools:** the tool list is only in the agent files. The app reads the first event of each run and stops the run if the tools are not exactly the expected ones. `StructuredOutput` is the internal tool of `--json-schema`: keep it in the `tools` list of both agents.
- **Isolation:** the search agent works on a copy of the user's folder in a temporary folder. `--permission-mode dontAsk` refuses reads outside it, and deny rules block the data root, `/app` and `/proc`.
- **Errors:** a failed recap shows the error in the tree, and the full details (page data or CLI data, stack trace) in the detail panel. An expired token gives "Claude Code is not logged in, or the token is expired or not valid".
- **Usage limits:** recaps and searches use the limits of the subscription. On a usage limit, the recap stays pending and is tried again after `Claude:RateLimitRetryMinutes`.
- **Terms of use:** a subscription token is for the subscriber's own use. Check the terms before other persons use the app.

## Run locally

Requirements: .NET 10 SDK, Node.js 22, Claude Code (logged in, or `CLAUDE_CODE_OAUTH_TOKEN` set).

1. Copy the agents: `mkdir -p ~/.claude/agents && cp agents/*.md ~/.claude/agents/`
   (Windows: also set `Claude:CliPath` to the full path of `claude.exe`).
2. Make a user. In Development, the store folder is `.data-dev/`:
   ```sh
   dotnet run --project src/BookmarksManager.Api -- add-user <id>
   ```
   The command prints the API key one time, and the 3 settings for the user. For local runs, keep them in user secrets:
   ```sh
   cd src/BookmarksManager.Api
   dotnet user-secrets set "Users:0:Id" "<id>"
   dotnet user-secrets set "Users:0:KeyHash" "<hash>"
   dotnet user-secrets set "Users:0:MemoryStoreId" "<store id>"
   ```
3. Start the API: `dotnet run --project src/BookmarksManager.Api --launch-profile http` (http://localhost:5218).
4. Frontend:
   - with hot reload: `cd src/BookmarksManager.Web && npm install && npm run dev` (proxy `/api` to port 5218), or
   - built into the API: `npm run build`, then open http://localhost:5218.
5. Tests: `dotnet test` (the CLI runner tests use a fake `claude` script; they run on Linux and macOS).

## Admin commands

```sh
dotnet run --project src/BookmarksManager.Api -- add-user <id>          # new user + store folder
dotnet run --project src/BookmarksManager.Api -- export --all <dir>     # backup of all users as JSON
dotnet run --project src/BookmarksManager.Api -- import --all <dir>     # write an export into the store folders
```

`import` writes `<dir>/<userId>.json` into the folder named by the user's `MemoryStoreId` setting (the settings do not change). It skips a folder that is not empty.

## Migration from v1 (memory stores, API key)

v1 kept the data in Claude Managed Agents memory stores. This version has no API access, so export the data one last time with the v1 code:

1. `git checkout 44130dc` (the last v1 version), then with `ANTHROPIC_API_KEY` set and the `Users__*` settings of production:
   `dotnet run --project src/BookmarksManager.Api -- export --all ./export --Storage:Mode=Claude`
2. Go back to the current version: `git checkout main`.
3. Copy `./export` to the server (or run there), then: `dotnet run --project src/BookmarksManager.Api -- import --all ./export --Storage:LocalPath=/home/data`.
   In the container: `dotnet BookmarksManager.Api.dll import --all /home/export` (SSH console of the App Service).

## Deploy to Azure App Service (container)

1. Make a Linux **Web App for Containers** (plan B2 or higher: each Claude Code run is a separate process), **Always On** = on, 1 instance.
2. App settings:
   - `WEBSITES_ENABLE_APP_SERVICE_STORAGE=true` (persistent `/home`, where `/home/data` is), `WEBSITES_PORT=8080`
   - `CLAUDE_CODE_OAUTH_TOKEN`
   - for each user: `Users__N__Id`, `Users__N__KeyHash`, `Users__N__MemoryStoreId`
   - remove `ANTHROPIC_API_KEY`, `Claude__SearchAgentId`, `Claude__SearchEnvironmentId` (v1).
3. Registry: the workflow pushes the image to `ghcr.io/<owner>/<repo>`. Make the package public, or give the Web App a GitHub token with `read:packages` (Deployment Center > Registry settings).
4. GitHub: repository variable `AZURE_WEBAPP_NAME`, secret `AZURE_WEBAPP_PUBLISH_PROFILE`.
   The workflow `.github/workflows/deploy.yml` builds, tests, builds the image and deploys it on each push to `main`.
5. Backup: the disk has no version history. Use App Service backup, or `export --all` on a schedule.
