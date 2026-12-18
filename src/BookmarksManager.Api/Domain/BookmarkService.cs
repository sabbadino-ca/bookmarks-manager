using System.Collections.Concurrent;
using BookmarksManager.Api.Recaps;
using BookmarksManager.Api.Storage;

namespace BookmarksManager.Api.Domain;

/// <summary>
/// All operations on the bookmark data of a user.
/// The memory store is the master copy; this class keeps an in-memory cache per user.
/// Each write goes to the store first, then to the cache. One lock per user.
/// </summary>
public sealed class BookmarkService(
    IMemoryStoreClient store,
    RecapQueue recapQueue,
    TimeProvider time,
    ILogger<BookmarkService> logger)
{
    private sealed class Slot
    {
        public readonly SemaphoreSlim Lock = new(1, 1);
        public UserData? Data;
    }

    private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.Ordinal);

    // ---------------------------------------------------------------- user setup

    /// <summary>Creates the memory store of a new user, with README and Inbox. Returns the store id.</summary>
    public async Task<string> InitializeStoreAsync(string userId, CancellationToken ct = default)
    {
        var storeId = await store.CreateStoreAsync($"bookmarks-{userId}", $"Bookmarks of user '{userId}'", ct);
        await store.CreateAsync(storeId, StorePaths.Readme, StoreReadme.Text, ct);
        var now = time.GetUtcNow();
        var inbox = new FolderDoc { Id = UserData.InboxId, ParentId = null, Title = "Inbox", Order = 1, CreatedAt = now, UpdatedAt = now };
        await store.CreateAsync(storeId, StorePaths.Folder(inbox.Id), Json.Serialize(inbox), ct);
        return storeId;
    }

    // ---------------------------------------------------------------- read

    public Task<TreeDto> GetTreeAsync(UserEntry user, CancellationToken ct = default) =>
        WithUserAsync(user, data => Task.FromResult(TreeDto.From(data)), ct);

    public Task<RecapDoc?> GetRecapAsync(UserEntry user, string bookmarkId, CancellationToken ct = default) =>
        WithUserAsync(user, data =>
        {
            if (!data.Bookmarks.ContainsKey(bookmarkId)) throw new DomainException(404, "Bookmark not found.");
            return Task.FromResult(data.Recaps.GetValueOrDefault(bookmarkId));
        }, ct);

    public Task<BookmarkDoc?> FindBookmarkAsync(UserEntry user, string bookmarkId, CancellationToken ct = default) =>
        WithUserAsync(user, data => Task.FromResult(data.Bookmarks.GetValueOrDefault(bookmarkId)), ct);

    /// <summary>Runs a read-only function on a snapshot of the user data (under the user lock).</summary>
    public Task<T> ReadAsync<T>(UserEntry user, Func<UserData, T> read, CancellationToken ct = default) =>
        WithUserAsync(user, data => Task.FromResult(read(data)), ct);

    public Task<ExportDto> ExportAsync(UserEntry user, CancellationToken ct = default) =>
        WithUserAsync(user, data => Task.FromResult(new ExportDto(
            time.GetUtcNow(),
            data.Folders.Values.OrderBy(f => f.Id).ToList(),
            data.Bookmarks.Values.OrderBy(b => b.Id).ToList(),
            data.Recaps.Values.OrderBy(r => r.BookmarkId).ToList())), ct);

    public Task<IReadOnlyList<string>> PendingRecapsAsync(UserEntry user, CancellationToken ct = default) =>
        WithUserAsync<IReadOnlyList<string>>(user, data => Task.FromResult<IReadOnlyList<string>>(
            data.Recaps.Values.Where(r => r.Status == RecapStatus.Pending).Select(r => r.BookmarkId).ToList()), ct);

    // ---------------------------------------------------------------- write

    public Task<(BookmarkDoc Bookmark, bool Duplicate)> AddBookmarkAsync(
        UserEntry user, string url, string? title, string? parentId, CancellationToken ct = default) =>
        WithUserAsync(user, async data =>
        {
            url = (url ?? "").Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new DomainException(400, "The URL must be an absolute http or https URL.");

            var existing = data.FindByUrl(url);
            if (existing is not null) return (existing, true);

            parentId ??= UserData.InboxId;
            if (!data.IsFolder(parentId)) throw new DomainException(400, "The parent folder does not exist.");

            var now = time.GetUtcNow();
            var bookmark = new BookmarkDoc
            {
                Id = NewId(),
                ParentId = parentId,
                Title = string.IsNullOrWhiteSpace(title) ? uri.Host : title.Trim(),
                Url = url,
                Order = data.NextOrder(parentId),
                CreatedAt = now,
                UpdatedAt = now,
            };
            await PutAsync(user, data, StorePaths.Bookmark(bookmark.Id), Json.Serialize(bookmark), ct);
            data.Bookmarks[bookmark.Id] = bookmark;

            await SetPendingRecapAsync(user, data, bookmark.Id, ct);
            return (bookmark, false);
        }, ct);

    public Task<FolderDoc> AddFolderAsync(UserEntry user, string title, string? parentId, CancellationToken ct = default) =>
        WithUserAsync(user, async data =>
        {
            if (string.IsNullOrWhiteSpace(title)) throw new DomainException(400, "The folder title is required.");
            if (parentId is not null && !data.IsFolder(parentId)) throw new DomainException(400, "The parent folder does not exist.");
            var now = time.GetUtcNow();
            var folder = new FolderDoc
            {
                Id = NewId(),
                ParentId = parentId,
                Title = title.Trim(),
                Order = data.NextOrder(parentId),
                CreatedAt = now,
                UpdatedAt = now,
            };
            await PutAsync(user, data, StorePaths.Folder(folder.Id), Json.Serialize(folder), ct);
            data.Folders[folder.Id] = folder;
            return folder;
        }, ct);

    /// <summary>Renames a folder or a bookmark, or changes the URL of a bookmark.</summary>
    public Task UpdateNodeAsync(UserEntry user, string id, string? title, string? url, CancellationToken ct = default) =>
        WithUserAsync(user, async data =>
        {
            if (title is not null && string.IsNullOrWhiteSpace(title)) throw new DomainException(400, "The title cannot be empty.");
            var now = time.GetUtcNow();
            if (data.Folders.TryGetValue(id, out var folder))
            {
                if (url is not null) throw new DomainException(400, "A folder has no URL.");
                if (title is null) return 0;
                var updated = folder with { Title = title.Trim(), UpdatedAt = now };
                await PutAsync(user, data, StorePaths.Folder(id), Json.Serialize(updated), ct);
                data.Folders[id] = updated;
                return 0;
            }
            if (data.Bookmarks.TryGetValue(id, out var bookmark))
            {
                var urlChanged = false;
                if (url is not null)
                {
                    url = url.Trim();
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                        throw new DomainException(400, "The URL must be an absolute http or https URL.");
                    var other = data.FindByUrl(url);
                    if (other is not null && other.Id != id) throw new DomainException(409, "Another bookmark has this URL.");
                    urlChanged = UserData.UrlKey(url) != UserData.UrlKey(bookmark.Url);
                }
                var updated = bookmark with { Title = title?.Trim() ?? bookmark.Title, Url = url ?? bookmark.Url, UpdatedAt = now };
                await PutAsync(user, data, StorePaths.Bookmark(id), Json.Serialize(updated), ct);
                data.Bookmarks[id] = updated;
                if (urlChanged) await SetPendingRecapAsync(user, data, id, ct);
                return 0;
            }
            throw new DomainException(404, "Node not found.");
        }, ct);

    /// <summary>Moves a folder or bookmark. Only the moved file changes (fractional order).</summary>
    public Task MoveNodeAsync(UserEntry user, string id, string? parentId, string? beforeId, CancellationToken ct = default) =>
        WithUserAsync(user, async data =>
        {
            if (parentId is not null && !data.IsFolder(parentId)) throw new DomainException(400, "The target folder does not exist.");
            if (beforeId == id) throw new DomainException(400, "An item cannot be placed before itself.");
            var now = time.GetUtcNow();

            if (data.Folders.TryGetValue(id, out var folder))
            {
                if (parentId is not null && data.IsSelfOrDescendant(parentId, id))
                    throw new DomainException(400, "A folder cannot be moved into itself or into one of its sub-folders.");
                var order = beforeId is null ? data.NextOrder(parentId, id) : data.OrderBefore(parentId, beforeId, id);
                var updated = folder with { ParentId = parentId, Order = order, UpdatedAt = now };
                await PutAsync(user, data, StorePaths.Folder(id), Json.Serialize(updated), ct);
                data.Folders[id] = updated;
                return 0;
            }
            if (data.Bookmarks.TryGetValue(id, out var bookmark))
            {
                if (parentId is null) throw new DomainException(400, "A bookmark must be in a folder.");
                var order = beforeId is null ? data.NextOrder(parentId, id) : data.OrderBefore(parentId, beforeId, id);
                var updated = bookmark with { ParentId = parentId, Order = order, UpdatedAt = now };
                await PutAsync(user, data, StorePaths.Bookmark(id), Json.Serialize(updated), ct);
                data.Bookmarks[id] = updated;
                return 0;
            }
            throw new DomainException(404, "Node not found.");
        }, ct);

    /// <summary>
    /// Deletes a bookmark (and its recap) or a folder with all its content.
    /// Order: recaps, bookmarks, sub-folders (deepest first), folder. If it stops half-way, the tree stays valid.
    /// </summary>
    public Task DeleteNodeAsync(UserEntry user, string id, CancellationToken ct = default) =>
        WithUserAsync(user, async data =>
        {
            if (data.Bookmarks.ContainsKey(id))
            {
                await DeleteBookmarkAsync(user, data, id, ct);
                return 0;
            }
            if (!data.Folders.ContainsKey(id)) throw new DomainException(404, "Node not found.");
            if (id == UserData.InboxId) throw new DomainException(400, "The Inbox folder cannot be deleted.");

            foreach (var folderId in data.FoldersDeepestFirst(id))
            {
                foreach (var bookmark in data.ChildBookmarks(folderId).ToList())
                    await DeleteBookmarkAsync(user, data, bookmark.Id, ct);
                await RemoveAsync(user, data, StorePaths.Folder(folderId), ct);
                data.Folders.Remove(folderId);
            }
            return 0;
        }, ct);

    /// <summary>Sets the recap of a bookmark to pending and starts a new recap.</summary>
    public Task RequestRecapAsync(UserEntry user, string bookmarkId, CancellationToken ct = default) =>
        WithUserAsync(user, async data =>
        {
            if (!data.Bookmarks.ContainsKey(bookmarkId)) throw new DomainException(404, "Bookmark not found.");
            await SetPendingRecapAsync(user, data, bookmarkId, ct);
            return 0;
        }, ct);

    /// <summary>Saves a recap made by the worker. Ignored if the bookmark was deleted in the meantime.</summary>
    public Task SaveRecapAsync(UserEntry user, RecapDoc recap, CancellationToken ct = default) =>
        WithUserAsync(user, async data =>
        {
            if (!data.Bookmarks.ContainsKey(recap.BookmarkId)) return 0;
            await PutAsync(user, data, StorePaths.Recap(recap.BookmarkId), Json.Serialize(recap), ct);
            data.Recaps[recap.BookmarkId] = recap;
            return 0;
        }, ct);

    /// <summary>Removes the cache of a user. The next access reads the store again.</summary>
    public void Invalidate(UserEntry user)
    {
        if (_slots.TryGetValue(user.Id, out var slot)) slot.Data = null;
    }

    // ---------------------------------------------------------------- internals

    private async Task SetPendingRecapAsync(UserEntry user, UserData data, string bookmarkId, CancellationToken ct)
    {
        var recap = new RecapDoc { BookmarkId = bookmarkId, Status = RecapStatus.Pending, UpdatedAt = time.GetUtcNow() };
        await PutAsync(user, data, StorePaths.Recap(bookmarkId), Json.Serialize(recap), ct);
        data.Recaps[bookmarkId] = recap;
        recapQueue.Enqueue(new RecapJob(user, bookmarkId));
    }

    private async Task DeleteBookmarkAsync(UserEntry user, UserData data, string bookmarkId, CancellationToken ct)
    {
        await RemoveAsync(user, data, StorePaths.Recap(bookmarkId), ct);
        data.Recaps.Remove(bookmarkId);
        await RemoveAsync(user, data, StorePaths.Bookmark(bookmarkId), ct);
        data.Bookmarks.Remove(bookmarkId);
    }

    private async Task<T> WithUserAsync<T>(UserEntry user, Func<UserData, Task<T>> action, CancellationToken ct)
    {
        var slot = _slots.GetOrAdd(user.Id, _ => new Slot());
        await slot.Lock.WaitAsync(ct);
        try
        {
            slot.Data ??= await LoadAsync(user, ct);
            return await action(slot.Data);
        }
        finally
        {
            slot.Lock.Release();
        }
    }

    /// <summary>Writes a file: update (with content_sha256 precondition) if it exists, else create.</summary>
    private async Task PutAsync(UserEntry user, UserData data, string path, string content, CancellationToken ct)
    {
        StoredFile file;
        if (data.Files.TryGetValue(path, out var existing))
        {
            try
            {
                file = await store.UpdateAsync(user.MemoryStoreId, existing.MemoryId, content, existing.Sha256, ct);
            }
            catch (PreconditionFailedException)
            {
                // Another writer changed the file. Read the current version and write again once.
                logger.LogWarning("File {Path} of user {User} was changed outside the app. Writing the new version again.", path, user.Id);
                var current = await store.GetAsync(user.MemoryStoreId, existing.MemoryId, ct);
                file = await store.UpdateAsync(user.MemoryStoreId, existing.MemoryId, content, current.Sha256, ct);
            }
        }
        else
        {
            file = await store.CreateAsync(user.MemoryStoreId, path, content, ct);
        }
        data.Files[path] = new FileRef(file.Id, file.Sha256);
    }

    private async Task RemoveAsync(UserEntry user, UserData data, string path, CancellationToken ct)
    {
        if (data.Files.TryGetValue(path, out var existing))
        {
            await store.DeleteAsync(user.MemoryStoreId, existing.MemoryId, ct);
            data.Files.Remove(path);
        }
    }

    /// <summary>Reads all files of the user's store and repairs problems (orphans, missing Inbox).</summary>
    private async Task<UserData> LoadAsync(UserEntry user, CancellationToken ct)
    {
        var files = await store.ListAllAsync(user.MemoryStoreId, ct);
        var data = new UserData();
        foreach (var file in files)
        {
            data.Files[file.Path] = new FileRef(file.Id, file.Sha256);
            try
            {
                if (StorePaths.TryGetId(file.Path, StorePaths.FoldersPrefix, out var folderId))
                {
                    var f = Json.Deserialize<FolderDoc>(file.Content);
                    if (f is not null && f.Id == folderId) data.Folders[f.Id] = f;
                }
                else if (StorePaths.TryGetId(file.Path, StorePaths.BookmarksPrefix, out var bookmarkId))
                {
                    var b = Json.Deserialize<BookmarkDoc>(file.Content);
                    if (b is not null && b.Id == bookmarkId) data.Bookmarks[b.Id] = b;
                }
                else if (StorePaths.TryGetId(file.Path, StorePaths.RecapsPrefix, out var recapId))
                {
                    var r = Json.Deserialize<RecapDoc>(file.Content);
                    if (r is not null && r.BookmarkId == recapId) data.Recaps[r.BookmarkId] = r;
                }
            }
            catch (System.Text.Json.JsonException ex)
            {
                logger.LogWarning(ex, "Cannot read file {Path} of user {User}. The file is ignored.", file.Path, user.Id);
            }
        }
        await RepairAsync(user, data, ct);
        logger.LogInformation("Loaded user {User}: {Folders} folders, {Bookmarks} bookmarks, {Recaps} recaps.",
            user.Id, data.Folders.Count, data.Bookmarks.Count, data.Recaps.Count);
        return data;
    }

    private async Task RepairAsync(UserEntry user, UserData data, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        if (!data.Folders.ContainsKey(UserData.InboxId))
        {
            var inbox = new FolderDoc { Id = UserData.InboxId, Title = "Inbox", Order = data.NextOrder(null), CreatedAt = now, UpdatedAt = now };
            await PutAsync(user, data, StorePaths.Folder(inbox.Id), Json.Serialize(inbox), ct);
            data.Folders[inbox.Id] = inbox;
        }
        // Missing or old README (the search agent reads it): write the current text.
        if (!data.Files.TryGetValue(StorePaths.Readme, out var readme) || readme.Sha256 != InMemoryStoreClient.Sha256(StoreReadme.Text))
            await PutAsync(user, data, StorePaths.Readme, StoreReadme.Text, ct);

        // Folders whose parent does not exist, or that are in a cycle -> top level.
        foreach (var folder in data.Folders.Values.ToList())
        {
            var broken = folder.ParentId is not null &&
                         (!data.Folders.ContainsKey(folder.ParentId) || data.IsSelfOrDescendant(folder.ParentId, folder.Id));
            if (!broken) continue;
            logger.LogWarning("Repair: folder {Folder} of user {User} moved to top level.", folder.Id, user.Id);
            var fixedFolder = folder with { ParentId = null, Order = data.NextOrder(null, folder.Id), UpdatedAt = now };
            await PutAsync(user, data, StorePaths.Folder(folder.Id), Json.Serialize(fixedFolder), ct);
            data.Folders[folder.Id] = fixedFolder;
        }

        // Bookmarks whose folder does not exist -> Inbox.
        foreach (var bookmark in data.Bookmarks.Values.Where(b => !data.Folders.ContainsKey(b.ParentId)).ToList())
        {
            logger.LogWarning("Repair: bookmark {Bookmark} of user {User} moved to Inbox.", bookmark.Id, user.Id);
            var fixedBookmark = bookmark with { ParentId = UserData.InboxId, Order = data.NextOrder(UserData.InboxId, bookmark.Id), UpdatedAt = now };
            await PutAsync(user, data, StorePaths.Bookmark(bookmark.Id), Json.Serialize(fixedBookmark), ct);
            data.Bookmarks[bookmark.Id] = fixedBookmark;
        }

        // Recaps without a bookmark -> delete.
        foreach (var recapId in data.Recaps.Keys.Where(id => !data.Bookmarks.ContainsKey(id)).ToList())
        {
            logger.LogWarning("Repair: recap {Recap} of user {User} has no bookmark and is deleted.", recapId, user.Id);
            await RemoveAsync(user, data, StorePaths.Recap(recapId), ct);
            data.Recaps.Remove(recapId);
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..16];
}

public sealed record TreeFolderDto(string Id, string? ParentId, string Title, double Order);

public sealed record TreeBookmarkDto(string Id, string ParentId, string Title, string Url, double Order, string? RecapStatus, string? RecapSource, string? RecapError);

public sealed record TreeDto(IReadOnlyList<TreeFolderDto> Folders, IReadOnlyList<TreeBookmarkDto> Bookmarks)
{
    public static TreeDto From(UserData data) => new(
        data.Folders.Values.OrderBy(f => f.Order).Select(f => new TreeFolderDto(f.Id, f.ParentId, f.Title, f.Order)).ToList(),
        data.Bookmarks.Values.OrderBy(b => b.Order).Select(b =>
        {
            var recap = data.Recaps.GetValueOrDefault(b.Id);
            return new TreeBookmarkDto(b.Id, b.ParentId, b.Title, b.Url, b.Order, recap?.Status, recap?.Source,
                recap?.Status == Domain.RecapStatus.Failed ? recap.Error : null);
        }).ToList());
}

public sealed record ExportDto(
    DateTimeOffset ExportedAt,
    IReadOnlyList<FolderDoc> Folders,
    IReadOnlyList<BookmarkDoc> Bookmarks,
    IReadOnlyList<RecapDoc> Recaps);
