using System.Text.Json;
using BookmarksManager.Api;
using BookmarksManager.Api.Claude;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BookmarksManager.Tests;

/// <summary>
/// Tests of the CLI runner with a fake <c>claude</c> (a bash script). The script writes its arguments, stdin and
/// environment to files in its working directory, then prints the events given by the test. Linux and macOS only.
/// </summary>
public sealed class ClaudeCliTests : IDisposable
{
    private const string Token = "sk-ant-oat01-test-secret";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("bm-cli-test-");

    public void Dispose() => _dir.Delete(recursive: true);

    private static bool Skip => OperatingSystem.IsWindows();

    /// <summary>The Claude workspace of the tests: the test folder, with .claude/agents/bookmark-recap.md.</summary>
    private string Workspace()
    {
        var agents = Directory.CreateDirectory(Path.Combine(_dir.FullName, ".claude", "agents")).FullName;
        File.WriteAllText(Path.Combine(agents, "bookmark-recap.md"), "---\nname: bookmark-recap\ndescription: test\ntools: []\n---\nTest.\n");
        return _dir.FullName;
    }

    private ClaudeCli NewCli(string script, string? cliHome = null)
    {
        var path = Path.Combine(_dir.FullName, "claude");
        File.WriteAllText(path, "#!/usr/bin/env bash\n" + script);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new ClaudeCli(Options.Create(new ClaudeOptions { CliPath = path, CliHome = cliHome, OAuthToken = Token, WorkspacePath = Workspace() }), NullLogger<ClaudeCli>.Instance);
    }

    private ClaudeCliRequest Request(IReadOnlyList<string>? tools = null, int timeoutSeconds = 30) => new()
    {
        Agent = "bookmark-recap",
        Prompt = "Make the recap.\nLine 2 with 'quotes' and \"double quotes\".",
        ExpectedTools = tools ?? [],
        ExtraArguments = ["--effort", "low", "--json-schema", """{"type": "object"}"""],
        Timeout = TimeSpan.FromSeconds(timeoutSeconds),
    };

    private const string RecordScript = """
        printf '%s\n' "$@" > args.txt
        pwd > pwd.txt
        cat > stdin.txt
        env > env.txt

        """;

    private static string Init(string tools = "[]") =>
        $$"""echo '{"type":"system","subtype":"init","model":"claude-opus-5-5","permissionMode":"dontAsk","tools":{{tools}}}'""";

    [Fact]
    public async Task Run_gives_arguments_stdin_clean_environment_and_reads_structured_output()
    {
        if (Skip) return;
        var home = Directory.CreateDirectory(Path.Combine(_dir.FullName, "home")).FullName;
        var cli = NewCli(RecordScript + Init() + "\n" + """
            echo '{"type":"assistant","message":{}}'
            echo '{"type":"result","subtype":"success","is_error":false,"result":"done","session_id":"s-1","modelUsage":{"claude-opus-5-5":{}},"structured_output":{"summary":"S","tags":["a"],"language":"en"}}'
            """, cliHome: home);
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "must-not-pass");
        Environment.SetEnvironmentVariable("Users__0__KeyHash", "must-not-pass");
        try
        {
            var request = Request();
            var result = await cli.RunAsync(request);

            Assert.Equal(ClaudeCli.BuildArguments(request), File.ReadAllLines(Path.Combine(_dir.FullName, "args.txt")));
            Assert.Equal(request.Prompt, File.ReadAllText(Path.Combine(_dir.FullName, "stdin.txt")));
            Assert.Equal(_dir.FullName, File.ReadAllText(Path.Combine(_dir.FullName, "pwd.txt")).Trim());       // Runs in the workspace.
            Assert.True(File.Exists(Path.Combine(_dir.FullName, ".claude", "agents", "bookmark-recap.md")));     // Nothing copied or removed.
            var env = File.ReadAllLines(Path.Combine(_dir.FullName, "env.txt"));
            Assert.Contains($"CLAUDE_CODE_OAUTH_TOKEN={Token}", env);
            Assert.Contains($"HOME={home}", env);
            Assert.Contains("DISABLE_AUTOUPDATER=1", env);
            Assert.Contains("CLAUDE_CODE_DISABLE_CLAUDE_MDS=1", env);
            Assert.DoesNotContain(env, l => l.StartsWith("ANTHROPIC_API_KEY=", StringComparison.Ordinal));
            Assert.DoesNotContain(env, l => l.StartsWith("Users__", StringComparison.Ordinal));

            Assert.Equal("s-1", result.SessionId);
            Assert.Equal("claude-opus-5-5", result.Model);
            Assert.Equal("done", result.ResultText);
            Assert.Equal("S", result.StructuredOutput!.Value.GetProperty("summary").GetString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", null);
            Environment.SetEnvironmentVariable("Users__0__KeyHash", null);
        }
    }

    [Fact]
    public void Arguments_force_dontAsk_and_never_use_bare()
    {
        var args = ClaudeCli.BuildArguments(Request());

        Assert.Equal(["-p", "--agent", "bookmark-recap", "--permission-mode", "dontAsk"], args.Take(5));
        Assert.Contains("--strict-mcp-config", args);
        Assert.Contains("stream-json", args);
        Assert.DoesNotContain("--bare", args);   // --bare never reads the OAuth token.
        Assert.DoesNotContain(args, a => a.Contains("Make the recap", StringComparison.Ordinal)); // The prompt goes through stdin.
    }

    [Fact]
    public async Task Unexpected_tools_stop_the_run_at_once()
    {
        if (Skip) return;
        var cli = NewCli(Init("""["Read","Bash"]""") + "\nsleep 30\n");

        var started = DateTime.UtcNow;
        var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request()));

        Assert.Equal(ClaudeCliErrorKind.UnexpectedTools, ex.Kind);
        Assert.Contains("Bash", ex.Message);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task Expected_tools_in_another_order_are_accepted()
    {
        if (Skip) return;
        var cli = NewCli(Init("""["Glob","Read","Grep"]""") + "\n" +
                         """echo '{"type":"result","subtype":"success","is_error":false,"result":"{}"}'""");

        var result = await cli.RunAsync(Request(tools: ["Read", "Grep", "Glob"]));

        Assert.Equal("{}", result.ResultText);
    }

    [Fact]
    public async Task Authentication_error_is_classified_and_the_token_is_removed_from_the_details()
    {
        if (Skip) return;
        var cli = NewCli(Init() + "\n" + $"echo 'debug: token {Token}' >&2\n" + """
            echo '{"type":"result","subtype":"success","is_error":true,"api_error_status":401,"api_error_type":"authentication_error","result":"Not logged in · Please run /login"}'
            exit 1
            """);

        var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request()));

        Assert.Equal(ClaudeCliErrorKind.AuthenticationFailed, ex.Kind);
        Assert.Contains("claude setup-token", ex.Message);
        Assert.Contains("api_error_status: 401", ex.Details);
        Assert.Contains("Exit code: 1", ex.Details);
        Assert.DoesNotContain(Token, ex.Details);
        Assert.Contains("debug: token ***", ex.Details);
        Assert.Equal("claude", ex.FailedStep);
    }

    [Fact]
    public async Task Rate_limit_is_classified()
    {
        if (Skip) return;
        var cli = NewCli(Init() + "\n" + """
            echo '{"type":"result","subtype":"success","is_error":true,"api_error_status":429,"result":"Usage limit reached"}'
            exit 1
            """);

        var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request()));

        Assert.Equal(ClaudeCliErrorKind.RateLimited, ex.Kind);
    }

    [Fact]
    public async Task Missing_agent_is_classified()
    {
        if (Skip) return;
        var cli = NewCli("""
            echo "--agent 'bookmark-recap' not found. Available agents: claude, Explore" >&2
            exit 1
            """);

        var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request()));

        Assert.Equal(ClaudeCliErrorKind.AgentNotFound, ex.Kind);
        Assert.Contains("not found", ex.Details);
    }

    [Fact]
    public async Task Max_turns_or_other_non_success_result_is_an_error()
    {
        if (Skip) return;
        var cli = NewCli(Init() + "\n" + """echo '{"type":"result","subtype":"error_max_turns","is_error":false,"num_turns":30}'""");

        var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request()));

        Assert.Equal(ClaudeCliErrorKind.Failed, ex.Kind);
        Assert.Contains("error_max_turns", ex.Message);
    }

    [Fact]
    public async Task Timeout_kills_the_process()
    {
        if (Skip) return;
        var cli = NewCli(Init() + "\nsleep 30\n");

        var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request(timeoutSeconds: 1)));

        Assert.Equal(ClaudeCliErrorKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task Cancel_kills_the_process()
    {
        if (Skip) return;
        var cli = NewCli(Init() + "\nsleep 30\n");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cli.RunAsync(Request(), cts.Token));
    }

    [Fact]
    public async Task Missing_executable_gives_a_clear_error()
    {
        var cli = new ClaudeCli(Options.Create(new ClaudeOptions { CliPath = Path.Combine(_dir.FullName, "no-such-claude"), WorkspacePath = Workspace() }), NullLogger<ClaudeCli>.Instance);

        var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request()));

        Assert.Contains("Cannot start the Claude Code CLI", ex.Message);
    }

    [Fact]
    public async Task Run_starts_in_the_given_folder_inside_the_workspace()
    {
        if (Skip) return;
        var cli = NewCli(RecordScript + Init() + "\n" + """echo '{"type":"result","subtype":"success","is_error":false,"result":"ok"}'""");
        var folder = Directory.CreateDirectory(Path.Combine(_dir.FullName, "data", "user-1")).FullName;

        await cli.RunAsync(Request() with { WorkingDirectory = folder });

        Assert.Equal(folder, File.ReadAllText(Path.Combine(folder, "pwd.txt")).Trim());
    }

    [Fact]
    public async Task Working_directory_outside_the_workspace_is_refused_before_the_cli_starts()
    {
        var cli = NewCli("touch started.txt\n");
        var outside = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bm-outside-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request() with { WorkingDirectory = outside }));

            Assert.Contains("not inside the Claude workspace", ex.Message);
            Assert.False(File.Exists(Path.Combine(outside, "started.txt")));
        }
        finally
        {
            Directory.Delete(outside, recursive: true);
        }
    }

    [Theory]
    [InlineData("/w", "/w", true)]
    [InlineData("/w/data/a", "/w", true)]
    [InlineData("/w/..data", "/w", true)]
    [InlineData("/w2", "/w", false)]
    [InlineData("/w/../x", "/w", false)]
    [InlineData("/", "/w", false)]
    public void IsInside_compares_full_paths(string path, string folder, bool expected)
    {
        if (Skip) return;
        Assert.Equal(expected, ClaudeCli.IsInside(path, folder));
    }

    [Fact]
    public async Task Workspace_without_agents_is_reported_before_the_cli_starts()
    {
        var cli = new ClaudeCli(Options.Create(new ClaudeOptions { CliPath = "claude", WorkspacePath = _dir.FullName }), NullLogger<ClaudeCli>.Instance);

        var ex = await Assert.ThrowsAsync<ClaudeCliException>(() => cli.RunAsync(Request()));

        Assert.Equal(ClaudeCliErrorKind.AgentNotFound, ex.Kind);
        Assert.Contains("Claude:WorkspacePath", ex.Message);
    }

    [Fact]
    public void Recap_schema_is_valid_json()
    {
        using var doc = JsonDocument.Parse(BookmarksManager.Api.Recaps.ClaudeCliRecapGenerator.Schema);
        Assert.Equal(["summary", "tags", "language"], doc.RootElement.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
    }
}
