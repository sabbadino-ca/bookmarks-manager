using System.Net;
using Anthropic;
using BookmarksManager.Api;
using BookmarksManager.Api.Auth;
using BookmarksManager.Api.Cli;
using BookmarksManager.Api.Domain;
using BookmarksManager.Api.Endpoints;
using BookmarksManager.Api.Recaps;
using BookmarksManager.Api.Search;
using BookmarksManager.Api.Storage;
using Microsoft.Extensions.Options;

// Admin commands (add-user, export) come first; the other arguments go to the configuration.
var commandArgs = args.Length > 0 && Commands.Names.Contains(args[0])
    ? args.TakeWhile(a => !a.StartsWith("--", StringComparison.Ordinal) || a == "--all").ToArray()
    : [];
var builder = WebApplication.CreateBuilder(args.Skip(commandArgs.Length).ToArray());

builder.Services.Configure<List<UserEntry>>(builder.Configuration.GetSection("Users"));
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.Configure<ClaudeOptions>(builder.Configuration.GetSection("Claude"));

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ => new AnthropicClient()); // ANTHROPIC_API_KEY, or the `ant auth login` profile.
builder.Services.AddSingleton<IMemoryStoreClient>(sp =>
{
    var storage = sp.GetRequiredService<IOptions<StorageOptions>>().Value;
    return storage.Mode switch
    {
        "Claude" => new ClaudeMemoryStoreClient(sp.GetRequiredService<AnthropicClient>()),
        "Local" => new LocalFolderStoreClient(Path.GetFullPath(storage.LocalPath, sp.GetRequiredService<IWebHostEnvironment>().ContentRootPath)),
        "InMemory" => new InMemoryStoreClient(),
        _ => throw new InvalidOperationException($"Unknown Storage:Mode '{storage.Mode}'. Use Claude, Local or InMemory."),
    };
});
builder.Services.AddSingleton<UserDirectory>();
builder.Services.AddSingleton<RecapQueue>();
builder.Services.AddSingleton<BookmarkService>();

builder.Services.AddHttpClient<IPageFetcher, PageFetcher>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(15);
    http.DefaultRequestHeaders.UserAgent.ParseAdd(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36 BookmarksManager/1.0");
    http.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml;q=0.9,*/*;q=0.5");
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = true,
    MaxAutomaticRedirections = 5,
    AutomaticDecompression = DecompressionMethods.All,
});
builder.Services.AddSingleton<IRecapGenerator, ClaudeRecapGenerator>();
if (builder.Configuration.GetValue("Recaps:Enabled", true))
    builder.Services.AddHostedService<RecapWorker>();

builder.Services.AddSingleton<ISearchAgentClient, ClaudeSearchAgentClient>();
builder.Services.AddSingleton<AiSearchService>();

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase);

var app = builder.Build();

if (commandArgs.Length > 0)
    return await Commands.RunAsync(commandArgs, app.Services);

app.UseApiErrors();
app.UseMiddleware<ApiKeyMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapApi();
app.MapFallback("/api/{**rest}", () => Results.NotFound());
app.MapFallbackToFile("index.html"); // SPA routes: /add, /login, /setup

await app.RunAsync();
return 0;

public partial class Program;
