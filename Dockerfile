# Bookmarks Manager: ASP.NET Core API + React PWA + Claude Code CLI (headless, OAuth token).
# Build: docker build -t bookmarks-manager .
# Run:   docker run -p 8080:8080 -e CLAUDE_CODE_OAUTH_TOKEN=... -e Users__0__Id=... -v bm-data:/home/data bookmarks-manager
# The agents (and any skills or settings) come from the repository folder .claude/.

# Pinned Claude Code version. Change it only after a test run (the agent files and the result format depend on it).
ARG CLAUDE_CODE_VERSION=2.1.352

# ---- Frontend (Vite writes into the API wwwroot)
FROM node:22-bookworm-slim AS web
WORKDIR /src/src/BookmarksManager.Web
COPY src/BookmarksManager.Web/package.json src/BookmarksManager.Web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY src/BookmarksManager.Web/ ./
RUN npm run build

# ---- Claude Code: the npm package contains a native binary. Only that one file goes into the final image (no Node).
FROM node:22-bookworm-slim AS claude
ARG CLAUDE_CODE_VERSION
RUN npm install --no-audit --no-fund --prefix /opt/cc "@anthropic-ai/claude-code@${CLAUDE_CODE_VERSION}" \
 && cp -L /opt/cc/node_modules/.bin/claude /usr/local/bin/claude \
 && /usr/local/bin/claude --version

# ---- API
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY src/BookmarksManager.Api/BookmarksManager.Api.csproj src/BookmarksManager.Api/
RUN dotnet restore src/BookmarksManager.Api/BookmarksManager.Api.csproj
COPY src/BookmarksManager.Api/ src/BookmarksManager.Api/
COPY --from=web /src/src/BookmarksManager.Api/wwwroot src/BookmarksManager.Api/wwwroot
RUN dotnet publish src/BookmarksManager.Api/BookmarksManager.Api.csproj -c Release -o /app --no-restore

# ---- Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0
COPY --from=claude /usr/local/bin/claude /usr/local/bin/claude
COPY --from=api /app /app
# Claude workspace = /home/bookmarks (persistent disk): .claude/ and the data folder data/ side by side. Every claude run
# starts there. The persistent /home mount hides image files under /home, so the image keeps .claude in
# /app/workspace-seed and the app copies it to /home/bookmarks/.claude ONCE, at start (Claude:SeedPath).
COPY .claude/ /app/workspace-seed/.claude/
ENV ASPNETCORE_HTTP_PORTS=8080 \
    Storage__Mode=Local \
    Storage__LocalPath=/home/bookmarks/data \
    Claude__WorkspacePath=/home/bookmarks \
    Claude__SeedPath=/app/workspace-seed \
    Claude__CliPath=/usr/local/bin/claude
WORKDIR /app
EXPOSE 8080
ENTRYPOINT ["dotnet", "BookmarksManager.Api.dll"]
