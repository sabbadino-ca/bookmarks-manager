using BookmarksManager.Api;
using BookmarksManager.Api.Domain;
using BookmarksManager.Api.Search;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Tests;

public class SearchTests
{
    private static AiSearchService NewSearch(BookmarkService service, FakeSearchAgent agent, int timeoutSeconds = 30) =>
        new(service, agent, Options.Create(new ClaudeOptions { SearchTimeoutSeconds = timeoutSeconds }), NullLogger<AiSearchService>.Instance);

    [Fact]
    public void Parser_reads_results_and_tolerates_text_around_json()
    {
        var results = SearchResultParser.Parse("""
            Here is the answer:
            ```json
            {"results": [{"id": "a1", "reason": "About C#."}, {"id": "", "reason": "x"}, {"reason": "no id"}, {"id": "b2"}]}
            ```
            """);

        Assert.Equal([new ParsedResult("a1", "About C#."), new ParsedResult("b2", "")], results);
    }

    [Theory]
    [InlineData("no json here")]
    [InlineData("{\"items\": []}")]
    [InlineData("{\"results\": [ broken }")]
    public void Parser_rejects_bad_answers(string answer)
    {
        Assert.Throws<SearchFailedException>(() => SearchResultParser.Parse(answer));
    }

    [Fact]
    public async Task Search_mounts_user_store_gives_scope_and_drops_results_out_of_scope()
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var dev = await service.AddFolderAsync(user, "Dev", null);
        var csharp = await service.AddFolderAsync(user, "C#", dev.Id);
        var music = await service.AddFolderAsync(user, "Music", null);
        var (inScope, _) = await service.AddBookmarkAsync(user, "https://learn.microsoft.com/dotnet", ".NET docs", csharp.Id);
        var (outOfScope, _) = await service.AddBookmarkAsync(user, "https://music.example", "Music", music.Id);
        var agent = new FakeSearchAgent
        {
            Answer = _ => $$"""{"results": [{"id": "{{outOfScope.Id}}", "reason": "x"}, {"id": "unknown", "reason": "y"}, {"id": "{{inScope.Id}}", "reason": "Docs about .NET."}]}""",
        };

        var response = await NewSearch(service, agent).SearchAsync(user, "dotnet", dev.Id, "s1", CancellationToken.None);

        var hit = Assert.Single(response.Results);
        Assert.Equal(inScope.Id, hit.Id);
        Assert.Equal("Dev / C#", hit.FolderPath);
        Assert.Equal("Docs about .NET.", hit.Reason);
        Assert.Equal(user.MemoryStoreId, agent.LastStoreId);
        Assert.Contains(dev.Id, agent.LastMessage);
        Assert.Contains(csharp.Id, agent.LastMessage);
        Assert.DoesNotContain(music.Id, agent.LastMessage);
    }

    [Fact]
    public async Task Search_without_folder_has_full_scope()
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var music = await service.AddFolderAsync(user, "Music", null);
        var (bm, _) = await service.AddBookmarkAsync(user, "https://music.example", "Music", music.Id);
        var agent = new FakeSearchAgent { Answer = _ => $$"""{"results": [{"id": "{{bm.Id}}", "reason": "r"}]}""" };

        var response = await NewSearch(service, agent).SearchAsync(user, "music", null, null, CancellationToken.None);

        Assert.Single(response.Results);
        Assert.Contains("full collection", agent.LastMessage);
    }

    [Fact]
    public async Task Search_is_rejected_when_agent_is_not_configured()
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);

        var ex = await Assert.ThrowsAsync<DomainException>(() =>
            NewSearch(service, new FakeSearchAgent { IsConfigured = false }).SearchAsync(user, "x", null, null, CancellationToken.None));
        Assert.Equal(503, ex.StatusCode);
    }

    [Fact]
    public async Task Cancel_stops_search_and_interrupts_session()
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var agent = new FakeSearchAgent { Block = new TaskCompletionSource() };
        var search = NewSearch(service, agent);

        var running = search.SearchAsync(user, "x", null, "s42", CancellationToken.None);
        await WaitUntilAsync(() => agent.LastMessage is not null);
        var otherUser = new UserEntry { Id = "bob", MemoryStoreId = "m" };
        Assert.False(search.Cancel(otherUser, "s42"));   // Only the owner can cancel.
        Assert.True(search.Cancel(user, "s42"));

        var ex = await Assert.ThrowsAsync<DomainException>(() => running);
        Assert.Equal(499, ex.StatusCode);
        Assert.Equal(["sesn_test"], agent.Interrupted);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
