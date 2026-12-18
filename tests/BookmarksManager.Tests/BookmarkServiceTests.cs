using BookmarksManager.Api.Domain;
using BookmarksManager.Api.Storage;

namespace BookmarksManager.Tests;

public class BookmarkServiceTests
{
    [Fact]
    public async Task New_store_has_readme_and_inbox()
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);

        var tree = await service.GetTreeAsync(user);

        var inbox = Assert.Single(tree.Folders);
        Assert.Equal(UserData.InboxId, inbox.Id);
        Assert.Null(inbox.ParentId);
    }

    [Fact]
    public async Task Add_bookmark_goes_to_inbox_with_pending_recap_and_job()
    {
        var (service, store, queue) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);

        var (bookmark, duplicate) = await service.AddBookmarkAsync(user, "https://example.com/page", "Example", null);

        Assert.False(duplicate);
        Assert.Equal(UserData.InboxId, bookmark.ParentId);
        Assert.Equal(RecapStatus.Pending, (await service.GetRecapAsync(user, bookmark.Id))!.Status);
        Assert.True(queue.Reader.TryRead(out var job));
        Assert.Equal(bookmark.Id, job.BookmarkId);
        Assert.Contains($"create {StorePaths.Bookmark(bookmark.Id)}", store.Operations);
        Assert.Contains($"create {StorePaths.Recap(bookmark.Id)}", store.Operations);
    }

    [Theory]
    [InlineData("https://Example.com/page/")]
    [InlineData("https://example.com/page#section")]
    public async Task Same_url_returns_existing_bookmark(string sameUrl)
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var (first, _) = await service.AddBookmarkAsync(user, "https://example.com/page", null, null);

        var (second, duplicate) = await service.AddBookmarkAsync(user, sameUrl, null, null);

        Assert.True(duplicate);
        Assert.Equal(first.Id, second.Id);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://example.com/file")]
    [InlineData("javascript:alert(1)")]
    public async Task Invalid_url_is_rejected(string url)
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.AddBookmarkAsync(user, url, null, null));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public async Task Folder_cannot_move_into_its_own_subfolder()
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var a = await service.AddFolderAsync(user, "A", null);
        var b = await service.AddFolderAsync(user, "B", a.Id);
        var c = await service.AddFolderAsync(user, "C", b.Id);

        var intoChild = await Assert.ThrowsAsync<DomainException>(() => service.MoveNodeAsync(user, a.Id, c.Id, null));
        var intoSelf = await Assert.ThrowsAsync<DomainException>(() => service.MoveNodeAsync(user, a.Id, a.Id, null));

        Assert.Equal(400, intoChild.StatusCode);
        Assert.Equal(400, intoSelf.StatusCode);
    }

    [Fact]
    public async Task Move_changes_only_one_file_and_places_item_before_target()
    {
        var (service, store, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var folder = await service.AddFolderAsync(user, "Dev", null);
        var (b1, _) = await service.AddBookmarkAsync(user, "https://one.example", "one", folder.Id);
        var (b2, _) = await service.AddBookmarkAsync(user, "https://two.example", "two", folder.Id);
        var (b3, _) = await service.AddBookmarkAsync(user, "https://three.example", "three", folder.Id);
        store.Clear();

        await service.MoveNodeAsync(user, b3.Id, folder.Id, b2.Id);

        Assert.Equal([$"update {StorePaths.Bookmark(b3.Id)}"], store.Operations);
        var order = (await service.GetTreeAsync(user)).Bookmarks
            .Where(b => b.ParentId == folder.Id).OrderBy(b => b.Order).Select(b => b.Title);
        Assert.Equal(["one", "three", "two"], order);

        // Move to the first place, then again between the first two: still one update each.
        store.Clear();
        await service.MoveNodeAsync(user, b2.Id, folder.Id, b1.Id);
        await service.MoveNodeAsync(user, b1.Id, folder.Id, b3.Id);
        Assert.Equal(2, store.Operations.Count);
        order = (await service.GetTreeAsync(user)).Bookmarks
            .Where(b => b.ParentId == folder.Id).OrderBy(b => b.Order).Select(b => b.Title);
        Assert.Equal(["two", "one", "three"], order);
    }

    [Fact]
    public async Task Delete_folder_removes_content_children_first()
    {
        var (service, store, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var a = await service.AddFolderAsync(user, "A", null);
        var b = await service.AddFolderAsync(user, "B", a.Id);
        var (bm, _) = await service.AddBookmarkAsync(user, "https://x.example", "x", b.Id);
        store.Clear();

        await service.DeleteNodeAsync(user, a.Id);

        Assert.Equal(
            [
                $"delete {StorePaths.Recap(bm.Id)}",
                $"delete {StorePaths.Bookmark(bm.Id)}",
                $"delete {StorePaths.Folder(b.Id)}",
                $"delete {StorePaths.Folder(a.Id)}",
            ],
            store.Operations);
        var tree = await service.GetTreeAsync(user);
        Assert.Empty(tree.Bookmarks);
        Assert.Single(tree.Folders); // Inbox
    }

    [Fact]
    public async Task Inbox_cannot_be_deleted()
    {
        var (service, _, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);

        var ex = await Assert.ThrowsAsync<DomainException>(() => service.DeleteNodeAsync(user, UserData.InboxId));
        Assert.Equal(400, ex.StatusCode);
    }

    [Fact]
    public async Task Load_repairs_orphans()
    {
        var store = new RecordingStore();
        var storeId = await store.CreateStoreAsync("s", "d");
        var now = DateTimeOffset.UtcNow;
        await store.CreateAsync(storeId, StorePaths.Bookmark("b1"), Json.Serialize(new BookmarkDoc
            { Id = "b1", ParentId = "missing-folder", Title = "t", Url = "https://a.example", CreatedAt = now, UpdatedAt = now }));
        await store.CreateAsync(storeId, StorePaths.Recap("ghost"), Json.Serialize(new RecapDoc
            { BookmarkId = "ghost", Status = RecapStatus.Done, Summary = "x", UpdatedAt = now }));
        await store.CreateAsync(storeId, StorePaths.Folder("f1"), Json.Serialize(new FolderDoc
            { Id = "f1", ParentId = "nowhere", Title = "Lost", CreatedAt = now, UpdatedAt = now }));
        await store.CreateAsync(storeId, "/bookmarks/broken.json", "{ not json");
        var (service, _, _) = TestData.NewService(store);
        var user = new BookmarksManager.Api.UserEntry { Id = "u", MemoryStoreId = storeId };

        var tree = await service.GetTreeAsync(user);

        Assert.Contains(tree.Folders, f => f.Id == UserData.InboxId);           // Inbox created
        Assert.Null(tree.Folders.Single(f => f.Id == "f1").ParentId);           // folder to top level
        Assert.Equal(UserData.InboxId, tree.Bookmarks.Single(b => b.Id == "b1").ParentId); // bookmark to Inbox
        Assert.Null(await service.GetRecapAsync(user, "b1"));
        Assert.DoesNotContain((await store.ListAllAsync(storeId)), f => f.Path == StorePaths.Recap("ghost"));
        Assert.Contains((await store.ListAllAsync(storeId)), f => f.Path == StorePaths.Readme);
    }

    [Fact]
    public async Task External_change_is_detected_and_write_is_done_again()
    {
        var (service, store, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var folder = await service.AddFolderAsync(user, "Old", null);
        var memoryId = (await store.ListAllAsync(user.MemoryStoreId)).Single(f => f.Path == StorePaths.Folder(folder.Id)).Id;
        store.ExternalWrite(user.MemoryStoreId, memoryId, Json.Serialize(folder with { Title = "Changed elsewhere" }));

        await service.UpdateNodeAsync(user, folder.Id, "New", null);

        var content = (await store.GetAsync(user.MemoryStoreId, memoryId)).Content;
        Assert.Equal("New", Json.Deserialize<FolderDoc>(content)!.Title);
    }

    [Fact]
    public async Task Changing_url_starts_a_new_recap()
    {
        var (service, _, queue) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var (bm, _) = await service.AddBookmarkAsync(user, "https://a.example", "a", null);
        queue.Reader.TryRead(out _);
        await service.SaveRecapAsync(user, new RecapDoc { BookmarkId = bm.Id, Status = RecapStatus.Done, Summary = "s", UpdatedAt = DateTimeOffset.UtcNow });

        await service.UpdateNodeAsync(user, bm.Id, null, "https://b.example");

        Assert.Equal(RecapStatus.Pending, (await service.GetRecapAsync(user, bm.Id))!.Status);
        Assert.True(queue.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Recap_for_deleted_bookmark_is_ignored()
    {
        var (service, store, _) = TestData.NewService();
        var user = await TestData.NewUserAsync(service);
        var (bm, _) = await service.AddBookmarkAsync(user, "https://a.example", "a", null);
        await service.DeleteNodeAsync(user, bm.Id);

        await service.SaveRecapAsync(user, new RecapDoc { BookmarkId = bm.Id, Status = RecapStatus.Done, UpdatedAt = DateTimeOffset.UtcNow });

        Assert.DoesNotContain(await store.ListAllAsync(user.MemoryStoreId), f => f.Path == StorePaths.Recap(bm.Id));
    }
}
