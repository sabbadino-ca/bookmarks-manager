using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using BookmarksManager.Api.Claude;
using BookmarksManager.Api.Domain;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Api.Search;

public sealed record SearchHit(string Id, string Title, string Url, string FolderId, string FolderPath, string Reason);

public sealed record SearchResponse(string SearchId, string? SessionId, IReadOnlyList<SearchHit> Results);

/// <summary>AI search: a Claude Code agent (Read, Grep, Glob) searches a copy of the user's store folder.</summary>
public sealed class AiSearchService(
    BookmarkService bookmarks,
    ISearchAgentClient agent,
    IOptions<ClaudeOptions> options,
    ILogger<AiSearchService> logger)
{
    public const int MaxQueryLength = 500;
    public const int MaxResults = 20;

    private sealed class Running(string userId, CancellationTokenSource cts)
    {
        public string UserId { get; } = userId;
        public CancellationTokenSource Cts { get; } = cts;
    }

    private readonly ConcurrentDictionary<string, Running> _running = new(StringComparer.Ordinal);

    public async Task<SearchResponse> SearchAsync(UserEntry user, string query, string? folderId, string? searchId, CancellationToken ct)
    {
        query = (query ?? "").Trim();
        if (query.Length == 0) throw new DomainException(400, "The search text is required.");
        if (query.Length > MaxQueryLength) throw new DomainException(400, $"The search text is too long (max {MaxQueryLength} characters).");
        if (!agent.IsConfigured) throw new DomainException(503, "The AI search needs Storage:Mode=Local (the agent reads the store files).");

        searchId = string.IsNullOrWhiteSpace(searchId) ? Guid.NewGuid().ToString("N") : searchId.Trim();
        var (scope, message) = await bookmarks.ReadAsync(user, data =>
        {
            var ids = data.SubtreeFolderIds(folderId);
            return (ids, BuildMessage(query, folderId, data, ids));
        }, ct);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(options.Value.SearchTimeoutSeconds));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);
        var running = new Running(user.Id, linked);
        if (!_running.TryAdd(searchId, running)) throw new DomainException(409, "A search with this id is already running.");

        try
        {
            var answer = await agent.RunAsync(user.MemoryStoreId, message, linked.Token);
            var parsed = SearchResultParser.Parse(answer.Text);

            var hits = await bookmarks.ReadAsync(user, data => parsed
                .Where(r => data.Bookmarks.TryGetValue(r.Id, out var b) && scope.Contains(b.ParentId))
                .DistinctBy(r => r.Id)
                .Take(MaxResults)
                .Select(r =>
                {
                    var b = data.Bookmarks[r.Id];
                    return new SearchHit(b.Id, b.Title, b.Url, b.ParentId, data.FolderPath(b.ParentId), r.Reason);
                })
                .ToList(), CancellationToken.None);

            var dropped = parsed.Count - hits.Count;
            if (dropped > 0) logger.LogWarning("Search {Search}: {Count} results were not valid bookmarks in scope and were dropped.", searchId, dropped);
            return new SearchResponse(searchId, answer.SessionId, hits);
        }
        catch (OperationCanceledException)
        {
            // Cancel button, time-out, or the client closed the request: the CLI process is already killed.
            if (ct.IsCancellationRequested) throw;
            if (timeout.IsCancellationRequested) throw new DomainException(504, "The search took too long and was stopped.");
            throw new DomainException(499, "The search was cancelled.");
        }
        catch (SearchFailedException ex)
        {
            throw new DomainException(502, ex.Message);
        }
        catch (ClaudeCliException ex)
        {
            logger.LogError(ex, "Search {Search} failed. {Details}", searchId, ex.Details);
            throw ex.Kind switch
            {
                ClaudeCliErrorKind.AuthenticationFailed or ClaudeCliErrorKind.RateLimited => new DomainException(503, ex.Message),
                ClaudeCliErrorKind.Timeout => new DomainException(504, "The search took too long and was stopped."),
                _ => new DomainException(502, ex.Message),
            };
        }
        finally
        {
            _running.TryRemove(searchId, out _);
        }
    }

    /// <summary>Stops a running search of this user. Returns false if no such search runs.</summary>
    public bool Cancel(UserEntry user, string searchId)
    {
        if (!_running.TryGetValue(searchId, out var running) || running.UserId != user.Id) return false;
        running.Cts.Cancel();
        return true;
    }

    public static string BuildMessage(string query, string? folderId, UserData data, IReadOnlyCollection<string> scope)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Search text:");
        sb.AppendLine(query);
        sb.AppendLine();
        if (folderId is null)
        {
            sb.AppendLine("Start folder: the full collection (all folders are in scope).");
        }
        else
        {
            sb.AppendLine($"Start folder: {data.FolderPath(folderId)} (id: {folderId})");
            sb.AppendLine($"Folder ids in scope ({scope.Count}):");
            sb.AppendLine(string.Join(", ", scope.Order(StringComparer.Ordinal)));
        }
        return sb.ToString();
    }
}

public sealed record ParsedResult(string Id, string Reason);

/// <summary>Reads the final JSON answer of the search agent.</summary>
public static class SearchResultParser
{
    public static IReadOnlyList<ParsedResult> Parse(string answer)
    {
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start) throw new SearchFailedException("The search agent did not return JSON.");
        try
        {
            using var doc = JsonDocument.Parse(answer[start..(end + 1)]);
            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                throw new SearchFailedException("The answer of the search agent has no 'results' list.");
            var list = new List<ParsedResult>();
            foreach (var item in results.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var id = item.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;
                var reason = item.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
                list.Add(new ParsedResult(id.Trim(), reason?.Trim() ?? ""));
            }
            return list;
        }
        catch (JsonException ex)
        {
            throw new SearchFailedException($"The answer of the search agent is not valid JSON: {ex.Message}");
        }
    }
}
