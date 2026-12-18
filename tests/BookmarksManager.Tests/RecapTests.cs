using BookmarksManager.Api;
using BookmarksManager.Api.Auth;
using BookmarksManager.Api.Claude;
using BookmarksManager.Api.Domain;
using BookmarksManager.Api.Recaps;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Tests;

public class RecapTests
{
    private static RecapWorker NewWorker(BookmarkService service, RecapQueue queue, FakePageFetcher fetcher, FakeRecapGenerator generator) =>
        new(queue, service, fetcher, generator,
            new UserDirectory(new StaticOptionsMonitor<List<UserEntry>>([])),
            Options.Create(new ClaudeOptions()), TimeProvider.System, NullLogger<RecapWorker>.Instance);

    [Fact]
    public async Task Readable_page_gives_page_recap()
    {
        var (service, _, queue) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var (bm, _) = await service.AddBookmarkAsync(user, "https://a.example", "a", null);
        var fetcher = new FakePageFetcher { Page = new PageContent(bm.Url, "A", null, "text", Truncated: true) };
        var generator = new FakeRecapGenerator();

        await NewWorker(service, queue, fetcher, generator).ProcessAsync(new RecapJob(user, bm.Id), CancellationToken.None);

        var recap = (await service.GetRecapAsync(user, bm.Id))!;
        Assert.Equal(["page"], generator.Calls);
        Assert.Equal(RecapStatus.Done, recap.Status);
        Assert.Equal(RecapSource.Page, recap.Source);
        Assert.True(recap.Truncated);
        Assert.Equal("a", (await service.FindBookmarkAsync(user, bm.Id))!.Title); // A title given by the user stays.
    }

    [Fact]
    public async Task Bookmark_without_title_gets_the_page_title()
    {
        var (service, _, queue) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var (bm, _) = await service.AddBookmarkAsync(user, "https://a.example/page", null, null);
        Assert.Equal("a.example", bm.Title);
        var fetcher = new FakePageFetcher { Page = new PageContent(bm.Url, "The real title", null, "text", false) };

        await NewWorker(service, queue, fetcher, new FakeRecapGenerator()).ProcessAsync(new RecapJob(user, bm.Id), CancellationToken.None);

        Assert.Equal("The real title", (await service.FindBookmarkAsync(user, bm.Id))!.Title);
    }

    [Fact]
    public async Task Unreadable_page_gives_failed_recap_with_details_and_no_claude_run()
    {
        var (service, _, queue) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var (bm, _) = await service.AddBookmarkAsync(user, "https://a.example", "a", null);
        var generator = new FakeRecapGenerator();
        var worker = NewWorker(service, queue, new FakePageFetcher(), generator);

        var error = await Assert.ThrowsAsync<PageReadException>(() => worker.ProcessAsync(new RecapJob(user, bm.Id), CancellationToken.None));
        var recap = RecapWorker.FailedRecap(bm.Id, error, DateTimeOffset.UnixEpoch);

        Assert.Empty(generator.Calls);                 // No fallback: no Claude run.
        Assert.Equal("page", recap.FailedStep);
        Assert.Equal("Page read failed: HTTP 403 Forbidden", recap.Error);
        Assert.Contains("HTTP status: 403 Forbidden", recap.ErrorDetails);
        Assert.Contains("--- Exception ---", recap.ErrorDetails);
        Assert.Contains(nameof(PageReadException), recap.ErrorDetails);
    }

    [Fact]
    public async Task Worker_saves_failed_recap_when_claude_fails()
    {
        var (service, _, queue) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var (bm, _) = await service.AddBookmarkAsync(user, "https://a.example", "a", null);
        var fetcher = new FakePageFetcher { Page = new PageContent(bm.Url, "A", null, "text", false) };
        var generator = new FakeRecapGenerator
        {
            Error = new ClaudeCliException(ClaudeCliErrorKind.AuthenticationFailed, "Claude Code is not logged in.", "Exit code: 1\napi_error_status: 401"),
        };
        var users = new UserDirectory(new StaticOptionsMonitor<List<UserEntry>>([user]));
        var worker = new RecapWorker(queue, service, fetcher, generator, users, Options.Create(new ClaudeOptions()), TimeProvider.System, NullLogger<RecapWorker>.Instance);

        using var cts = new CancellationTokenSource();
        await worker.StartAsync(cts.Token);       // Enqueues the pending recap of the new bookmark.
        RecapDoc? recap = null;
        for (var i = 0; i < 300 && recap?.Status != RecapStatus.Failed; i++)
        {
            await Task.Delay(10);
            recap = await service.GetRecapAsync(user, bm.Id);
        }
        await worker.StopAsync(CancellationToken.None);

        Assert.Equal(RecapStatus.Failed, recap!.Status);
        Assert.Equal("claude", recap.FailedStep);
        Assert.Equal("Claude Code is not logged in.", recap.Error);
        Assert.Contains("api_error_status: 401", recap.ErrorDetails);
        Assert.Equal("Claude Code is not logged in.", (await service.GetTreeAsync(user)).Bookmarks.Single().RecapError);
    }

    [Fact]
    public void Extract_gets_main_text_of_html()
    {
        var paragraph = string.Concat(Enumerable.Repeat("Minimal APIs are a simplified way to build HTTP APIs in ASP.NET Core. ", 10));
        var html = $"""
            <html><head><title>Minimal APIs overview</title>
            <meta name="description" content="Learn minimal APIs"></head>
            <body><nav>Home | Docs | Login</nav>
            <article><h1>Minimal APIs overview</h1><p>{paragraph}</p><p>{paragraph}</p></article>
            <footer>Copyright</footer></body></html>
            """;

        var page = PageFetcher.Extract("https://learn.example/minimal", html);

        Assert.NotNull(page);
        Assert.Contains("Minimal APIs", page.Title);
        Assert.Contains("simplified way to build HTTP APIs", page.Text);
        Assert.False(page.Truncated);
    }

    [Fact]
    public void Extract_returns_null_for_page_without_text()
    {
        Assert.Null(PageFetcher.Extract("https://x.example", "<html><body><div id='app'></div><script>load()</script></body></html>"));
    }

    [Fact]
    public void Recap_json_is_parsed_and_tags_are_normalized()
    {
        var r = ClaudeCliRecapGenerator.ParseJson("""{"summary": " A page. ", "tags": ["CSharp", "csharp", " Web "], "language": "en"}""", RecapSource.Page, "m", false);

        Assert.Equal("A page.", r.Summary);
        Assert.Equal(["csharp", "web"], r.Tags);
    }

    [Fact]
    public void Empty_recap_is_an_error()
    {
        Assert.Throws<RecapFailedException>(() => ClaudeCliRecapGenerator.ParseJson("""{"summary": "", "tags": [], "language": "en"}""", RecapSource.Page, "m", false));
    }

    [Fact]
    public void Failed_recap_keeps_the_full_exception()
    {
        var error = Assert.Throws<InvalidOperationException>(ThrowWithInner);

        var recap = RecapWorker.FailedRecap("bm1", error, DateTimeOffset.UnixEpoch);

        Assert.Equal(RecapStatus.Failed, recap.Status);
        Assert.Equal("other", recap.FailedStep);
        Assert.Equal("Outer failure.", recap.Error);
        Assert.Equal(error.ToString(), recap.ErrorDetails);
        Assert.Contains(nameof(ThrowWithInner), recap.ErrorDetails);   // stack trace
        Assert.Contains("Inner failure.", recap.ErrorDetails);         // inner exception
    }

    [Fact]
    public void Failed_recap_details_are_cut_when_too_long()
    {
        var recap = RecapWorker.FailedRecap("bm1", new InvalidOperationException(new string('x', 200_000)), DateTimeOffset.UnixEpoch);

        Assert.True(recap.ErrorDetails!.Length <= RecapWorker.MaxErrorDetailsLength + 20);
        Assert.EndsWith("(cut)", recap.ErrorDetails);
    }

    private static void ThrowWithInner()
    {
        try { throw new HttpRequestException("Inner failure."); }
        catch (Exception inner) { throw new InvalidOperationException("Outer failure.", inner); }
    }
}

public sealed class StaticOptionsMonitor<T>(T value) : IOptionsMonitor<T>
{
    public T CurrentValue => value;
    public T Get(string? name) => value;
    public IDisposable? OnChange(Action<T, string?> listener) => null;
}
