using System.Net;
using System.Text.Json;
using BookmarksManager.Api;
using BookmarksManager.Api.Auth;
using BookmarksManager.Api.Claude;
using BookmarksManager.Api.Cli;
using BookmarksManager.Api.Domain;
using BookmarksManager.Api.Recaps;
using BookmarksManager.Api.Search;
using BookmarksManager.Api.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Tests;

/// <summary>Recap generator, search client, URL guard and import, with fakes (no real Claude run).</summary>
public sealed class ClaudeAgentClientTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bm-store-test-");

    public void Dispose() => _root.Delete(recursive: true);

    private static PageContent Page => new("https://a.example/p", "Title", "Desc", "The main text of the page.", Truncated: false);

    [Fact]
    public async Task Recap_run_has_no_tools_an_empty_folder_and_reads_structured_output()
    {
        var cli = new FakeClaudeCli
        {
            Result = _ => new ClaudeCliResult("s", "claude-opus-5-5", "ignored",
                JsonDocument.Parse("""{"summary":"A page.","tags":["Web"],"language":"en"}""").RootElement, TimeSpan.Zero),
        };
        var generator = new ClaudeCliRecapGenerator(cli, Options.Create(new ClaudeOptions()));

        var recap = await generator.FromPageAsync(Page);

        var request = cli.LastRequest!;
        Assert.Equal("bookmark-recap", request.Agent);
        Assert.Equal(["StructuredOutput"], request.ExpectedTools);
        Assert.Empty(cli.FilesSeen);                                   // Empty working directory.
        Assert.False(Directory.Exists(request.WorkingDirectory));      // Deleted after the run.
        Assert.Contains("--json-schema", request.ExtraArguments);
        Assert.Contains("The main text of the page.", request.Prompt);
        Assert.Equal("A page.", recap.Summary);
        Assert.Equal(["web"], recap.Tags);
        Assert.Equal("claude-opus-5-5", recap.Model);
        Assert.Equal(RecapSource.Page, recap.Source);
    }

    [Fact]
    public async Task Recap_falls_back_to_the_json_in_the_final_text()
    {
        var cli = new FakeClaudeCli
        {
            Result = _ => new ClaudeCliResult("s", null, """Here it is: {"summary":"From text.","tags":[],"language":"it"}""", null, TimeSpan.Zero),
        };

        var recap = await new ClaudeCliRecapGenerator(cli, Options.Create(new ClaudeOptions())).FromPageAsync(Page);

        Assert.Equal("From text.", recap.Summary);
        Assert.Equal("bookmark-recap", recap.Model);   // No model in the result: the agent name.
    }

    [Fact]
    public async Task Search_runs_on_a_copy_of_the_user_folder_with_read_only_tools_and_deny_rules()
    {
        var store = new LocalFolderStoreClient(_root.FullName);
        var storeId = await store.CreateStoreAsync("x", "y");
        await store.CreateAsync(storeId, "/README.md", "readme");
        await store.CreateAsync(storeId, "/bookmarks/b1.json", "{}");
        var other = await store.CreateStoreAsync("other", "y");
        await store.CreateAsync(other, "/bookmarks/secret.json", "{}");
        var cli = new FakeClaudeCli();
        var client = new ClaudeCliSearchAgentClient(cli, store, Options.Create(new ClaudeOptions { LogSearchSteps = true }), NullLogger<ClaudeCliSearchAgentClient>.Instance);

        var answer = await client.RunAsync(storeId, "find x", CancellationToken.None);

        var request = cli.LastRequest!;
        Assert.Equal(["/README.md", "/bookmarks/b1.json"], cli.FilesSeen);   // Only this user's files.
        Assert.False(request.WorkingDirectory.StartsWith(store.RootPath, StringComparison.Ordinal));
        Assert.False(Directory.Exists(request.WorkingDirectory));            // Copy deleted after the run.
        Assert.Equal(["Read", "Grep", "Glob", "StructuredOutput"], request.ExpectedTools);
        Assert.True(request.LogEvents);
        var settings = request.ExtraArguments[request.ExtraArguments.ToList().IndexOf("--settings") + 1];
        if (!OperatingSystem.IsWindows())
        {
            Assert.Contains($"Read(/{store.RootPath}/**)", settings);
            Assert.Contains($"Read(/{request.WorkingDirectory}/.claude/**)", settings);
        }
        Assert.Equal("find x", request.Prompt);
        Assert.Equal("""{"results": []}""", answer.Text);
        Assert.Equal("session-1", answer.SessionId);
    }

    [Fact]
    public void Deny_settings_block_data_root_proc_and_app()
    {
        var json = ClaudeCliSearchAgentClient.DenySettings("/home/data/", "/tmp/bm-search-1");

        var deny = JsonDocument.Parse(json).RootElement.GetProperty("permissions").GetProperty("deny").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Contains("Read(//home/data/**)", deny);
        Assert.Contains("Read(//proc/**)", deny);
        Assert.Contains("Read(//app/**)", deny);
        Assert.Contains("Read(//tmp/bm-search-1/.claude/**)", deny);   // The copied agent files.
    }

    [Fact]
    public void Search_needs_local_storage()
    {
        var client = new ClaudeCliSearchAgentClient(new FakeClaudeCli(), new InMemoryStoreClient(), Options.Create(new ClaudeOptions()), NullLogger<ClaudeCliSearchAgentClient>.Instance);
        Assert.False(client.IsConfigured);
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)]
    [InlineData("169.254.169.254", true)]   // Cloud metadata.
    [InlineData("168.63.129.16", true)]     // Azure wire server.
    [InlineData("100.64.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("224.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("::ffff:10.0.0.1", true)]   // IPv4-mapped.
    [InlineData("8.8.8.8", false)]
    [InlineData("140.82.112.3", false)]
    [InlineData("2606:4700::1111", false)]
    public void Address_guard_blocks_internal_addresses(string address, bool blocked)
    {
        Assert.Equal(blocked, AddressGuard.IsBlocked(IPAddress.Parse(address)));
    }

    [Fact]
    public async Task Page_fetcher_refuses_internal_address_with_details()
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectCallback = AddressGuard.ConnectAsync })
        {
            Timeout = TimeSpan.FromSeconds(5),
        };
        var fetcher = new PageFetcher(http, NullLogger<PageFetcher>.Instance);

        var ex = await Assert.ThrowsAsync<PageReadException>(() => fetcher.FetchAsync("http://127.0.0.1:9/admin"));

        Assert.Contains("internal address", ex.Message);
        Assert.Equal("page", ex.FailedStep);
        Assert.Contains("URL: http://127.0.0.1:9/admin", ex.Details);
    }

    [Fact]
    public async Task Import_writes_an_export_into_the_store_folder_named_by_the_setting()
    {
        // Data of a v1 user, exported.
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var folder = await service.AddFolderAsync(user, "Dev", null);
        await service.AddBookmarkAsync(user, "https://a.example", "A", folder.Id);
        var exportDir = Directory.CreateDirectory(Path.Combine(_root.FullName, "export")).FullName;
        await File.WriteAllTextAsync(Path.Combine(exportDir, "alice.json"), Json.Serialize(await service.ExportAsync(user)));

        var store = new LocalFolderStoreClient(Path.Combine(_root.FullName, "data"));
        var imported = new UserEntry { Id = "alice", KeyHash = "", MemoryStoreId = "memstore_01abc" };
        var services = new ServiceCollection()
            .AddSingleton<IMemoryStoreClient>(store)
            .AddSingleton(new UserDirectory(new StaticOptionsMonitor<List<UserEntry>>([imported])))
            .BuildServiceProvider();

        Assert.Equal(0, await Commands.RunAsync(["import", "--all", exportDir], services));
        Assert.Equal(1, await Commands.RunAsync(["import", "--all", exportDir], services));   // Not empty any more: skipped.

        var loaded = new BookmarkService(store, new RecapQueue(), TimeProvider.System, NullLogger<BookmarkService>.Instance);
        var tree = await loaded.GetTreeAsync(imported);
        Assert.Contains(tree.Folders, f => f.Title == "Dev");
        Assert.Equal("A", Assert.Single(tree.Bookmarks).Title);
        Assert.True(File.Exists(Path.Combine(store.StoreDirectory("memstore_01abc"), "README.md")));
    }
}
