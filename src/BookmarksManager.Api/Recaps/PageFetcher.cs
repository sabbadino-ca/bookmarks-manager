using System.Net;
using System.Text;

namespace BookmarksManager.Api.Recaps;

/// <summary>Main text of a web page, ready for the recap.</summary>
public sealed record PageContent(string Url, string? Title, string? Description, string Text, bool Truncated);

public interface IPageFetcher
{
    /// <summary>Returns the page content, or null when the page cannot be read (HTTP error, login wall, too little text).</summary>
    Task<PageContent?> FetchAsync(string url, CancellationToken ct = default);
}

/// <summary>Downloads a page and extracts the main text with SmartReader (port of Mozilla Readability).</summary>
public sealed class PageFetcher(HttpClient http, ILogger<PageFetcher> logger) : IPageFetcher
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxTextChars = 100_000;
    public const int MinTextChars = 200;

    public async Task<PageContent?> FetchAsync(string url, CancellationToken ct = default)
    {
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogInformation("Page {Url}: HTTP {Status}.", url, (int)response.StatusCode);
                return null;
            }
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "text/html";
            if (!mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) && !mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("Page {Url}: content type {Type} is not supported.", url, mediaType);
                return null;
            }

            var html = await ReadLimitedAsync(response, ct);
            var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? url;
            return Extract(finalUrl, html, mediaType);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            if (ct.IsCancellationRequested) throw;
            logger.LogInformation("Page {Url}: download failed ({Error}).", url, ex.Message);
            return null;
        }
    }

    /// <summary>Extracts title, description and main text. Returns null if the text is too short to make a recap.</summary>
    public static PageContent? Extract(string url, string html, string mediaType = "text/html")
    {
        string? title = null, description = null, text;
        if (mediaType.Contains("html", StringComparison.OrdinalIgnoreCase))
        {
            var article = new SmartReader.Reader(url, html).GetArticle();
            title = NullIfEmpty(article.Title);
            description = NullIfEmpty(article.Excerpt);
            text = article.IsReadable ? article.TextContent : "";
        }
        else
        {
            text = html;
        }

        text = Normalize(text ?? "");
        if (text.Length < MinTextChars) return null;
        var truncated = text.Length > MaxTextChars;
        if (truncated) text = text[..MaxTextChars];
        return new PageContent(url, title, description, text, truncated);
    }

    private static async Task<string> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[MaxBytes];
        var total = 0;
        int read;
        while (total < MaxBytes && (read = await stream.ReadAsync(buffer.AsMemory(total, MaxBytes - total), ct)) > 0)
            total += read;
        var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
        Encoding encoding;
        try { encoding = charset is null ? Encoding.UTF8 : Encoding.GetEncoding(charset); }
        catch (ArgumentException) { encoding = Encoding.UTF8; }
        return encoding.GetString(buffer, 0, total);
    }

    private static string Normalize(string text)
    {
        var sb = new StringBuilder(text.Length);
        var blankLines = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = string.Join(' ', raw.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Length == 0)
            {
                if (++blankLines > 1) continue;
            }
            else blankLines = 0;
            sb.Append(line).Append('\n');
        }
        return WebUtility.HtmlDecode(sb.ToString().Trim());
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
