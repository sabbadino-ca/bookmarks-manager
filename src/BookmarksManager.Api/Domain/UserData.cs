namespace BookmarksManager.Api.Domain;

/// <summary>Reference to the memory that keeps one file.</summary>
public sealed record FileRef(string MemoryId, string Sha256);

/// <summary>In-memory copy of all data of one user (the cache of the memory store).</summary>
public sealed class UserData
{
    public const string InboxId = "inbox";

    public Dictionary<string, FolderDoc> Folders { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, BookmarkDoc> Bookmarks { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, RecapDoc> Recaps { get; } = new(StringComparer.Ordinal);

    /// <summary>Store path -> memory reference.</summary>
    public Dictionary<string, FileRef> Files { get; } = new(StringComparer.Ordinal);

    public bool IsFolder(string id) => Folders.ContainsKey(id);

    public IEnumerable<FolderDoc> ChildFolders(string? parentId) =>
        Folders.Values.Where(f => f.ParentId == parentId);

    public IEnumerable<BookmarkDoc> ChildBookmarks(string parentId) =>
        Bookmarks.Values.Where(b => b.ParentId == parentId);

    /// <summary>Sibling order values in one parent (folders and bookmarks share one order), without <paramref name="exceptId"/>.</summary>
    public List<(string Id, double Order)> Siblings(string? parentId, string? exceptId = null)
    {
        var list = ChildFolders(parentId).Select(f => (f.Id, f.Order)).ToList();
        if (parentId is not null) list.AddRange(ChildBookmarks(parentId).Select(b => (b.Id, b.Order)));
        return list.Where(s => s.Id != exceptId).OrderBy(s => s.Order).ThenBy(s => s.Id, StringComparer.Ordinal).ToList();
    }

    /// <summary>Order value at the end of a parent.</summary>
    public double NextOrder(string? parentId, string? exceptId = null)
    {
        var siblings = Siblings(parentId, exceptId);
        return siblings.Count == 0 ? 1 : Math.Floor(siblings[^1].Order) + 1;
    }

    /// <summary>Order value just before <paramref name="beforeId"/> (fractional: only the moved item changes).</summary>
    public double OrderBefore(string? parentId, string beforeId, string movingId)
    {
        var siblings = Siblings(parentId, movingId);
        var index = siblings.FindIndex(s => s.Id == beforeId);
        if (index < 0) throw new DomainException(400, $"'{beforeId}' is not in the target folder.");
        var next = siblings[index].Order;
        var previous = index > 0 ? siblings[index - 1].Order : next - 1;
        return (previous + next) / 2;
    }

    /// <summary>True if <paramref name="folderId"/> is <paramref name="ancestorId"/> or is inside it.</summary>
    public bool IsSelfOrDescendant(string? folderId, string ancestorId)
    {
        var guard = 0;
        while (folderId is not null && guard++ < 10_000)
        {
            if (folderId == ancestorId) return true;
            folderId = Folders.TryGetValue(folderId, out var f) ? f.ParentId : null;
        }
        return false;
    }

    /// <summary>The folder and all its sub-folders. A null folder means the full tree.</summary>
    public HashSet<string> SubtreeFolderIds(string? folderId)
    {
        if (folderId is null) return Folders.Keys.ToHashSet(StringComparer.Ordinal);
        if (!Folders.ContainsKey(folderId)) throw new DomainException(404, $"Folder '{folderId}' not found.");
        return Folders.Keys.Where(id => IsSelfOrDescendant(id, folderId)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Folder path such as "Inbox / Dev / C#".</summary>
    public string FolderPath(string? folderId)
    {
        var parts = new List<string>();
        var guard = 0;
        while (folderId is not null && Folders.TryGetValue(folderId, out var f) && guard++ < 10_000)
        {
            parts.Add(f.Title);
            folderId = f.ParentId;
        }
        parts.Reverse();
        return parts.Count == 0 ? "/" : string.Join(" / ", parts);
    }

    /// <summary>Folders in delete order: the deepest first.</summary>
    public List<string> FoldersDeepestFirst(string folderId)
    {
        var result = new List<string>();
        void Visit(string id)
        {
            foreach (var child in ChildFolders(id).Select(c => c.Id).ToList()) Visit(child);
            result.Add(id);
        }
        Visit(folderId);
        return result;
    }

    public BookmarkDoc? FindByUrl(string url)
    {
        var key = UrlKey(url);
        return Bookmarks.Values.FirstOrDefault(b => UrlKey(b.Url) == key);
    }

    /// <summary>Normalized URL for duplicate checks: no fragment, no trailing slash, lower-case scheme and host.</summary>
    public static string UrlKey(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) return url.Trim();
        var path = uri.AbsolutePath.TrimEnd('/');
        return $"{uri.Scheme.ToLowerInvariant()}://{uri.IdnHost.ToLowerInvariant()}{(uri.IsDefaultPort ? "" : ":" + uri.Port)}{path}{uri.Query}";
    }
}

/// <summary>A rule of the domain was broken. <see cref="StatusCode"/> is the HTTP status to return.</summary>
public sealed class DomainException(int statusCode, string message) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
}
