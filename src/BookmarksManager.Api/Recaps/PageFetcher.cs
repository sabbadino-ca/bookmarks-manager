using System.Net;
using System.Text;

namespace BookmarksManager.Api.Recaps;

/// <summary>Main text of a web page, ready for the recap.</summary>
public sealed record PageContent(string Url, string? Title, string? Description, string Text, bool Truncated);

/// <summary>The page could not be read. <see cref="Details"/> has the URL, HTTP status, content type, sizes and the reason.</summary>
public sealed class PageReadException(string message, string details, Exception? inner = null) : Exception(message, inner), IDetailedError
{
    public string FailedStep => "page";
    public string Details { get; } = details;
}

public interface IPageFetcher
{
    /// <exception cref="PageReadException">The page cannot be read (HTTP error, login wall, too little text, internal address, …).</exception>
    Task<PageContent> FetchAsync(string url, CancellationToken ct = default);
}

/// <summary>Downloads a page and extracts the main text with SmartReader (port of Mozilla Readability).</summary>
public sealed class PageFetcher(HttpClient http, ILogger<PageFetcher> logger) : IPageFetcher
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxTextChars = 100_000;
    public const int MinTextChars = 200;

    public async Task<PageContent> FetchAsync(string url, CancellationToken ct = default)
    {
        var details = new StringBuilder();
        details.AppendLine("Page download");
        details.AppendLine($"URL: {url}");
        details.AppendLine($"Timeout: {http.Timeout.TotalSeconds:0} s, max size: {MaxBytes / 1024} KB, min text: {MinTextChars} characters");

        PageReadException Fail(string reason, Exception? inner = null)
        {
            details.AppendLine($"Reason: {reason}");
            logger.LogInformation("Page {Url}: {Reason}", url, reason);
            return new PageReadException($"Page read failed: {reason}", details.ToString(), inner);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            var root = ex.InnerException is BlockedAddressException blocked ? blocked.Message : ex.Message;
            throw Fail(root, ex);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw Fail($"no answer in {http.Timeout.TotalSeconds:0} s", ex);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException)
        {
            throw Fail(ex.Message, ex);
        }

        using (response)
        {
            var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? url;
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "text/html";
            details.AppendLine($"Final URL: {finalUrl}");
            details.AppendLine($"HTTP status: {(int)response.StatusCode} {response.ReasonPhrase}");
            details.AppendLine($"Content type: {response.Content.Headers.ContentType?.ToString() ?? "(none)"}");
            if (!response.IsSuccessStatusCode)
                throw Fail($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");
            if (!mediaType.Contains("html", StringComparison.OrdinalIgnoreCase) && !mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                throw Fail($"content type '{mediaType}' is not supported (only HTML and text)");

            string html;
            int bytes;
            try
            {
                (html, bytes) = await ReadLimitedAsync(response, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
            {
                throw Fail($"download stopped: {ex.Message}", ex);
            }
            details.AppendLine($"Size: {bytes} bytes{(bytes >= MaxBytes ? " (cut at the max size)" : "")}");

            var page = Extract(finalUrl, html, mediaType, out var textLength);
            details.AppendLine($"Extracted text: {textLength} characters");
            if (page is null)
                throw Fail($"the page has too little text ({textLength} characters, minimum {MinTextChars}): login page, JavaScript-only page, or empty page");
            return page;
        }
    }

    /// <summary>Extracts title, description and main text. Returns null if the text is too short to make a recap.</summary>
    public static PageContent? Extract(string url, string html, string mediaType = "text/html") => Extract(url, html, mediaType, out _);

    /// <summary>Same as <see cref="Extract(string,string,string)"/>; <paramref name="textLength"/> is the length of the extracted text.</summary>
    public static PageContent? Extract(string url, string html, string mediaType, out int textLength)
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
        textLength = text.Length;
        if (text.Length < MinTextChars) return null;
        var truncated = text.Length > MaxTextChars;
        if (truncated) text = text[..MaxTextChars];
        return new PageContent(url, title, description, text, truncated);
    }

    private static async Task<(string Text, int Bytes)> ReadLimitedAsync(HttpResponseMessage response, CancellationToken ct)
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
        return (encoding.GetString(buffer, 0, total), total);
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
