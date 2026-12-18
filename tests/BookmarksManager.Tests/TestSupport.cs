using BookmarksManager.Api;
using BookmarksManager.Api.Claude;
using BookmarksManager.Api.Domain;
using BookmarksManager.Api.Recaps;
using BookmarksManager.Api.Search;
using BookmarksManager.Api.Storage;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookmarksManager.Tests;

/// <summary>In-memory store that records every write operation.</summary>
public sealed class RecordingStore : InMemoryStoreClient
{
    public List<string> Operations { get; } = [];

    public void Clear() => Operations.Clear();

    public override async Task<StoredFile> CreateAsync(string storeId, string path, string content, CancellationToken ct = default)
    {
        var f = await base.CreateAsync(storeId, path, content, ct);
        Operations.Add($"create {path}");
        return f;
    }

    public override async Task<StoredFile> UpdateAsync(string storeId, string memoryId, string content, string? expectedSha256, CancellationToken ct = default)
    {
        var f = await base.UpdateAsync(storeId, memoryId, content, expectedSha256, ct);
        Operations.Add($"update {f.Path}");
        return f;
    }

    public override async Task DeleteAsync(string storeId, string memoryId, CancellationToken ct = default)
    {
        var path = (await GetAsync(storeId, memoryId, ct)).Path;
        await base.DeleteAsync(storeId, memoryId, ct);
        Operations.Add($"delete {path}");
    }
}

public static class TestData
{
    public static (BookmarkService Service, RecordingStore Store, RecapQueue Queue) NewService() =>
        NewService(new RecordingStore());

    public static (BookmarkService Service, RecordingStore Store, RecapQueue Queue) NewService(RecordingStore store)
    {
        var queue = new RecapQueue();
        var service = new BookmarkService(store, queue, TimeProvider.System, NullLogger<BookmarkService>.Instance);
        return (service, store, queue);
    }

    public static async Task<UserEntry> NewUserAsync(BookmarkService service, string id = "alice")
    {
        var storeId = await service.InitializeStoreAsync(id);
        return new UserEntry { Id = id, KeyHash = "", MemoryStoreId = storeId };
    }
}

public sealed class FakeSearchAgent : ISearchAgentClient
{
    public bool IsConfigured { get; set; } = true;
    public Func<string, string> Answer { get; set; } = _ => """{"results": []}""";
    public string? LastMessage { get; private set; }
    public string? LastStoreId { get; private set; }
    public bool WasCancelled { get; private set; }
    public TaskCompletionSource? Block { get; set; }

    public async Task<SearchAgentAnswer> RunAsync(string storeId, string message, CancellationToken ct)
    {
        LastMessage = message;
        LastStoreId = storeId;
        try
        {
            if (Block is not null) await Block.Task.WaitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            WasCancelled = true;
            throw;
        }
        return new SearchAgentAnswer(Answer(message), "session-test");
    }
}

public sealed class FakePageFetcher : IPageFetcher
{
    public PageContent? Page { get; set; }
    public Exception? Error { get; set; }

    public Task<PageContent> FetchAsync(string url, CancellationToken ct = default) =>
        Error is not null ? Task.FromException<PageContent>(Error)
        : Page is not null ? Task.FromResult(Page)
        : Task.FromException<PageContent>(new PageReadException("Page read failed: HTTP 403 Forbidden", $"URL: {url}\nHTTP status: 403 Forbidden"));
}

public sealed class FakeRecapGenerator : IRecapGenerator
{
    public List<string> Calls { get; } = [];
    public Exception? Error { get; set; }

    public Task<RecapResult> FromPageAsync(PageContent page, CancellationToken ct = default)
    {
        Calls.Add("page");
        if (Error is not null) return Task.FromException<RecapResult>(Error);
        return Task.FromResult(new RecapResult("Page summary.", ["a"], "en", RecapSource.Page, "test-model", page.Truncated));
    }
}

/// <summary>Fake IClaudeCli: records the request and returns a fixed result.</summary>
public sealed class FakeClaudeCli : IClaudeCli
{
    public ClaudeCliRequest? LastRequest { get; private set; }
    public List<string> FilesSeen { get; } = [];
    public Func<ClaudeCliRequest, ClaudeCliResult> Result { get; set; } =
        _ => new ClaudeCliResult("session-1", "claude-opus-5-5", """{"results": []}""", null, TimeSpan.FromSeconds(1));

    public Task<ClaudeCliResult> RunAsync(ClaudeCliRequest request, CancellationToken ct = default)
    {
        LastRequest = request;
        FilesSeen.AddRange(Directory.EnumerateFiles(request.WorkingDirectory, "*", SearchOption.AllDirectories)
            .Select(f => "/" + Path.GetRelativePath(request.WorkingDirectory, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
        return Task.FromResult(Result(request));
    }
}
