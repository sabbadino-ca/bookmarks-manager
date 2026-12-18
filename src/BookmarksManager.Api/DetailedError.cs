namespace BookmarksManager.Api;

/// <summary>An error that keeps all the data needed to understand it (saved in a failed recap, shown in the UI).</summary>
public interface IDetailedError
{
    /// <summary>The step that failed: <c>page</c> (download or text extraction) or <c>claude</c> (CLI run).</summary>
    string FailedStep { get; }

    /// <summary>All the data of the failure, as text (URL, HTTP status, CLI arguments, exit code, stderr, …).</summary>
    string Details { get; }
}
