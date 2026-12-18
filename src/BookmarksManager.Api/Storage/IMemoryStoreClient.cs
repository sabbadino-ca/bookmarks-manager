namespace BookmarksManager.Api.Storage;

/// <summary>One file (memory) in a memory store.</summary>
public sealed record StoredFile(string Id, string Path, string Content, string Sha256);

/// <summary>The file changed after we read it (content_sha256 precondition failed).</summary>
public sealed class PreconditionFailedException(string memoryId)
    : Exception($"Memory '{memoryId}' was changed by another writer.")
{
    public string MemoryId { get; } = memoryId;
}

/// <summary>
/// Access to the memory stores that keep the user data.
/// Production: Claude Managed Agents memory stores. Development/tests: local folder or in-memory.
/// </summary>
public interface IMemoryStoreClient
{
    Task<string> CreateStoreAsync(string name, string description, CancellationToken ct = default);

    Task<IReadOnlyList<StoredFile>> ListAllAsync(string storeId, CancellationToken ct = default);

    Task<StoredFile> GetAsync(string storeId, string memoryId, CancellationToken ct = default);

    Task<StoredFile> CreateAsync(string storeId, string path, string content, CancellationToken ct = default);

    /// <exception cref="PreconditionFailedException">The current content does not have <paramref name="expectedSha256"/>.</exception>
    Task<StoredFile> UpdateAsync(string storeId, string memoryId, string content, string? expectedSha256, CancellationToken ct = default);

    Task DeleteAsync(string storeId, string memoryId, CancellationToken ct = default);
}
