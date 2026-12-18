using System.Text.Json;
using System.Text.Json.Serialization;

namespace BookmarksManager.Api.Domain;

/// <summary>A folder of the bookmark tree. Stored at <c>/folders/{id}.json</c>.</summary>
public sealed record FolderDoc
{
    public required string Id { get; init; }
    public string? ParentId { get; init; }
    public required string Title { get; init; }
    public double Order { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A bookmark. Stored at <c>/bookmarks/{id}.json</c>. <see cref="ParentId"/> is always a folder id.</summary>
public sealed record BookmarkDoc
{
    public required string Id { get; init; }
    public required string ParentId { get; init; }
    public required string Title { get; init; }
    public required string Url { get; init; }
    public double Order { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

public static class RecapStatus
{
    public const string Pending = "pending";
    public const string Done = "done";
    public const string Failed = "failed";
}

public static class RecapSource
{
    public const string Page = "page";
    public const string WebFetch = "web_fetch";
    public const string Title = "title";
}

/// <summary>The AI recap of one bookmark. Stored at <c>/recaps/{bookmarkId}.json</c>.</summary>
public sealed record RecapDoc
{
    public required string BookmarkId { get; init; }
    public required string Status { get; init; }
    public string? Summary { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? Language { get; init; }
    public string? Source { get; init; }
    public bool Truncated { get; init; }
    public string? Error { get; init; }

    /// <summary>The step that failed: <c>page</c>, <c>claude</c> or <c>other</c>.</summary>
    public string? FailedStep { get; init; }

    /// <summary>Full exception of a failed recap (<c>Exception.ToString()</c>: type, message, stack trace, inner exceptions).</summary>
    public string? ErrorDetails { get; init; }

    public string? Model { get; init; }
    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>Paths of the files in a user's memory store.</summary>
public static class StorePaths
{
    public const string Readme = "/README.md";
    public const string FoldersPrefix = "/folders/";
    public const string BookmarksPrefix = "/bookmarks/";
    public const string RecapsPrefix = "/recaps/";

    public static string Folder(string id) => $"{FoldersPrefix}{id}.json";
    public static string Bookmark(string id) => $"{BookmarksPrefix}{id}.json";
    public static string Recap(string bookmarkId) => $"{RecapsPrefix}{bookmarkId}.json";

    /// <summary>Gets the id from a path such as <c>/folders/abc.json</c>.</summary>
    public static bool TryGetId(string path, string prefix, out string id)
    {
        id = "";
        if (!path.StartsWith(prefix, StringComparison.Ordinal) || !path.EndsWith(".json", StringComparison.Ordinal))
            return false;
        id = path[prefix.Length..^".json".Length];
        return id.Length > 0 && !id.Contains('/');
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
