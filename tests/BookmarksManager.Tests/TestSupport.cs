using BookmarksManager.Api;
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
    public List<string> Interrupted { get; } = [];
    public TaskCompletionSource? Block { get; set; }

    public async Task<string> RunAsync(string memoryStoreId, string title, string message, Action<string> onSessionCreated, CancellationToken ct)
    {
        LastMessage = message;
        LastStoreId = memoryStoreId;
        onSessionCreated("sesn_test");
        if (Block is not null) await Block.Task.WaitAsync(ct);
        return Answer(message);
    }

    public Task InterruptAsync(string sessionId, CancellationToken ct = default)
    {
        Interrupted.Add(sessionId);
        return Task.CompletedTask;
    }
}

public sealed class FakePageFetcher : IPageFetcher
{
    public PageContent? Page { get; set; }
    public Task<PageContent?> FetchAsync(string url, CancellationToken ct = default) => Task.FromResult(Page);
}

public sealed class FakeRecapGenerator : IRecapGenerator
{
    public bool WebFetchWorks { get; set; }
    public List<string> Calls { get; } = [];

    public Task<RecapResult> FromPageAsync(PageContent page, CancellationToken ct = default)
    {
        Calls.Add("page");
        return Task.FromResult(new RecapResult("Page summary.", ["a"], "en", RecapSource.Page, "test-model", page.Truncated));
    }

    public Task<RecapResult?> FromWebFetchAsync(string url, string title, CancellationToken ct = default)
    {
        Calls.Add("web_fetch");
        return Task.FromResult(WebFetchWorks ? new RecapResult("Fetched summary.", ["b"], "en", RecapSource.WebFetch, "test-model", false) : null);
    }

    public Task<RecapResult> FromTitleAsync(string url, string title, CancellationToken ct = default)
    {
        Calls.Add("title");
        return Task.FromResult(new RecapResult("Title summary.", [], "en", RecapSource.Title, "test-model", false));
    }
}
