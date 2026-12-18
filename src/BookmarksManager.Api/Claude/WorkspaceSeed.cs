namespace BookmarksManager.Api.Claude;

/// <summary>
/// Copies <c>&lt;Claude:SeedPath&gt;/.claude</c> into <c>&lt;Claude:WorkspacePath&gt;/.claude</c> ONCE, when the app starts.
/// Used in the container: the image has the agent files in <c>/app/workspace-seed/.claude</c>, but the workspace is on the
/// persistent <c>/home</c> disk, which hides the files that the image puts under <c>/home</c>. The old <c>.claude</c> folder
/// is replaced, so a new image brings the new agents. Nothing is copied before the runs.
/// </summary>
public static class WorkspaceSeed
{
    public static void Apply(ClaudeOptions options, ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(options.SeedPath)) return;
        var source = Path.Combine(options.SeedPath, ".claude");
        if (!Directory.Exists(source))
            throw new InvalidOperationException($"Claude:SeedPath is set, but '{source}' does not exist.");

        var target = Path.Combine(options.WorkspacePath, ".claude");
        if (Directory.Exists(target)) Directory.Delete(target, recursive: true);
        var count = 0;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
            count++;
        }
        logger.LogInformation("Claude workspace {Workspace}: {Count} files copied from {Source}.", options.WorkspacePath, count, source);
    }
}
