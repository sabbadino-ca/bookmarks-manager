using System.Text;

namespace BookmarksManager.Api.Storage;

/// <summary>
/// The store of the app: one sub-folder per user under <see cref="RootPath"/> (production: <c>/home/bookmarks/data</c>, the
/// persistent App Service disk). Same paths as the v1 memory stores. Atomic writes (temp file + rename) and a SHA-256
/// check before each update. The search agent reads the user's folder in place (it is the working directory of the run).
/// </summary>
public sealed class LocalFolderStoreClient(string rootPath) : IMemoryStoreClient
{
    /// <summary>UTF-8 without a byte order mark: all tools read the files (for example a JSON parser that refuses a BOM).
    /// The reads still accept old files with a BOM (<see cref="Encoding.UTF8"/> removes it).</summary>
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly SemaphoreSlim _lock = new(1, 1);

    public string RootPath { get; } = Path.GetFullPath(rootPath);

    /// <summary>Full path of the folder of a store.</summary>
    public string StoreDirectory(string storeId) => StoreDir(storeId);

    /// <summary>Creates the folder of a store with a given id (used by the import of a v1 export). Returns true if it is new or empty.</summary>
    public bool EnsureStore(string storeId)
    {
        var dir = StoreDir(storeId);
        Directory.CreateDirectory(dir);
        return !Directory.EnumerateFileSystemEntries(dir).Any();
    }

    public Task<string> CreateStoreAsync(string name, string description, CancellationToken ct = default)
    {
        var id = "local_" + Guid.NewGuid().ToString("N")[..12];
        Directory.CreateDirectory(Path.Combine(RootPath, id));
        return Task.FromResult(id);
    }

    public async Task<IReadOnlyList<StoredFile>> ListAllAsync(string storeId, CancellationToken ct = default)
    {
        var dir = StoreDir(storeId);
        if (!Directory.Exists(dir)) throw new KeyNotFoundException($"Store '{storeId}' not found.");
        var result = new List<StoredFile>();
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".tmp", StringComparison.Ordinal)) continue;
            var path = "/" + Path.GetRelativePath(dir, file).Replace('\\', '/');
            var content = await File.ReadAllTextAsync(file, Encoding.UTF8, ct);
            result.Add(new StoredFile(path, path, content, InMemoryStoreClient.Sha256(content)));
        }
        return result.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    public async Task<StoredFile> GetAsync(string storeId, string memoryId, CancellationToken ct = default)
    {
        var file = FilePath(storeId, memoryId);
        if (!File.Exists(file)) throw new KeyNotFoundException(memoryId);
        var content = await File.ReadAllTextAsync(file, Encoding.UTF8, ct);
        return new StoredFile(memoryId, memoryId, content, InMemoryStoreClient.Sha256(content));
    }

    public async Task<StoredFile> CreateAsync(string storeId, string path, string content, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var file = FilePath(storeId, path);
            if (File.Exists(file)) throw new InvalidOperationException($"Path '{path}' already exists.");
            await WriteAtomicAsync(file, content, ct);
            return new StoredFile(path, path, content, InMemoryStoreClient.Sha256(content));
        }
        finally { _lock.Release(); }
    }

    public async Task<StoredFile> UpdateAsync(string storeId, string memoryId, string content, string? expectedSha256, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var file = FilePath(storeId, memoryId);
            if (!File.Exists(file)) throw new KeyNotFoundException(memoryId);
            if (expectedSha256 is not null)
            {
                var current = await File.ReadAllTextAsync(file, Encoding.UTF8, ct);
                if (InMemoryStoreClient.Sha256(current) != expectedSha256) throw new PreconditionFailedException(memoryId);
            }
            await WriteAtomicAsync(file, content, ct);
            return new StoredFile(memoryId, memoryId, content, InMemoryStoreClient.Sha256(content));
        }
        finally { _lock.Release(); }
    }

    public Task DeleteAsync(string storeId, string memoryId, CancellationToken ct = default)
    {
        var file = FilePath(storeId, memoryId);
        if (File.Exists(file)) File.Delete(file);
        return Task.CompletedTask;
    }

    private string StoreDir(string storeId)
    {
        if (storeId.Contains('/') || storeId.Contains('\\') || storeId.Contains(".."))
            throw new ArgumentException("Invalid store id.", nameof(storeId));
        return Path.Combine(RootPath, storeId);
    }

    private string FilePath(string storeId, string path)
    {
        if (!path.StartsWith('/') || path.Contains("..") || path.Contains('\\'))
            throw new ArgumentException($"Invalid path '{path}'.", nameof(path));
        return Path.Combine(StoreDir(storeId), path.TrimStart('/'));
    }

    private static async Task WriteAtomicAsync(string file, string content, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        await File.WriteAllTextAsync(tmp, content, Utf8NoBom, ct);
        File.Move(tmp, file, overwrite: true);
    }
}
