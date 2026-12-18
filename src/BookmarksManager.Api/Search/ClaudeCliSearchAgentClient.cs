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
/// Search with <c>claude -p --agent bookmark-search</c> (tools: Read, Grep, Glob).
/// The agent works on a COPY of the user's folder, in a temporary folder outside the data root. Deny rules block
/// reads of the data root (other users), the app folder and <c>/proc</c> (environment of the processes).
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

        var work = Directory.CreateTempSubdirectory("bm-search-");
        try
        {
            CopyStore(local.StoreDirectory(storeId), work.FullName);
            var result = await cli.RunAsync(new ClaudeCliRequest
            {
                Agent = o.SearchAgent,
                Prompt = message,
                WorkingDirectory = work.FullName,
                ExpectedTools = Tools,
                ExtraArguments =
                [
                    "--effort", o.SearchEffort,
                    "--max-turns", o.SearchMaxTurns.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "--json-schema", Schema,
                    "--settings", DenySettings(local.RootPath, work.FullName),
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
        finally
        {
            try { work.Delete(recursive: true); } catch (IOException ex) { logger.LogWarning(ex, "Cannot delete {Dir}.", work.FullName); }
        }
    }

    /// <summary>
    /// <c>--settings</c> JSON with deny rules for reads outside the copy, and for the agent files copied into it
    /// (<c>&lt;work&gt;/.claude</c>: the agent does not search in its own prompt). Deny rules win over allow rules.
    /// Absolute paths use the <c>//</c> prefix of Claude Code permission rules.
    /// </summary>
    public static string DenySettings(string dataRoot, string workDirectory)
    {
        var paths = new List<string> { dataRoot, "/proc", "/sys", "/app", "/root", Path.Combine(workDirectory, ".claude") };
        var deny = paths
            .Select(p => p.Replace('\\', '/').TrimEnd('/'))
            .Where(p => p.StartsWith('/'))   // Linux paths (production). Windows: no deny rules.
            .Distinct(StringComparer.Ordinal)
            .SelectMany(p => new[] { $"Read(/{p})", $"Read(/{p}/**)" })
            .ToArray();
        return "{\"permissions\":{\"deny\":[" + string.Join(",", deny.Select(r => JsonSerializer.Serialize(r, JsonContext.Default.String))) + "]}}";
    }

    private static void CopyStore(string source, string target)
    {
        if (!Directory.Exists(source)) throw new SearchFailedException("The store folder of the user does not exist.");
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".tmp", StringComparison.Ordinal)) continue;
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
    }
}

public sealed class SearchFailedException(string message) : Exception(message);

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
internal sealed partial class JsonContext : System.Text.Json.Serialization.JsonSerializerContext;
