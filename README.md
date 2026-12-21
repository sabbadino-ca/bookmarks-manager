# Bookmarks Manager

One place for all bookmarks (Edge, Chrome, personal and work profiles), on desktop and Android.

- Add a bookmark with a bookmarklet (desktop) or with the Android **Share** menu (installed PWA).
- A background worker makes an AI recap of each page: the server reads the page, and Claude Opus 5.5 writes the recap from the full text (`claude -p --agent bookmark-recap`).
- AI search: a Claude Code agent with only read tools (Read, Grep, Glob) searches your bookmark files in place (`claude -p --agent bookmark-search`).
- Tree view: create, rename, move (drag and drop or "Move to…"), delete.

Claude access: **no Anthropic API key**. The app runs Claude Code in headless mode with a long-lived OAuth token (`CLAUDE_CODE_OAUTH_TOKEN`, from `claude setup-token`, Claude subscription).

The design and the decisions are in [PLAN.md](PLAN.md).

## Structure

| Path | Content |
|---|---|
| `src/BookmarksManager.Api` | ASP.NET Core 11 minimal API (.NET 11). Serves the frontend from `wwwroot`. Starts the Claude Code CLI. |
| `src/BookmarksManager.Web` | React + Vite + Mantine PWA. `npm run build` writes into the API `wwwroot`. |
| `tests/BookmarksManager.Tests` | xUnit tests (store, tree rules, recap worker, search, CLI runner, HTTP API). |
| `.claude/agents/` | The Claude Code agents of the app: `bookmark-recap.md`, `bookmark-search.md`. |
| `Dockerfile` | Container image: .NET runtime + API + frontend + pinned Claude Code + agent files. |
| `infra/` | Azure resources: `main.bicep`, its values in `main.bicepparam`, and `deploy.sh` (bash, run by hand). |
| `tools/make-icons.mjs` | Makes the PWA PNG icons. |

## Storage

Each user has one folder on disk (`Storage:LocalPath`: production `/home/bookmarks/data`, development `.data-dev/`). It is the master copy of the data:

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
- **Workspace:** every `claude` run starts in the Claude workspace (`Claude:WorkspacePath`): the folder that contains `.claude/` (agents, and any skills or settings) and the data folder, side by side. `claude -p --agent <name>` chooses the agent file by the `name` in its frontmatter. A search run starts in the user's own folder (`data/<id>/`): the CLI finds the agent in the `.claude/agents` of a parent folder, and the agent reads the files without `--add-dir`.

  | | Workspace | `.claude/` | Data |
  |---|---|---|---|
  | Development | repository root | `.claude/` of the repository | `.data-dev/` |
  | Container | `/home/bookmarks` | copied from the image once, at app start | `/home/bookmarks/data` |

  The copy at start exists only because the persistent `/home` disk of App Service hides the files that the image puts under `/home` (`Claude:SeedPath`). Note: your own Claude Code sessions in this repository also see the two agents, and the settings in the repository `.claude/` apply to the app's runs in development.
- **Tools:** the tool list is only in the agent files. The app reads the first event of each run and stops the run if the tools are not exactly the expected ones. `StructuredOutput` is the internal tool of `--json-schema`: keep it in the `tools` list of both agents.
- **Isolation:** the working directory of a search is the user's own folder. With `--permission-mode dontAsk`, Read, Grep and Glob outside the working directory are refused: the folders of all other users, `.claude`, `/proc` (process environment) and all other files. There is no rule per user, so this works for any number of users.
- **Errors:** a failed recap shows the error in the tree, and the full details (page data or CLI data, stack trace) in the detail panel. An expired token gives "Claude Code is not logged in, or the token is expired or not valid".
- **Usage limits:** recaps and searches use the limits of the subscription. On a usage limit, the recap stays pending and is tried again after `Claude:RateLimitRetryMinutes`.
- **Terms of use:** a subscription token is for the subscriber's own use. Check the terms before other persons use the app.

## Run locally

Requirements: .NET 11 SDK (11.0.100 or later), Node.js 22, Claude Code (logged in, or `CLAUDE_CODE_OAUTH_TOKEN` set).

1. Windows only: set `Claude:CliPath` to the full path of `claude.exe` (the app starts the CLI without a shell). The default value is `claude`. Use user secrets:
   ```sh
   cd src/BookmarksManager.Api
   dotnet user-secrets set "Claude:CliPath" "<full path of claude.exe>"
   ```
   To find the path, run `where.exe claude` (PowerShell: `(Get-Command claude).Source`).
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
   - with hot reload: `cd src/BookmarksManager.Web && npm install && npm run dev` (proxy `/api` to port 5218), then open http://localhost:5173 (the Vite default port), or
   - built into the API: `npm run build`, then open http://localhost:5218.
5. Tests: `dotnet test` (the CLI runner tests use a fake `claude` script; they run on Linux and macOS). In a Linux container without `/run/user/<uid>`, set `VSTEST_ARTIFACTS_BASE_DIRECTORY=/tmp` to remove the VSTest artifacts warning.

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
3. Copy `./export` to the server (or run there), then: `dotnet run --project src/BookmarksManager.Api -- import --all ./export --Storage:LocalPath=/home/bookmarks/data`.
   In the container: `dotnet BookmarksManager.Api.dll import --all /home/export` (SSH console of the App Service; the settings already point to `/home/bookmarks/data`).

## Deploy to Azure App Service (container)

Two parts:

| Part | What | How |
|---|---|---|
| Azure resources | Container registry (Basic), App Service plan (Linux, B2, 1 instance), Web App for Containers, all app settings | `infra/main.bicep`, deployed by hand with `infra/deploy.sh` from your computer |
| App | Build, test, image, deploy | GitHub workflow `.github/workflows/deploy.yml`, on each push to `main` (or manual start) |

GitHub has no Azure management rights: it only pushes the image to the registry (registry user and password) and deploys it with the publish profile.

### 1. Azure resources (first time, and after each change of `infra/` or of the users)

Requirements: bash (Git Bash on Windows, Linux, macOS or WSL), Azure CLI logged in (`az login`) with **Owner** on the subscription or the resource group (the template gives the Web App the AcrPull role), optional GitHub CLI (`gh auth login`) in this repository.

The values of the deploy are in files, not in script options:

| File | In git | Contents |
|---|---|---|
| `infra/main.bicepparam` | yes | Region, plan size, name of the Web App (required: the script stops without it), optional name of the registry |
| `infra/users.local.json` | no | The users (template: `infra/users.example.json`) |
| environment / prompt | no | The token: `CLAUDE_CODE_OAUTH_TOKEN`. If it is not set, the script asks for it (the text does not show). |

1. Copy `infra/users.example.json` to `infra/users.local.json` and put the users in it (`add-user` prints the values).
2. In `infra/main.bicepparam`, set `param webAppName = '<name>'` (remove the `//`). Change the other values if necessary.
3. Run, from the repository root:
   ```bash
   ./infra/deploy.sh --set-github-secrets
   # other options: --resource-group <name> (default rg-bookmarks-manager; use the same name at each run), --help
   ```
   The script checks `main.bicepparam` and the users on your computer first (`Id` and `MemoryStoreId` not empty, `KeyHash` 64 characters). Then it creates the resource group, deploys the template, keeps the image that runs now, and sets in GitHub:
   variables `AZURE_WEBAPP_NAME`, `ACR_LOGIN_SERVER`; secrets `ACR_USERNAME`, `ACR_PASSWORD`, `AZURE_WEBAPP_PUBLISH_PROFILE`.
   Without `--set-github-secrets` it prints the commands to get the values.

The template owns **all** the app settings (`CLAUDE_CODE_OAUTH_TOKEN`, `Users__N__*`, `WEBSITES_ENABLE_APP_SERVICE_STORAGE=true`, `WEBSITES_PORT=8080`): a setting added by hand in the portal is removed at the next run. To add a user or change the token: change `users.local.json` or the token, then run the script again.

### 2. App

Push to `main`, or start the workflow "Build, test and deploy" by hand. Jobs: `build` (frontend + tests), `image` (Docker image `<registry>/bookmarks-manager:<commit>`, pushed to the registry), `deploy` (publish profile; the Web App pulls the image with its managed identity). Pull requests run `build` and build the image without a push.

### Not included

No backup for now: the disk has no version history. Use `export --all` from time to time.
