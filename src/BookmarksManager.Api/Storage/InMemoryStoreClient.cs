using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace BookmarksManager.Api.Storage;

/// <summary>Memory store kept in process memory. For tests and for a quick local run without persistence.</summary>
public class InMemoryStoreClient : IMemoryStoreClient
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, StoredFile>> _stores = new();

    public virtual Task<string> CreateStoreAsync(string name, string description, CancellationToken ct = default)
    {
        var id = "memstore_" + Guid.NewGuid().ToString("N");
        _stores[id] = new();
        return Task.FromResult(id);
    }

    public virtual Task<IReadOnlyList<StoredFile>> ListAllAsync(string storeId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StoredFile>>(Store(storeId).Values.OrderBy(f => f.Path, StringComparer.Ordinal).ToList());

    public virtual Task<StoredFile> GetAsync(string storeId, string memoryId, CancellationToken ct = default) =>
        Task.FromResult(Store(storeId).TryGetValue(memoryId, out var f) ? f : throw new KeyNotFoundException(memoryId));

    public virtual Task<StoredFile> CreateAsync(string storeId, string path, string content, CancellationToken ct = default)
    {
        var store = Store(storeId);
        lock (store)
        {
            if (store.Values.Any(f => f.Path == path))
                throw new InvalidOperationException($"Path '{path}' already exists.");
            var file = new StoredFile("mem_" + Guid.NewGuid().ToString("N"), path, content, Sha256(content));
            store[file.Id] = file;
            return Task.FromResult(file);
        }
    }

    public virtual Task<StoredFile> UpdateAsync(string storeId, string memoryId, string content, string? expectedSha256, CancellationToken ct = default)
    {
        var store = Store(storeId);
        lock (store)
        {
            if (!store.TryGetValue(memoryId, out var current))
                throw new KeyNotFoundException(memoryId);
            if (expectedSha256 is not null && expectedSha256 != current.Sha256)
                throw new PreconditionFailedException(memoryId);
            var file = current with { Content = content, Sha256 = Sha256(content) };
            store[memoryId] = file;
            return Task.FromResult(file);
        }
    }

    public virtual Task DeleteAsync(string storeId, string memoryId, CancellationToken ct = default)
    {
        Store(storeId).TryRemove(memoryId, out _);
        return Task.CompletedTask;
    }

    /// <summary>Changes a file as if another writer did it (for tests).</summary>
    public void ExternalWrite(string storeId, string memoryId, string content)
    {
        var store = Store(storeId);
        store[memoryId] = store[memoryId] with { Content = content, Sha256 = Sha256(content) };
    }

    public void EnsureStore(string storeId) => _stores.TryAdd(storeId, new());

    private ConcurrentDictionary<string, StoredFile> Store(string storeId) =>
        _stores.TryGetValue(storeId, out var s) ? s : throw new KeyNotFoundException($"Memory store '{storeId}' not found.");

    public static string Sha256(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
}
