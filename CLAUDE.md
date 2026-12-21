# CLAUDE.md

What the app is, how to run it and how to deploy it: [README.md](README.md). Design, decisions and status: [PLAN.md](PLAN.md). Read them when the task needs them; this file gives only the working rules.

## Commands
- Tests: `dotnet test` (from the repository root). The `ClaudeCliTests` use a fake `claude` bash script and return at once on Windows: they run only on Linux and macOS (CI).
- Tests on Linux, on a Windows computer (Docker Desktop must run). From the repository root, in PowerShell:
  ```
  docker run --rm -v "${PWD}:/repo:ro" mcr.microsoft.com/dotnet/sdk:11.0 bash -c 'mkdir /src && tar -C /repo --exclude=bin --exclude=obj --exclude=node_modules --exclude=.git --exclude=.data-dev -cf - . | tar -C /src -xf - && cd /src && dotnet test'
  ```
  The repository is mounted read-only and copied without the build output, so the Windows `bin/` and `obj/` do not change. In Git Bash, put `MSYS_NO_PATHCONV=1` before the command. Run it before a push that changes `ClaudeCli` or its tests.
- Frontend (`src/BookmarksManager.Web`): `npm run build` (writes into the API `wwwroot`), `npm run lint`.

## Writing rules
- Write documentation, comments and commit messages in ASD-STE100 (Simplified Technical English).
- `PLAN.md` is the plan, with its history in git. Each change to `PLAN.md` is its own commit, not mixed with code changes. Keep the status ("Implementation phases", "Open items", "Verification") correct.

## Claude Code CLI rules (easy to break)
- Never use `claude --bare`, and never give `ANTHROPIC_API_KEY` or `ANTHROPIC_AUTH_TOKEN` to the CLI: the app uses only the OAuth token.
- The prompt goes through stdin, never as an argument.
- The tool list of an agent is only in its frontmatter (`.claude/agents/*.md`). Always give `tools`, and keep `StructuredOutput` in it.
- Do not add allow rules for Read, Grep or Glob to any settings file in `.claude/` or in the CLI `HOME`: the search isolation depends on `--permission-mode dontAsk` with no allow rules.
- The files in `.claude/` go into the container image and into every app run. Put developer-only Claude files (for example a `CLAUDE.md`) outside `.claude/`.
- The app runs start with `CLAUDE_CODE_DISABLE_CLAUDE_MDS=1`, so this file does not go into the recap and search runs. Do not remove it.
- Change the pinned Claude Code version (`Dockerfile`, `CLAUDE_CODE_VERSION`) only after a test run with real `claude -p --agent` runs.

## Data rules
- Only the app writes the store folders. Keep the path check of `LocalFolderStoreClient` and the atomic write (temp file + rename).
- Only one App Service instance: the per-user cache in `BookmarkService` is local.
