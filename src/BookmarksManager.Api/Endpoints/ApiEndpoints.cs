using Anthropic.Exceptions;
using BookmarksManager.Api.Auth;
using BookmarksManager.Api.Domain;
using BookmarksManager.Api.Search;

namespace BookmarksManager.Api.Endpoints;

public sealed record AddBookmarkRequest(string Url, string? Title, string? ParentId);
public sealed record AddBookmarkResponse(BookmarkDoc Bookmark, bool Duplicate);
public sealed record AddFolderRequest(string Title, string? ParentId);
public sealed record UpdateNodeRequest(string? Title, string? Url);
public sealed record MoveNodeRequest(string? ParentId, string? BeforeId);
public sealed record SearchRequest(string Query, string? FolderId, string? SearchId);

public static class ApiEndpoints
{
    public static void MapApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/me", (HttpContext http) => Results.Ok(new { id = ApiKeyMiddleware.CurrentUser(http).Id }));

        api.MapGet("/tree", (HttpContext http, BookmarkService s, CancellationToken ct) =>
            s.GetTreeAsync(ApiKeyMiddleware.CurrentUser(http), ct));

        api.MapPost("/bookmarks", async (AddBookmarkRequest r, HttpContext http, BookmarkService s, CancellationToken ct) =>
        {
            var (bookmark, duplicate) = await s.AddBookmarkAsync(ApiKeyMiddleware.CurrentUser(http), r.Url, r.Title, r.ParentId, ct);
            var body = new AddBookmarkResponse(bookmark, duplicate);
            return duplicate ? Results.Ok(body) : Results.Created($"/api/bookmarks/{bookmark.Id}", body);
        });

        api.MapPost("/folders", async (AddFolderRequest r, HttpContext http, BookmarkService s, CancellationToken ct) =>
        {
            var folder = await s.AddFolderAsync(ApiKeyMiddleware.CurrentUser(http), r.Title, r.ParentId, ct);
            return Results.Created($"/api/folders/{folder.Id}", folder);
        });

        api.MapPatch("/nodes/{id}", async (string id, UpdateNodeRequest r, HttpContext http, BookmarkService s, CancellationToken ct) =>
        {
            await s.UpdateNodeAsync(ApiKeyMiddleware.CurrentUser(http), id, r.Title, r.Url, ct);
            return Results.NoContent();
        });

        api.MapPost("/nodes/{id}/move", async (string id, MoveNodeRequest r, HttpContext http, BookmarkService s, CancellationToken ct) =>
        {
            await s.MoveNodeAsync(ApiKeyMiddleware.CurrentUser(http), id, r.ParentId, r.BeforeId, ct);
            return Results.NoContent();
        });

        api.MapDelete("/nodes/{id}", async (string id, HttpContext http, BookmarkService s, CancellationToken ct) =>
        {
            await s.DeleteNodeAsync(ApiKeyMiddleware.CurrentUser(http), id, ct);
            return Results.NoContent();
        });

        api.MapGet("/bookmarks/{id}/recap", async (string id, HttpContext http, BookmarkService s, CancellationToken ct) =>
        {
            var recap = await s.GetRecapAsync(ApiKeyMiddleware.CurrentUser(http), id, ct);
            return recap is null ? Results.NotFound() : Results.Ok(recap);
        });

        api.MapPost("/bookmarks/{id}/recap", async (string id, HttpContext http, BookmarkService s, CancellationToken ct) =>
        {
            await s.RequestRecapAsync(ApiKeyMiddleware.CurrentUser(http), id, ct);
            return Results.Accepted();
        });

        api.MapPost("/search", (SearchRequest r, HttpContext http, AiSearchService s, CancellationToken ct) =>
            s.SearchAsync(ApiKeyMiddleware.CurrentUser(http), r.Query, r.FolderId, r.SearchId, ct));

        api.MapPost("/search/{searchId}/cancel", (string searchId, HttpContext http, AiSearchService s) =>
            s.Cancel(ApiKeyMiddleware.CurrentUser(http), searchId) ? Results.Accepted() : Results.NotFound());

        api.MapGet("/export", async (HttpContext http, BookmarkService s, TimeProvider time, CancellationToken ct) =>
        {
            var user = ApiKeyMiddleware.CurrentUser(http);
            var export = await s.ExportAsync(user, ct);
            var bytes = System.Text.Encoding.UTF8.GetBytes(Json.Serialize(export));
            return Results.File(bytes, "application/json", $"bookmarks-{user.Id}-{time.GetUtcNow():yyyyMMdd-HHmm}.json");
        });
    }

    /// <summary>Maps domain and Anthropic errors to JSON problem responses.</summary>
    public static IApplicationBuilder UseApiErrors(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        try
        {
            await next(context);
        }
        catch (DomainException ex) when (!context.Response.HasStarted)
        {
            await WriteProblem(context, ex.StatusCode, ex.Message);
        }
        catch (AnthropicException ex) when (!context.Response.HasStarted)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Api").LogError(ex, "Anthropic API error.");
            await WriteProblem(context, StatusCodes.Status502BadGateway, "The storage or AI service returned an error. Try again later.");
        }
    });

    private static Task WriteProblem(HttpContext context, int status, string title)
    {
        context.Response.StatusCode = status;
        return context.Response.WriteAsJsonAsync(new { status, title });
    }
}
