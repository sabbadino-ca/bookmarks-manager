using BookmarksManager.Api.Auth;
using BookmarksManager.Api.Domain;

namespace BookmarksManager.Api.Cli;

/// <summary>Admin commands: <c>add-user &lt;id&gt;</c> and <c>export --all &lt;dir&gt;</c>.</summary>
public static class Commands
{
    public static readonly string[] Names = ["add-user", "export"];

    public static async Task<int> RunAsync(string[] commandArgs, IServiceProvider services)
    {
        try
        {
            return commandArgs[0] switch
            {
                "add-user" => await AddUserAsync(commandArgs, services),
                "export" => await ExportAsync(commandArgs, services),
                _ => Usage(),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> AddUserAsync(string[] args, IServiceProvider services)
    {
        if (args.Length < 2 || !System.Text.RegularExpressions.Regex.IsMatch(args[1], "^[a-z0-9][a-z0-9-]{1,40}$"))
        {
            Console.Error.WriteLine("Usage: add-user <id>   (id: lower-case letters, digits and '-', 2-41 characters)");
            return 2;
        }
        var userId = args[1];
        var directory = services.GetRequiredService<UserDirectory>();
        if (directory.All.Any(u => u.Id == userId))
        {
            Console.Error.WriteLine($"User '{userId}' already exists in the configuration.");
            return 2;
        }

        var storeId = await services.GetRequiredService<BookmarkService>().InitializeStoreAsync(userId);
        var key = UserDirectory.NewKey();
        var hash = UserDirectory.HashKey(key);
        var index = directory.All.Count;

        Console.WriteLine($"""

            User '{userId}' created. Memory store: {storeId}

            API KEY (shown only now - keep it in a password manager):
                {key}

            Add these settings (Azure App Service > Environment variables):
                Users__{index}__Id={userId}
                Users__{index}__KeyHash={hash}
                Users__{index}__MemoryStoreId={storeId}

            Or in appsettings / user secrets, in the "Users" array:
                {"{"} "Id": "{userId}", "KeyHash": "{hash}", "MemoryStoreId": "{storeId}" {"}"}

            """);
        return 0;
    }

    private static async Task<int> ExportAsync(string[] args, IServiceProvider services)
    {
        if (args.Length < 3 || args[1] != "--all")
        {
            Console.Error.WriteLine("Usage: export --all <directory>");
            return 2;
        }
        var dir = args[2];
        Directory.CreateDirectory(dir);
        var bookmarks = services.GetRequiredService<BookmarkService>();
        foreach (var user in services.GetRequiredService<UserDirectory>().All)
        {
            var export = await bookmarks.ExportAsync(user);
            var file = Path.Combine(dir, $"{user.Id}.json");
            await File.WriteAllTextAsync(file, Json.Serialize(export));
            Console.WriteLine($"{user.Id}: {export.Folders.Count} folders, {export.Bookmarks.Count} bookmarks -> {file}");
        }
        return 0;
    }

    private static int Usage()
    {
        Console.Error.WriteLine("Commands: add-user <id> | export --all <directory>");
        return 2;
    }
}
