using BookmarksManager.Api.Claude;
using BookmarksManager.Api.Storage;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Api.Search;

public sealed record SearchAgentAnswer(string Text, string? SessionId);

public interface ISearchAgentClient
{
    bool IsConfigured { get; }

    /// <summary>Runs one search on the files of the user's store and returns the final answer (JSON text) of the agent.</summary>
    /// <remarks>Cancel the token to stop the search: the CLI process is killed.</remarks>
    Task<SearchAgentAnswer> RunAsync(string storeId, string message, CancellationToken ct);
}

/// <summary>
/// Search with <c>claude -p --agent bookmark-search</c> (tools: Read, Grep, Glob). The run starts IN the user's store
/// folder (<c>&lt;workspace&gt;/data/&lt;id&gt;/</c>): the CLI finds the agent in <c>&lt;workspace&gt;/.claude/agents</c> (a parent
/// folder), and the agent reads the files in place (no copy, no <c>--add-dir</c>). Isolation: with
/// <c>--permission-mode dontAsk</c>, Read, Grep and Glob outside the working directory need a permission that nobody
/// can give, so they are refused: the folders of the other users, <c>.claude</c>, <c>/proc</c>, everything else.
/// No rule per user is necessary.
/// </summary>
public sealed class ClaudeCliSearchAgentClient(IClaudeCli cli, IMemoryStoreClient store, IOptions<ClaudeOptions> options, ILogger<ClaudeCliSearchAgentClient> logger)
    : ISearchAgentClient
{
    /// <summary>The tools of the agent file. StructuredOutput is the internal tool of <c>--json-schema</c>.</summary>
    public static readonly string[] Tools = ["Read", "Grep", "Glob", ClaudeCli.StructuredOutputTool];

    /// <summary>JSON schema of the answer (<c>--json-schema</c>).</summary>
    public const string Schema = """
        {"type":"object","properties":{"results":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string"},"reason":{"type":"string"}},"required":["id","reason"],"additionalProperties":false}}},"required":["results"],"additionalProperties":false}
        """;

    /// <summary>The search reads files on disk, so it needs <c>Storage:Mode=Local</c>.</summary>
    public bool IsConfigured => store is LocalFolderStoreClient;

    public async Task<SearchAgentAnswer> RunAsync(string storeId, string message, CancellationToken ct)
    {
        if (store is not LocalFolderStoreClient local)
            throw new SearchFailedException("The AI search needs Storage:Mode=Local.");
        var o = options.Value;

        var storeDir = Path.GetFullPath(local.StoreDirectory(storeId));
        if (!Directory.Exists(storeDir)) throw new SearchFailedException("The store folder of the user does not exist.");
        if (!ClaudeCli.IsInside(storeDir, o.WorkspacePath) || ClaudeCli.IsInside(o.WorkspacePath, storeDir))
            throw new SearchFailedException(
                $"The data folder '{local.RootPath}' is not inside the Claude workspace '{o.WorkspacePath}'. Put Storage:LocalPath next to the .claude folder.");

        var result = await cli.RunAsync(new ClaudeCliRequest
        {
            Agent = o.SearchAgent,
            Prompt = message,
            WorkingDirectory = storeDir,   // The collection is the working directory: the tools cannot read outside it.
            ExpectedTools = Tools,
            ExtraArguments =
            [
                "--effort", o.SearchEffort,
                "--max-turns", o.SearchMaxTurns.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--json-schema", Schema,
            ],
            // The search service has its own (shorter) time-out; this one is a safety net.
            Timeout = TimeSpan.FromSeconds(o.SearchTimeoutSeconds + 30),
            LogEvents = o.LogSearchSteps,
        }, ct);

        var text = result.StructuredOutput?.GetRawText() ?? result.ResultText
                   ?? throw new SearchFailedException("The search agent gave no answer.");
        logger.LogInformation("Search session {Session}: {Duration:0.0} s, model {Model}.", result.SessionId, result.Duration.TotalSeconds, result.Model);
        return new SearchAgentAnswer(text, result.SessionId);
    }
}

public sealed class SearchFailedException(string message) : Exception(message);

