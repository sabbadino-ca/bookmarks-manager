using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Api.Claude;

/// <summary>One headless Claude Code run: <c>claude -p --agent &lt;Agent&gt;</c>, prompt on stdin.</summary>
public sealed record ClaudeCliRequest
{
    /// <summary>The <c>name</c> in the frontmatter of an agent file in <c>&lt;workspace&gt;/.claude/agents/</c>.</summary>
    public required string Agent { get; init; }

    /// <summary>The user message. It goes through stdin, never as an argument (it can be 100k characters).</summary>
    public required string Prompt { get; init; }

    /// <summary>The tools that the agent file gives. If the session has other tools, the run is stopped.</summary>
    public required IReadOnlyList<string> ExpectedTools { get; init; }

    /// <summary>
    /// The working directory of the run: the workspace (null) or a folder inside it. The CLI finds the agents in
    /// <c>.claude/agents</c> of a parent folder. In <c>dontAsk</c> mode the tools cannot read outside this folder.
    /// </summary>
    public string? WorkingDirectory { get; init; }

    /// <summary>More arguments, for example <c>--effort low</c> or <c>--json-schema …</c>.</summary>
    public IReadOnlyList<string> ExtraArguments { get; init; } = [];

    public required TimeSpan Timeout { get; init; }

    /// <summary>Write each event of the run (tool calls, messages) to the log.</summary>
    public bool LogEvents { get; init; }
}

/// <summary>The result of a successful run.</summary>
public sealed record ClaudeCliResult(string? SessionId, string? Model, string? ResultText, JsonElement? StructuredOutput, TimeSpan Duration);

public enum ClaudeCliErrorKind
{
    Failed,

    /// <summary>Not logged in, or the token is expired or not valid (HTTP 401/403).</summary>
    AuthenticationFailed,

    /// <summary>Rate limit or subscription usage limit (HTTP 429). Try again later.</summary>
    RateLimited,

    Timeout,
    AgentNotFound,
    UnexpectedTools,
}

/// <summary>A Claude Code run failed. <see cref="Details"/> has all the data of the run.</summary>
public sealed class ClaudeCliException(ClaudeCliErrorKind kind, string message, string details, Exception? inner = null)
    : Exception(message, inner), IDetailedError
{
    public ClaudeCliErrorKind Kind { get; } = kind;
    public string FailedStep => "claude";
    public string Details { get; } = details;
}

public interface IClaudeCli
{
    /// <exception cref="ClaudeCliException">The run failed (see <see cref="ClaudeCliException.Kind"/>).</exception>
    Task<ClaudeCliResult> RunAsync(ClaudeCliRequest request, CancellationToken ct = default);
}

/// <summary>
/// Starts the Claude Code CLI in headless mode. Authentication: the long-lived OAuth token
/// (<c>CLAUDE_CODE_OAUTH_TOKEN</c>, from <c>claude setup-token</c>), never an API key.
/// </summary>
public sealed class ClaudeCli(IOptions<ClaudeOptions> options, ILogger<ClaudeCli> logger) : IClaudeCli
{
    public const string TokenVariable = "CLAUDE_CODE_OAUTH_TOKEN";

    /// <summary>
    /// The internal tool that <c>--json-schema</c> adds: the agent gives its final JSON with it, and the result event
    /// has it in <c>structured_output</c>. An agent file with a <c>tools</c> list must contain it, or there is no structured output.
    /// </summary>
    public const string StructuredOutputTool = "StructuredOutput";
    private const int MaxTailChars = 16_000;

    /// <summary>
    /// Environment variables given to the child process. Everything else is removed: the child does not get the
    /// app settings (<c>Users__*</c>, …), and never <c>ANTHROPIC_API_KEY</c> / <c>ANTHROPIC_AUTH_TOKEN</c>
    /// (they would be used in place of the OAuth token).
    /// </summary>
    private static readonly string[] PassedVariables =
    [
        "PATH", "USER", "LOGNAME", "LANG", "LC_ALL", "TMPDIR", "TEMP", "TMP", "XDG_CONFIG_HOME",
        "HTTPS_PROXY", "HTTP_PROXY", "NO_PROXY", "https_proxy", "http_proxy", "no_proxy", "NODE_EXTRA_CA_CERTS", "SSL_CERT_FILE",
        // Windows (local development).
        "SystemRoot", "SystemDrive", "ComSpec", "PATHEXT", "windir", "APPDATA", "LOCALAPPDATA", "USERPROFILE", "HOMEDRIVE", "HOMEPATH",
        "ProgramData", "ProgramFiles", "ProgramFiles(x86)",
    ];

    private readonly SemaphoreSlim _gate = new(Math.Max(1, options.Value.MaxConcurrentRuns));

    public async Task<ClaudeCliResult> RunAsync(ClaudeCliRequest request, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await RunCoreAsync(request, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The arguments of a run, in order. The prompt is not in them (it goes through stdin).</summary>
    public static IReadOnlyList<string> BuildArguments(ClaudeCliRequest request) =>
    [
        "-p",
        "--agent", request.Agent,
        "--permission-mode", "dontAsk",   // The agent file cannot set it (its permissionMode does not apply to the main session).
        "--strict-mcp-config",            // No MCP servers from the host.
        "--no-session-persistence",
        "--output-format", "stream-json", // Events line by line: the init event gives the tools, the last event the result.
        "--verbose",
        .. request.ExtraArguments,
    ];

    private async Task<ClaudeCliResult> RunCoreAsync(ClaudeCliRequest request, CancellationToken ct)
    {
        var o = options.Value;
        var token = string.IsNullOrWhiteSpace(o.OAuthToken) ? Environment.GetEnvironmentVariable(TokenVariable) : o.OAuthToken;
        var arguments = BuildArguments(request);
        var workingDirectory = request.WorkingDirectory ?? o.WorkspacePath;
        var run = new RunInfo(request, o.CliPath, arguments, token, o.WorkspacePath, workingDirectory);

        var psi = new ProcessStartInfo(o.CliPath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            // The workspace (the folder with .claude/) or a folder inside it: the CLI finds the agents in a parent folder.
            WorkingDirectory = workingDirectory,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in arguments) psi.ArgumentList.Add(a);
        SetEnvironment(psi, o.CliHome, token);

        var agents = Path.Combine(o.WorkspacePath, ".claude", "agents");
        if (!Directory.Exists(agents) || Directory.GetFiles(agents, "*.md", SearchOption.AllDirectories).Length == 0)
            throw new ClaudeCliException(ClaudeCliErrorKind.AgentNotFound,
                $"No agent files in '{agents}'. Claude:WorkspacePath must be the folder that contains .claude/agents/.", run.Describe());
        if (!IsInside(workingDirectory, o.WorkspacePath))
            throw new ClaudeCliException(ClaudeCliErrorKind.Failed,
                $"The working directory '{workingDirectory}' is not inside the Claude workspace '{o.WorkspacePath}'.", run.Describe());
        if (!Directory.Exists(workingDirectory))
            throw new ClaudeCliException(ClaudeCliErrorKind.Failed, $"The working directory '{workingDirectory}' does not exist.", run.Describe());
        return await StartAndWaitAsync(psi, request, run, ct);
    }

    private async Task<ClaudeCliResult> StartAndWaitAsync(ProcessStartInfo psi, ClaudeCliRequest request, RunInfo run, CancellationToken ct)
    {
        var o = options.Value;
        using var process = new Process { StartInfo = psi };
        var watch = Stopwatch.StartNew();
        try
        {
            process.Start();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            throw new ClaudeCliException(ClaudeCliErrorKind.Failed,
                $"Cannot start the Claude Code CLI '{o.CliPath}': {ex.Message}. Install Claude Code or set Claude:CliPath.",
                run.Describe(), ex);
        }

        using var timeout = new CancellationTokenSource(request.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeout.Token);

        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        var stdoutTask = ReadEventsAsync(process, request, run);
        try
        {
            await process.StandardInput.WriteAsync(request.Prompt.AsMemory(), linked.Token);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The process ended before it read stdin (for example: agent not found). The exit code tells why.
        }

        try
        {
            await process.WaitForExitAsync(linked.Token);
        }
        catch (OperationCanceledException)
        {
            Kill(process);
            await Task.WhenAll(stdoutTask, stderrTask).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            if (ct.IsCancellationRequested) throw;
            run.Duration = watch.Elapsed;
            run.Stderr = stderrTask.IsCompletedSuccessfully ? stderrTask.Result : "";
            throw new ClaudeCliException(ClaudeCliErrorKind.Timeout,
                $"The Claude Code run took more than {request.Timeout.TotalSeconds:0} s and was stopped.", run.Describe());
        }

        await stdoutTask;
        run.Stderr = await stderrTask;
        run.ExitCode = process.ExitCode;
        run.Duration = watch.Elapsed;
        return Evaluate(run);
    }

    /// <summary>Reads the stream-json events. Stops the process at once if the session has unexpected tools.</summary>
    private async Task ReadEventsAsync(Process process, ClaudeCliRequest request, RunInfo run)
    {
        string? line;
        while ((line = await process.StandardOutput.ReadLineAsync()) is not null)
        {
            run.AppendStdout(line);
            if (line.Length == 0 || line[0] != '{') continue;
            JsonElement evt;
            try
            {
                using var doc = JsonDocument.Parse(line);
                evt = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }

            var type = evt.TryGetProperty("type", out var t) ? t.GetString() : null;
            var subtype = evt.TryGetProperty("subtype", out var st) ? st.GetString() : null;
            if (type == "system" && subtype == "init")
            {
                run.Init = evt;
                var tools = evt.TryGetProperty("tools", out var tl) && tl.ValueKind == JsonValueKind.Array
                    ? tl.EnumerateArray().Select(x => x.GetString() ?? "").ToList()
                    : [];
                if (!tools.ToHashSet(StringComparer.Ordinal).SetEquals(request.ExpectedTools))
                {
                    run.UnexpectedTools = tools;
                    Kill(process);
                    return;
                }
            }
            else if (type == "result")
            {
                run.Result = evt;
            }
            if (request.LogEvents)
                logger.LogInformation("Claude {Agent} event: {Event}", request.Agent, Shorten(line, 4000));
        }
    }

    private ClaudeCliResult Evaluate(RunInfo run)
    {
        if (run.UnexpectedTools is { } tools)
            throw new ClaudeCliException(ClaudeCliErrorKind.UnexpectedTools,
                $"The session of agent '{run.Request.Agent}' had the tools [{string.Join(", ", tools)}], " +
                $"not the expected [{string.Join(", ", run.Request.ExpectedTools)}]. The run was stopped. Check the agent file.",
                run.Describe());

        if (run.Result is not { } result)
        {
            if (run.Stderr.Contains("--agent", StringComparison.Ordinal) && run.Stderr.Contains("not found", StringComparison.OrdinalIgnoreCase))
                throw new ClaudeCliException(ClaudeCliErrorKind.AgentNotFound,
                    $"The Claude Code agent '{run.Request.Agent}' was not found: no file in '{Path.Combine(options.Value.WorkspacePath, ".claude", "agents")}' has 'name: {run.Request.Agent}' in its frontmatter.",
                    run.Describe());
            throw new ClaudeCliException(ClaudeCliErrorKind.Failed,
                $"The Claude Code CLI ended without a result (exit code {run.ExitCode}).", run.Describe());
        }

        var isError = result.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
        var subtype = GetString(result, "subtype");
        var text = GetString(result, "result");
        if (isError || subtype != "success")
        {
            var status = result.TryGetProperty("api_error_status", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : 0;
            var lower = (text ?? "").ToLowerInvariant();
            var kind = status is 401 or 403 || lower.Contains("not logged in") || lower.Contains("/login") || lower.Contains("oauth")
                ? ClaudeCliErrorKind.AuthenticationFailed
                : status == 429 || lower.Contains("rate limit") || lower.Contains("usage limit")
                    ? ClaudeCliErrorKind.RateLimited
                    : ClaudeCliErrorKind.Failed;
            var message = kind switch
            {
                ClaudeCliErrorKind.AuthenticationFailed =>
                    $"Claude Code is not logged in, or the token is expired or not valid ({TokenVariable}). Make a new token with 'claude setup-token'. CLI: {text}",
                ClaudeCliErrorKind.RateLimited => $"Claude usage limit or rate limit reached. CLI: {text}",
                _ => $"The Claude Code run failed ({subtype}{(status > 0 ? $", HTTP {status}" : "")}): {text}",
            };
            throw new ClaudeCliException(kind, message, run.Describe());
        }

        var model = result.TryGetProperty("modelUsage", out var mu) && mu.ValueKind == JsonValueKind.Object
            ? mu.EnumerateObject().Select(p => p.Name).FirstOrDefault()
            : null;
        model ??= run.Init is { } init ? GetString(init, "model") : null;
        JsonElement? structured = result.TryGetProperty("structured_output", out var so) && so.ValueKind == JsonValueKind.Object ? so : null;
        return new ClaudeCliResult(GetString(result, "session_id"), model, text, structured, run.Duration);
    }

    private static void SetEnvironment(ProcessStartInfo psi, string? cliHome, string? token)
    {
        var current = psi.Environment.ToDictionary(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        psi.Environment.Clear();
        foreach (var name in PassedVariables)
        {
            if (current.TryGetValue(name, out var value) && value is not null) psi.Environment[name] = value;
        }
        var home = string.IsNullOrWhiteSpace(cliHome)
            ? current.GetValueOrDefault("HOME") ?? current.GetValueOrDefault("USERPROFILE")
            : cliHome;
        if (home is not null)
        {
            psi.Environment["HOME"] = home;
            if (OperatingSystem.IsWindows()) psi.Environment["USERPROFILE"] = home;
        }
        if (!string.IsNullOrWhiteSpace(token)) psi.Environment[TokenVariable] = token;
        psi.Environment["DISABLE_AUTOUPDATER"] = "1";
        psi.Environment["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
        psi.Environment["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";
        // No CLAUDE.md in the run: the CLI loads every CLAUDE.md of the working directory, its parents and HOME, also with
        // --agent. In development the workspace is the repository root, so the developer CLAUDE.md would go into each run.
        psi.Environment["CLAUDE_CODE_DISABLE_CLAUDE_MDS"] = "1";
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already ended.
        }
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>True if <paramref name="path"/> is <paramref name="folder"/> or a folder below it.</summary>
    public static bool IsInside(string path, string folder)
    {
        var relative = Path.GetRelativePath(Path.GetFullPath(folder), Path.GetFullPath(path));
        return relative == "." || (!Path.IsPathRooted(relative) && relative != ".." &&
                                   !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                                   !relative.StartsWith("../", StringComparison.Ordinal));
    }

    private static string Shorten(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    /// <summary>All the data of one run, for <see cref="ClaudeCliException.Details"/>.</summary>
    private sealed class RunInfo(ClaudeCliRequest request, string cliPath, IReadOnlyList<string> arguments, string? token, string workspace, string workingDirectory)
    {
        private readonly StringBuilder _stdoutTail = new();

        public ClaudeCliRequest Request { get; } = request;
        public JsonElement? Init { get; set; }
        public JsonElement? Result { get; set; }
        public List<string>? UnexpectedTools { get; set; }
        public string Stderr { get; set; } = "";
        public int? ExitCode { get; set; }
        public TimeSpan Duration { get; set; }

        public void AppendStdout(string line)
        {
            lock (_stdoutTail)
            {
                _stdoutTail.AppendLine(line);
                if (_stdoutTail.Length > MaxTailChars * 2) _stdoutTail.Remove(0, _stdoutTail.Length - MaxTailChars);
            }
        }

        public string Describe()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Claude Code CLI run");
            sb.AppendLine($"Agent: {Request.Agent}");
            sb.AppendLine($"Command: {cliPath} {string.Join(' ', arguments.Select(Quote))}");
            sb.AppendLine($"Workspace: {workspace}");
            sb.AppendLine($"Working directory: {workingDirectory}");
            sb.AppendLine($"Prompt: {Request.Prompt.Length} characters (stdin)");
            sb.AppendLine($"Token ({TokenVariable}): {(string.IsNullOrWhiteSpace(token) ? "NOT SET" : "set")}");
            sb.AppendLine($"Exit code: {(ExitCode?.ToString() ?? "-")}");
            sb.AppendLine($"Duration: {Duration.TotalSeconds:0.0} s");
            if (Init is { } init)
            {
                var tools = init.TryGetProperty("tools", out var t) ? t.GetRawText() : "?";
                sb.AppendLine($"Session: model {GetString(init, "model")}, permission mode {GetString(init, "permissionMode")}, " +
                              $"tools {tools}, Claude Code {GetString(init, "claude_code_version")}");
            }
            if (Result is { } r)
            {
                sb.AppendLine("Result event:");
                foreach (var name in new[] { "subtype", "is_error", "api_error_status", "api_error_type", "terminal_reason", "stop_reason", "num_turns", "session_id" })
                {
                    if (r.TryGetProperty(name, out var v)) sb.AppendLine($"  {name}: {v}");
                }
                if (r.TryGetProperty("permission_denials", out var pd) && pd.ValueKind == JsonValueKind.Array && pd.GetArrayLength() > 0)
                    sb.AppendLine($"  permission_denials: {Shorten(pd.GetRawText(), 4000)}");
                if (GetString(r, "result") is { } resultText) sb.AppendLine($"  result: {Shorten(resultText, 4000)}");
            }
            if (Stderr.Length > 0)
            {
                sb.AppendLine("--- stderr (end) ---");
                sb.AppendLine(Stderr.Length > MaxTailChars ? "…" + Stderr[^MaxTailChars..] : Stderr);
            }
            if (Result is null)
            {
                string stdout;
                lock (_stdoutTail) stdout = _stdoutTail.ToString();
                if (stdout.Length > 0)
                {
                    sb.AppendLine("--- stdout (end) ---");
                    sb.AppendLine(stdout.Length > MaxTailChars ? "…" + stdout[^MaxTailChars..] : stdout);
                }
            }
            var text = sb.ToString();
            return string.IsNullOrEmpty(token) ? text : text.Replace(token, "***", StringComparison.Ordinal);
        }

        private static string Quote(string a) => a.Length > 0 && !a.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'') ? a : "'" + a.Replace("'", "'\\''") + "'";
    }
}
