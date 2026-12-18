# Bookmarks Manager

One place for all bookmarks (Edge, Chrome, personal and work profiles), on desktop and Android.

- Add a bookmark with a bookmarklet (desktop) or with the Android **Share** menu (installed PWA).
- A background worker makes an AI recap of each page (Claude Opus 5.5, Messages API).
- AI search: a Claude Managed Agents session with only a `bash` tool searches your bookmark files in a start folder.
- Tree view: create, rename, move (drag and drop or "Move to…"), delete.

The design and the decisions are in [PLAN.md](PLAN.md).

## Structure

| Path | Content |
|---|---|
| `src/BookmarksManager.Api` | ASP.NET Core 10 minimal API. Serves the frontend from `wwwroot`. |
| `src/BookmarksManager.Web` | React + Vite + Mantine PWA. `npm run build` writes into the API `wwwroot`. |
| `tests/BookmarksManager.Tests` | xUnit tests (store, tree rules, recap worker, search, HTTP API). |
| `agents/bookmark-search` | Search agent and its sandbox environment, synced with `ant apply`. |
| `tools/make-icons.mjs` | Makes the PWA PNG icons. |

## Storage

Each user has one Claude **memory store**. It is the master copy of the data:

```
/README.md                 layout description for the search agent
/folders/{id}.json         folder (parentId gives the tree)
/bookmarks/{id}.json       bookmark
/recaps/{bookmarkId}.json  AI recap
```

The API keeps an in-memory cache. Run only **one** App Service instance.

`Storage:Mode` selects the store: `Claude` (production), `Local` (a folder on disk, for development without Anthropic access) or `InMemory`.

## Run locally

Requirements: .NET 10 SDK, Node.js 22.

1. Anthropic credentials (only for AI recaps, AI search and `Storage:Mode=Claude`):
   `ant auth login`, or set `ANTHROPIC_API_KEY`.
2. Make a user. In Development, `Storage:Mode` is `Local` (folder `.data-dev/`):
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
5. Tests: `dotnet test`.

## Search agent setup (one time)

Requires `ant` 2.18.0 or later.

```sh
ant apply --dry-run -v agents/bookmark-search/agent.md agents/bookmark-search/environment.yaml
ant apply agents/bookmark-search/agent.md agents/bookmark-search/environment.yaml
```

Commit `claude-lock.json`. Copy the agent ID and the environment ID to the settings `Claude:SearchAgentId` and `Claude:SearchEnvironmentId`.
Without these settings, `POST /api/search` returns 503.

## Admin commands

```sh
dotnet run --project src/BookmarksManager.Api -- add-user <id>          # new user + memory store
dotnet run --project src/BookmarksManager.Api -- export --all <dir>     # backup of all users as JSON
```

Add `--Storage:Mode=Claude` to use the memory stores from a Development machine.

## Deploy to Azure App Service

1. Make a Linux App Service (.NET 10, plan B1 or higher), **Always On** = on, 1 instance.
2. App settings:
   - `ANTHROPIC_API_KEY`
   - `Claude__SearchAgentId`, `Claude__SearchEnvironmentId`
   - for each user: `Users__N__Id`, `Users__N__KeyHash`, `Users__N__MemoryStoreId`
3. GitHub: repository variable `AZURE_WEBAPP_NAME`, secret `AZURE_WEBAPP_PUBLISH_PROFILE`.
   The workflow `.github/workflows/deploy.yml` builds, tests and deploys on each push to `main`.
