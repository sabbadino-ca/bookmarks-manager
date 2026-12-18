using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Api.Auth;

/// <summary>Finds the user of an API key. Keys are kept only as SHA-256 hashes.</summary>
public sealed class UserDirectory(IOptionsMonitor<List<UserEntry>> users)
{
    public IReadOnlyList<UserEntry> All => users.CurrentValue;

    public UserEntry? FindByKey(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return null;
        var hash = Encoding.ASCII.GetBytes(HashKey(apiKey.Trim()));
        UserEntry? found = null;
        foreach (var user in users.CurrentValue)
        {
            // Constant-time compare for every user, so the time does not show which hash is near.
            if (CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(user.KeyHash.Trim().ToLowerInvariant())))
                found = user;
        }
        return found;
    }

    public static string HashKey(string apiKey) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(apiKey)));

    public static string NewKey() => "bm_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

/// <summary>Requires the header <c>X-Api-Key</c> on every <c>/api</c> call and keeps the user in <see cref="HttpContext.Items"/>.</summary>
public sealed class ApiKeyMiddleware(RequestDelegate next, UserDirectory directory)
{
    public const string HeaderName = "X-Api-Key";
    private const string ItemKey = "bm.user";

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            var user = directory.FindByKey(context.Request.Headers[HeaderName]);
            if (user is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { title = "Missing or invalid API key." });
                return;
            }
            context.Items[ItemKey] = user;
        }
        await next(context);
    }

    public static UserEntry CurrentUser(HttpContext context) =>
        context.Items[ItemKey] as UserEntry ?? throw new InvalidOperationException("No authenticated user.");
}
