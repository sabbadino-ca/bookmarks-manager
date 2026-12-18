namespace BookmarksManager.Api;

/// <summary>A user of the app. Kept in configuration (App Service settings), not on disk.</summary>
public sealed class UserEntry
{
    public string Id { get; set; } = "";

    /// <summary>SHA-256 (hex, lower case) of the user's API key.</summary>
    public string KeyHash { get; set; } = "";

    /// <summary>The memory store that keeps the user's data.</summary>
    public string MemoryStoreId { get; set; } = "";
}

public sealed class StorageOptions
{
    /// <summary><c>Claude</c> (memory stores, production), <c>Local</c> (folder on disk) or <c>InMemory</c>.</summary>
    public string Mode { get; set; } = "Claude";

    /// <summary>Root folder for <c>Local</c> mode.</summary>
    public string LocalPath { get; set; } = "data";
}

public sealed class ClaudeOptions
{
    public string Model { get; set; } = "claude-opus-5-5";

    /// <summary>Managed Agents IDs of the search agent (from <c>claude-lock.json</c> after <c>ant apply</c>).</summary>
    public string? SearchAgentId { get; set; }

    public string? SearchEnvironmentId { get; set; }

    /// <summary>Hard spend cap of one search session, in USD.</summary>
    public decimal SearchBudgetUsd { get; set; } = 0.50m;

    public int SearchTimeoutSeconds { get; set; } = 120;

    /// <summary>Number of recaps made at the same time.</summary>
    public int RecapConcurrency { get; set; } = 2;
}
