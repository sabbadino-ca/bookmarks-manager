using System.Text.Json;
using BookmarksManager.Api.Claude;
using BookmarksManager.Api.Domain;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Api.Recaps;

public sealed record RecapResult(string Summary, IReadOnlyList<string> Tags, string? Language, string Source, string Model, bool Truncated);

/// <summary>The recap could not be made (refusal, bad output, …).</summary>
public sealed class RecapFailedException(string message, string details = "") : Exception(message), IDetailedError
{
    public string FailedStep => "claude";
    public string Details { get; } = details;
}

public interface IRecapGenerator
{
    /// <summary>Makes the recap from the full text of the page. The chosen model reads the page; no other model, no tools.</summary>
    Task<RecapResult> FromPageAsync(PageContent page, CancellationToken ct = default);
}

/// <summary>Makes recaps with one <c>claude -p --agent bookmark-recap</c> run per bookmark (no tools).</summary>
public sealed class ClaudeCliRecapGenerator(IClaudeCli cli, IOptions<ClaudeOptions> options) : IRecapGenerator
{
    public static readonly string Schema = JsonSerializer.Serialize(new
    {
        type = "object",
        properties = new
        {
            summary = new { type = "string" },
            tags = new { type = "array", items = new { type = "string" } },
            language = new { type = "string" },
        },
        required = new[] { "summary", "tags", "language" },
        additionalProperties = false,
    });

    public async Task<RecapResult> FromPageAsync(PageContent page, CancellationToken ct = default)
    {
        var o = options.Value;
        var prompt = $"""
            Make the recap of this page.

            <page>
            <url>{page.Url}</url>
            <title>{page.Title}</title>
            <description>{page.Description}</description>
            <text{(page.Truncated ? " truncated=\"true\"" : "")}>
            {page.Text}
            </text>
            </page>
            """;

        // Empty working directory: the agent has no tools, and there is nothing to read anyway.
        var dir = Directory.CreateTempSubdirectory("bm-recap-");
        try
        {
            var result = await cli.RunAsync(new ClaudeCliRequest
            {
                Agent = o.RecapAgent,
                Prompt = prompt,
                WorkingDirectory = dir.FullName,
                // StructuredOutput: the internal tool of --json-schema (the agent file must list it).
                ExpectedTools = [ClaudeCli.StructuredOutputTool],
                ExtraArguments = ["--effort", o.RecapEffort, "--json-schema", Schema],
                Timeout = TimeSpan.FromSeconds(o.RecapTimeoutSeconds),
            }, ct);

            // structured_output (from --json-schema, checked against the schema). Safety net: the JSON in the final text.
            var json = result.StructuredOutput?.GetRawText() ?? result.ResultText;
            if (string.IsNullOrWhiteSpace(json))
                throw new RecapFailedException("The recap run gave no output.", $"Session: {result.SessionId}");
            return ParseJson(json, RecapSource.Page, result.Model ?? o.RecapAgent, page.Truncated);
        }
        finally
        {
            try { dir.Delete(recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>Reads the recap JSON (text around the JSON object is ignored).</summary>
    public static RecapResult ParseJson(string json, string source, string model, bool truncated)
    {
        var start = json.IndexOf('{');
        var end = json.LastIndexOf('}');
        if (start < 0 || end <= start) throw new RecapFailedException("The recap is not JSON.", json);
        try
        {
            using var doc = JsonDocument.Parse(json[start..(end + 1)]);
            var root = doc.RootElement;
            var summary = root.GetProperty("summary").GetString()?.Trim();
            if (string.IsNullOrEmpty(summary)) throw new RecapFailedException("The recap is empty.", json);
            var tags = root.TryGetProperty("tags", out var t) && t.ValueKind == JsonValueKind.Array
                ? t.EnumerateArray().Select(x => x.GetString()?.Trim().ToLowerInvariant()).Where(x => !string.IsNullOrEmpty(x)).Distinct().Take(8).ToList()!
                : new List<string>();
            var language = root.TryGetProperty("language", out var l) ? l.GetString() : null;
            return new RecapResult(summary, tags!, language, source, model, truncated);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new RecapFailedException($"The recap is not valid JSON: {ex.Message}", json);
        }
    }
}
