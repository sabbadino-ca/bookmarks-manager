using BookmarksManager.Api.Auth;
using BookmarksManager.Api.Claude;
using BookmarksManager.Api.Domain;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Api.Recaps;

/// <summary>
/// Background worker that makes the AI recaps.
/// At start-up it loads every user (this also repairs the data) and enqueues the recaps that are still pending.
/// </summary>
public sealed class RecapWorker(
    RecapQueue queue,
    BookmarkService bookmarks,
    IPageFetcher fetcher,
    IRecapGenerator generator,
    UserDirectory users,
    IOptions<ClaudeOptions> options,
    TimeProvider time,
    ILogger<RecapWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        await EnqueuePendingAsync(stoppingToken);

        var workers = Enumerable.Range(0, Math.Max(1, options.Value.RecapConcurrency))
            .Select(_ => RunLoopAsync(stoppingToken));
        await Task.WhenAll(workers);
    }

    private async Task EnqueuePendingAsync(CancellationToken ct)
    {
        foreach (var user in users.All)
        {
            try
            {
                foreach (var id in await bookmarks.PendingRecapsAsync(user, ct))
                    queue.Enqueue(new RecapJob(user, id));
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Cannot load the data of user {User} at start-up.", user.Id);
            }
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            await foreach (var job in queue.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await ProcessAsync(job, ct);
                }
                catch (ClaudeCliException ex) when (ex.Kind == ClaudeCliErrorKind.RateLimited && !ct.IsCancellationRequested)
                {
                    // Temporary: the recap stays pending and is tried again later.
                    var wait = TimeSpan.FromMinutes(Math.Max(1, options.Value.RateLimitRetryMinutes));
                    logger.LogWarning("Recap of bookmark {Bookmark}: {Error} Next try in {Minutes} minutes.", job.BookmarkId, ex.Message, wait.TotalMinutes);
                    await Task.Delay(wait, time, ct);
                    queue.Enqueue(job);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogError(ex, "Recap of bookmark {Bookmark} (user {User}) failed.", job.BookmarkId, job.User.Id);
                    await SaveFailedAsync(job, ex, ct);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shut-down.
        }
    }

    public async Task ProcessAsync(RecapJob job, CancellationToken ct)
    {
        var bookmark = await bookmarks.FindBookmarkAsync(job.User, job.BookmarkId, ct);
        if (bookmark is null) return; // Deleted in the meantime.

        // No fallback: if the page cannot be read, FetchAsync throws and the recap is saved as failed with all the details.
        var page = await fetcher.FetchAsync(bookmark.Url, ct);
        var result = await generator.FromPageAsync(page, ct);

        // Saved without a title (the default is the host name): use the title of the page.
        if (!string.IsNullOrWhiteSpace(page.Title) && Uri.TryCreate(bookmark.Url, UriKind.Absolute, out var uri) && bookmark.Title == uri.Host)
            await bookmarks.UpdateNodeAsync(job.User, bookmark.Id, page.Title, null, ct);

        await bookmarks.SaveRecapAsync(job.User, new RecapDoc
        {
            BookmarkId = bookmark.Id,
            Status = RecapStatus.Done,
            Summary = result.Summary,
            Tags = result.Tags,
            Language = result.Language,
            Source = result.Source,
            Truncated = result.Truncated,
            Model = result.Model,
            UpdatedAt = time.GetUtcNow(),
        }, ct);
        logger.LogInformation("Recap of bookmark {Bookmark} done (source: {Source}).", bookmark.Id, result.Source);
    }

    /// <summary>Max length of <see cref="RecapDoc.ErrorDetails"/>.</summary>
    public const int MaxErrorDetailsLength = 64_000;

    private async Task SaveFailedAsync(RecapJob job, Exception error, CancellationToken ct)
    {
        try
        {
            await bookmarks.SaveRecapAsync(job.User, FailedRecap(job.BookmarkId, error, time.GetUtcNow()), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Cannot save the failed status of recap {Bookmark}.", job.BookmarkId);
        }
    }

    /// <summary>
    /// The recap of a failed job: the message, the failed step, and the full details: the data of the failure
    /// (URL, HTTP status, CLI arguments, exit code, stderr, …) and the full exception with its stack trace.
    /// </summary>
    public static RecapDoc FailedRecap(string bookmarkId, Exception error, DateTimeOffset now)
    {
        var detailed = error as IDetailedError;
        var details = detailed is { Details.Length: > 0 }
            ? $"{detailed.Details.TrimEnd()}\n\n--- Exception ---\n{error}"
            : error.ToString();
        if (details.Length > MaxErrorDetailsLength)
            details = details[..MaxErrorDetailsLength] + "\n… (cut)";
        return new RecapDoc
        {
            BookmarkId = bookmarkId,
            Status = RecapStatus.Failed,
            Error = error.Message,
            FailedStep = detailed?.FailedStep ?? "other",
            ErrorDetails = details,
            UpdatedAt = now,
        };
    }
}
