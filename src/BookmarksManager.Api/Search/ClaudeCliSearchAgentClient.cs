using System.Text.Json;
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
/// Search with <c>claude -p --agent bookmark-search</c> (tools: Read, Grep, Glob). The run starts in the Claude workspace,
/// which contains <c>.claude/</c> and the data folder: the agent reads the user's store folder in place (no copy, no
/// <c>--add-dir</c>). Deny rules block the folders of all OTHER users, <c>.claude</c> (its own prompt), <c>/proc</c>
/// (environment of the processes), <c>/sys</c>, <c>/app</c> and <c>/root</c>.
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
        var relative = Path.GetRelativePath(o.WorkspacePath, storeDir).Replace('\\', '/');
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new SearchFailedException(
                $"The data folder '{local.RootPath}' is not inside the Claude workspace '{o.WorkspacePath}'. Put Storage:LocalPath next to the .claude folder.");

        var result = await cli.RunAsync(new ClaudeCliRequest
        {
            Agent = o.SearchAgent,
            Prompt = $"Collection folder: {relative}/\n\n{message}",
            ExpectedTools = Tools,
            ExtraArguments =
            [
                "--effort", o.SearchEffort,
                "--max-turns", o.SearchMaxTurns.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--json-schema", Schema,
                "--settings", DenySettings(local.RootPath, storeDir, o.WorkspacePath),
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

    /// <summary>
    /// <c>--settings</c> JSON with deny rules: the store folders of all other users (every folder in the data root except
    /// <paramref name="ownStore"/>), the workspace <c>.claude</c> folder, and system folders. Deny rules win over allow rules.
    /// Absolute paths use the <c>//</c> prefix of Claude Code permission rules.
    /// </summary>
    public static string DenySettings(string dataRoot, string ownStore, string workspace)
    {
        var own = Path.GetFullPath(ownStore).TrimEnd('/', '\\');
        var paths = new List<string> { Path.Combine(workspace, ".claude"), "/proc", "/sys", "/app", "/root" };
        if (Directory.Exists(dataRoot))
            paths.AddRange(Directory.GetDirectories(dataRoot).Select(Path.GetFullPath).Where(d => !string.Equals(d.TrimEnd('/', '\\'), own, StringComparison.Ordinal)));
        var deny = paths
            .Select(p => p.Replace('\\', '/').TrimEnd('/'))
            .Where(p => p.StartsWith('/'))   // Linux paths (production). Windows: no deny rules.
            .Distinct(StringComparer.Ordinal)
            .SelectMany(p => new[] { $"Read(/{p})", $"Read(/{p}/**)" })
            .ToArray();
        return "{\"permissions\":{\"deny\":[" + string.Join(",", deny.Select(r => JsonSerializer.Serialize(r, JsonContext.Default.String))) + "]}}";
    }
}

public sealed class SearchFailedException(string message) : Exception(message);

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class JsonContext : System.Text.Json.Serialization.JsonSerializerContext;
