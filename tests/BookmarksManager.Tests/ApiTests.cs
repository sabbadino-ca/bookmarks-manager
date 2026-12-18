using System.Net;
using System.Net.Http.Json;
using BookmarksManager.Api.Auth;
using BookmarksManager.Api.Domain;
using BookmarksManager.Api.Endpoints;
using BookmarksManager.Api.Search;
using BookmarksManager.Api.Storage;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace BookmarksManager.Tests;

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    public const string AliceKey = "key-alice";
    public const string BobKey = "key-bob";
    public InMemoryStoreClient Store { get; } = new();
    public FakeSearchAgent Agent { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Store.EnsureStore("store-alice");
        Store.EnsureStore("store-bob");
        builder.UseEnvironment("Testing");
        builder.UseSetting("Storage:Mode", "InMemory");
        builder.UseSetting("Recaps:Enabled", "false");
        builder.UseSetting("Users:0:Id", "alice");
        builder.UseSetting("Users:0:KeyHash", UserDirectory.HashKey(AliceKey));
        builder.UseSetting("Users:0:MemoryStoreId", "store-alice");
        builder.UseSetting("Users:1:Id", "bob");
        builder.UseSetting("Users:1:KeyHash", UserDirectory.HashKey(BobKey));
        builder.UseSetting("Users:1:MemoryStoreId", "store-bob");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IMemoryStoreClient>(Store);
            services.AddSingleton<ISearchAgentClient>(Agent);
        });
    }

    public HttpClient ClientFor(string key)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, key);
        return client;
    }
}

public class ApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    [Theory]
    [InlineData(null)]
    [InlineData("wrong-key")]
    public async Task Missing_or_wrong_key_gives_401(string? key)
    {
        var client = factory.CreateClient();
        if (key is not null) client.DefaultRequestHeaders.Add(ApiKeyMiddleware.HeaderName, key);

        var response = await client.GetAsync("/api/tree");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Crud_flow_and_user_isolation()
    {
        var alice = factory.ClientFor(ApiFactory.AliceKey);
        var bob = factory.ClientFor(ApiFactory.BobKey);

        Assert.Equal("alice", (await alice.GetFromJsonAsync<Dictionary<string, string>>("/api/me"))!["id"]);

        var folderResponse = await alice.PostAsJsonAsync("/api/folders", new AddFolderRequest("Dev", null));
        Assert.Equal(HttpStatusCode.Created, folderResponse.StatusCode);
        var folder = (await folderResponse.Content.ReadFromJsonAsync<FolderDoc>())!;

        var add = await alice.PostAsJsonAsync("/api/bookmarks", new AddBookmarkRequest("https://api-test.example/a", "A", folder.Id));
        Assert.Equal(HttpStatusCode.Created, add.StatusCode);
        var bookmark = (await add.Content.ReadFromJsonAsync<AddBookmarkResponse>())!.Bookmark;

        var again = await alice.PostAsJsonAsync("/api/bookmarks", new AddBookmarkRequest("https://api-test.example/a", null, null));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.True((await again.Content.ReadFromJsonAsync<AddBookmarkResponse>())!.Duplicate);

        Assert.Equal(HttpStatusCode.NoContent, (await alice.PatchAsJsonAsync($"/api/nodes/{bookmark.Id}", new UpdateNodeRequest("A renamed", null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.PostAsJsonAsync($"/api/nodes/{bookmark.Id}/move", new MoveNodeRequest(UserData.InboxId, null))).StatusCode);

        var tree = (await alice.GetFromJsonAsync<TreeDto>("/api/tree"))!;
        var saved = tree.Bookmarks.Single(b => b.Id == bookmark.Id);
        Assert.Equal("A renamed", saved.Title);
        Assert.Equal(UserData.InboxId, saved.ParentId);
        Assert.Equal(RecapStatus.Pending, saved.RecapStatus);

        // Bob cannot see or change Alice's data.
        var bobTree = (await bob.GetFromJsonAsync<TreeDto>("/api/tree"))!;
        Assert.DoesNotContain(bobTree.Bookmarks, b => b.Id == bookmark.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await bob.DeleteAsync($"/api/nodes/{bookmark.Id}")).StatusCode);

        var export = await alice.GetAsync("/api/export");
        Assert.Equal("application/json", export.Content.Headers.ContentType!.MediaType);
        Assert.Contains("A renamed", await export.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"/api/nodes/{folder.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await alice.DeleteAsync($"/api/nodes/{bookmark.Id}")).StatusCode);
        Assert.DoesNotContain((await alice.GetFromJsonAsync<TreeDto>("/api/tree"))!.Bookmarks, b => b.Id == bookmark.Id);
    }

    [Fact]
    public async Task Domain_errors_are_returned_as_json()
    {
        var alice = factory.ClientFor(ApiFactory.AliceKey);

        var response = await alice.PostAsJsonAsync("/api/bookmarks", new AddBookmarkRequest("not-a-url", null, null));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("http", (await response.Content.ReadFromJsonAsync<Dictionary<string, object>>())!["title"].ToString());
    }

    [Fact]
    public async Task Search_endpoint_uses_agent_with_user_store()
    {
        var alice = factory.ClientFor(ApiFactory.AliceKey);
        var add = await alice.PostAsJsonAsync("/api/bookmarks", new AddBookmarkRequest("https://search-test.example", "Search me", null));
        var bookmark = (await add.Content.ReadFromJsonAsync<AddBookmarkResponse>())!.Bookmark;
        factory.Agent.Answer = _ => $$"""{"results": [{"id": "{{bookmark.Id}}", "reason": "It matches."}]}""";

        var response = await alice.PostAsJsonAsync("/api/search", new SearchRequest("search", null, null));

        response.EnsureSuccessStatusCode();
        var result = (await response.Content.ReadFromJsonAsync<SearchResponse>())!;
        Assert.Equal(bookmark.Id, Assert.Single(result.Results).Id);
        Assert.Equal("store-alice", factory.Agent.LastStoreId);
    }

    [Fact]
    public async Task Unknown_api_route_is_404_not_the_spa()
    {
        var response = await factory.ClientFor(ApiFactory.AliceKey).GetAsync("/api/does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
