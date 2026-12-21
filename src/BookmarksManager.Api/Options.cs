namespace BookmarksManager.Api;

/// <summary>A user of the app. Kept in configuration (App Service settings), not on disk.</summary>
public sealed class UserEntry
{
    public string Id { get; set; } = "";

    /// <summary>SHA-256 (hex, lower case) of the user's API key.</summary>
    public string KeyHash { get; set; } = "";

    /// <summary>The store (a folder under <c>Storage:LocalPath</c>) that keeps the user's data. The name is kept from v1 (memory stores).</summary>
    public string MemoryStoreId { get; set; } = "";
}

public sealed class StorageOptions
{
    /// <summary><c>Local</c> (one folder per user on disk, production and development) or <c>InMemory</c> (tests).</summary>
    public string Mode { get; set; } = "Local";

    /// <summary>Root folder for <c>Local</c> mode. Production: <c>/home/bookmarks/data</c> (persistent App Service disk, inside the Claude workspace).</summary>
    public string LocalPath { get; set; } = "data";
}

/// <summary>Claude Code headless (<c>claude -p --agent …</c>). Authentication: <c>CLAUDE_CODE_OAUTH_TOKEN</c>.</summary>
public sealed class ClaudeOptions
{
    /// <summary>Path of the Claude Code executable. On Windows give the full path of <c>claude.exe</c>.</summary>
    public string CliPath { get; set; } = "claude";

    /// <summary>
    /// The Claude workspace: the folder that contains <c>.claude/</c> (agents, and any skills or settings). A recap
    /// run starts in this folder; a search run starts in the user's store folder below it. The CLI finds the agents in the
    /// <c>.claude/agents</c> of this folder (a parent folder for the search), by the <c>name</c> in their frontmatter.
    /// The data folder (<c>Storage:LocalPath</c>) must be inside it, next to <c>.claude/</c>, so that the search agent reads
    /// it without <c>--add-dir</c>. Relative to the content root. Development: <c>../..</c> (the repository root, with
    /// <c>.claude/</c> and <c>.data-dev/</c>). Container: <c>/home/bookmarks</c>.
    /// </summary>
    public string WorkspacePath { get; set; } = ".";

    /// <summary>
    /// Optional. A folder that contains a <c>.claude/</c> folder to copy into <see cref="WorkspacePath"/> ONCE, when the app
    /// starts (the old copy is replaced). Container: <c>/app/workspace-seed</c>, because the persistent <c>/home</c> disk of
    /// App Service hides the files that the image puts under <c>/home</c>. Empty: no copy (development).
    /// </summary>
    public string? SeedPath { get; set; }

    /// <summary>HOME of the CLI process (its configuration and login). Empty: the HOME of the app user.</summary>
    public string? CliHome { get; set; }

    /// <summary>The OAuth token. Empty: the environment variable <c>CLAUDE_CODE_OAUTH_TOKEN</c>, or the CLI login.</summary>
    public string? OAuthToken { get; set; }

    public string RecapAgent { get; set; } = "bookmark-recap";

    public string RecapEffort { get; set; } = "low";

    public int RecapTimeoutSeconds { get; set; } = 180;

    /// <summary>Number of recaps made at the same time.</summary>
    public int RecapConcurrency { get; set; } = 2;

    /// <summary>Wait time before a recap is tried again after a usage limit / rate limit.</summary>
    public int RateLimitRetryMinutes { get; set; } = 15;

    public string SearchAgent { get; set; } = "bookmark-search";

    public string SearchEffort { get; set; } = "medium";

    public int SearchMaxTurns { get; set; } = 30;

    public int SearchTimeoutSeconds { get; set; } = 120;

    /// <summary>Write each step of a search (tool calls) to the log, for prompt tuning.</summary>
    public bool LogSearchSteps { get; set; }

    /// <summary>Max number of Claude Code processes at the same time (each one is a separate process of the native Claude Code binary).</summary>
    public int MaxConcurrentRuns { get; set; } = 3;
}
