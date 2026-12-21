using System.Text;
using BookmarksManager.Api.Storage;

namespace BookmarksManager.Tests;

public sealed class LocalFolderStoreClientTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("bm-store-test-");

    public void Dispose() => _root.Delete(recursive: true);

    private static readonly byte[] Bom = [0xEF, 0xBB, 0xBF];

    [Fact]
    public async Task Create_and_update_write_utf8_without_bom()
    {
        var store = new LocalFolderStoreClient(_root.FullName);
        var storeId = await store.CreateStoreAsync("u", "");
        var file = Path.Combine(store.StoreDirectory(storeId), "folders", "a.json");

        var created = await store.CreateAsync(storeId, "/folders/a.json", """{"title":"Città"}""");
        var bytes = await File.ReadAllBytesAsync(file);
        Assert.False(bytes.AsSpan().StartsWith(Bom));
        Assert.Equal("""{"title":"Città"}""", Encoding.UTF8.GetString(bytes));

        await store.UpdateAsync(storeId, "/folders/a.json", """{"title":"Bücher"}""", created.Sha256);
        bytes = await File.ReadAllBytesAsync(file);
        Assert.False(bytes.AsSpan().StartsWith(Bom));
        Assert.Equal("""{"title":"Bücher"}""", Encoding.UTF8.GetString(bytes));
    }

    [Fact]
    public async Task Old_file_with_bom_is_read_and_updated()
    {
        var store = new LocalFolderStoreClient(_root.FullName);
        var storeId = await store.CreateStoreAsync("u", "");
        var dir = Directory.CreateDirectory(Path.Combine(store.StoreDirectory(storeId), "folders")).FullName;
        var file = Path.Combine(dir, "old.json");
        await File.WriteAllBytesAsync(file, [.. Bom, .. Encoding.UTF8.GetBytes("""{"title":"Old"}""")]);

        var read = await store.GetAsync(storeId, "/folders/old.json");
        Assert.Equal("""{"title":"Old"}""", read.Content);          // The BOM is not in the content.

        var listed = Assert.Single(await store.ListAllAsync(storeId));
        Assert.Equal(read.Sha256, listed.Sha256);

        await store.UpdateAsync(storeId, "/folders/old.json", """{"title":"New"}""", read.Sha256);   // The SHA-256 check passes.
        Assert.False((await File.ReadAllBytesAsync(file)).AsSpan().StartsWith(Bom));
    }
}
