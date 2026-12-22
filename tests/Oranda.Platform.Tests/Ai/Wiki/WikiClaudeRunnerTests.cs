using System.Text.Json;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Connection;
using Oranda.Core.Settings;
using Oranda.Platform.Ai.Cli;
using Oranda.Platform.Ai.Wiki;
using Oranda.Platform.Storage;
using Oranda.Platform.Tests.Ai;
using Oranda.Platform.Tests.Ai.Cli;
using Oranda.Testing;

namespace Oranda.Platform.Tests.Ai.Wiki;

public sealed class WikiClaudeRunnerTests : IDisposable
{
    private const string SessionId = "11111111-2222-3333-4444-555555555555";

    /// <summary>대화 위키 차례의 실행 범위 id(카드 자리·게이트 판단이 이 id 로 묶인다).</summary>
    private const string AppRunId = "wiki-run-1";

    private readonly TempDirectory _dir = new("oranda-wikirunner-");
    private readonly FakeLauncher _launcher = new();
    private readonly FakeRunTokens _tokens = new();
    private readonly FakeGate _gate = new();
    private readonly string _data;
    private readonly string _wiki;

    public WikiClaudeRunnerTests()
    {
        _data = Path.Combine(_dir, "data");
        _wiki = Path.Combine(_dir, "sample-wiki");
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(_wiki);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public async Task Skill_run_starts_in_the_wiki_folder_with_an_empty_mcp_config_and_maps_the_stream()
    {
        string? configPath = null;
        _launcher.Lines =
        [
            Init("Read", "Grep", "Glob", "Bash", "Write"),
            Assistant("""{"type":"text","text":"위키를 찾아봅니다."}"""),
            Assistant("""{"type":"tool_use","id":"call-1","name":"Grep","input":{"pattern":"ORDERS"}}"""),
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"call-1","content":"pages/orders.md"}]}}""",
            Result("답\n```sql oranda\nSELECT 1 FROM DUAL\n```"),
        ];
        _launcher.OnStart = launch =>
        {
            // 실행 중에는 앱 데이터 폴더 아래에 빈 mcp-config 가 있다(위키 폴더에는 쓰지 않는다).
            configPath = launch.Arguments[launch.Arguments.ToList().IndexOf("--mcp-config") + 1];
            Assert.StartsWith(_data, configPath, StringComparison.Ordinal);
            Assert.Equal("""{"mcpServers":{}}""", File.ReadAllText(configPath));
        };

        var events = await RunAsync(NewRunner(model: "sonnet", effort: "high"), Request(WikiMode.Skill, resumeId: "sid-prev"));

        var started = Assert.IsType<AiStarted>(events[0]);
        Assert.Equal(SessionId, started.ResumeId);
        Assert.Equal("위키를 찾아봅니다.", Assert.IsType<AiTextDelta>(events[1]).Text);
        var call = Assert.IsType<AiToolCall>(events[2]);
        Assert.Equal(("call-1", "Grep"), (call.CallId, call.ToolName));
        Assert.Contains("ORDERS", call.ArgumentsSummary, StringComparison.Ordinal);
        var result = Assert.IsType<AiToolResult>(events[3]); // 도구 카드가 끝난다(안 넘기면 「!」 중단으로 보인다)
        Assert.Equal(("call-1", "Grep", AiToolJudgement.Allowed), (result.CallId, result.ToolName, result.Judgement));
        var usage = Assert.IsType<AiUsage>(events[4]);
        Assert.Equal((12, 34), (usage.InputTokens, usage.OutputTokens));
        var final = Assert.IsType<AiFinal>(events[5]);
        Assert.Equal("답\n```sql oranda\nSELECT 1 FROM DUAL\n```", final.Text);
        Assert.Null(final.Result);
        Assert.Equal(SessionId, final.ResumeId);
        Assert.Equal(6, events.Count);

        var launch = _launcher.Launches.Single();
        Assert.Equal(_wiki, launch.WorkingDirectory);
        Assert.False(launch.IsolateEnvironment);
        Assert.Null(launch.Secret);
        // 토큰·CLAUDE.md 변수는 지우고, Python 인코딩 변수는 이 프로세스에 값이 없을 때만 더한다(뒤 시험들이 규칙을 따로 본다).
        Assert.Equal(WikiClaudeRunner.ChildEnvironment(), launch.Environment);
        Assert.Null(launch.Environment![AgentRunToken.EnvironmentVariable]);
        Assert.Null(launch.Environment["CLAUDE_CODE_ADDITIONAL_DIRECTORIES_CLAUDE_MD"]);
        Assert.Equal(Path.Combine(_dir, "claude"), launch.ExecutablePath);
        AssertPair(launch.Arguments, "--resume", "sid-prev");
        AssertPair(launch.Arguments, "--model", "sonnet");
        AssertPair(launch.Arguments, "--effort", "high");
        AssertPair(launch.Arguments, "--tools", "Read,Grep,Glob,Bash,Write");
        Assert.DoesNotContain(launch.Arguments, a => a.Contains("orandactl", StringComparison.Ordinal));

        var line = launch.StandardInput;
        Assert.EndsWith("\n", line, StringComparison.Ordinal);
        var content = JsonDocument.Parse(line).RootElement.GetProperty("message").GetProperty("content");
        Assert.Equal("/sample-sql 반품 건수", content[0].GetProperty("text").GetString());

        // 끝나면 프로세스를 끝내고 실행 폴더를 지운다.
        Assert.True(_launcher.Process!.Killed);
        Assert.False(File.Exists(configPath));
    }

    [Fact]
    public void Child_environment_drops_the_add_dir_claude_md_switch_and_the_run_token()
    {
        // 부모가 켜 둔 값이 있어도 자식 환경을 만드는 규칙(ApplyEnvironment)이 지운다: --add-dir 폴더의 CLAUDE.md 를 읽지 않는다.
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [WikiClaudeRunner.AdditionalDirectoriesClaudeMd] = "1",
            [AgentRunToken.EnvironmentVariable] = "inherited-token",
            ["HOME"] = "/home/example",
        };
        var launch = new ClaudeLaunch("claude", [], "/w", "", WikiClaudeRunner.ChildEnvironment());

        SystemClaudeProcessLauncher.ApplyEnvironment(environment, launch);

        Assert.Equal("CLAUDE_CODE_ADDITIONAL_DIRECTORIES_CLAUDE_MD", WikiClaudeRunner.AdditionalDirectoriesClaudeMd);
        Assert.False(environment.ContainsKey(WikiClaudeRunner.AdditionalDirectoriesClaudeMd));
        Assert.False(environment.ContainsKey(AgentRunToken.EnvironmentVariable));
        Assert.Equal("/home/example", environment["HOME"]); // 나머지는 물려준다
    }

    [Fact]
    public void Child_environment_adds_python_utf8_when_the_parent_has_none()
    {
        // Windows cp949 콘솔에서 스킬의 Python 도구가 한글을 쓰다 죽던 문제: 부모에 값이 없으면 UTF-8 로 넣는다.
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal) { ["HOME"] = "/home/example" };
        var launch = new ClaudeLaunch("claude", [], "/w", "", WikiClaudeRunner.ChildEnvironment(_ => null));

        SystemClaudeProcessLauncher.ApplyEnvironment(environment, launch);

        Assert.Equal("1", environment["PYTHONUTF8"]);
        Assert.Equal("utf-8", environment["PYTHONIOENCODING"]);
        Assert.Equal("/home/example", environment["HOME"]);
    }

    [Fact]
    public void Child_environment_keeps_the_python_encoding_the_user_set()
    {
        // 사용자가 정한 값은 덮지 않는다: 덧씌울 값에 넣지 않으므로 물려받은 값이 그대로 간다. 토큰·CLAUDE.md 변수는 여전히 지운다.
        var user = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["PYTHONUTF8"] = "0",
            ["PYTHONIOENCODING"] = "cp949",
            [AgentRunToken.EnvironmentVariable] = "inherited-token",
            [WikiClaudeRunner.AdditionalDirectoriesClaudeMd] = "1",
        };
        var overrides = WikiClaudeRunner.ChildEnvironment(name => user.GetValueOrDefault(name));
        var environment = new Dictionary<string, string?>(user, StringComparer.Ordinal);

        SystemClaudeProcessLauncher.ApplyEnvironment(environment, new ClaudeLaunch("claude", [], "/w", "", overrides));

        Assert.False(overrides.ContainsKey("PYTHONUTF8"));
        Assert.False(overrides.ContainsKey("PYTHONIOENCODING"));
        Assert.Equal("0", environment["PYTHONUTF8"]);
        Assert.Equal("cp949", environment["PYTHONIOENCODING"]);
        Assert.False(environment.ContainsKey(AgentRunToken.EnvironmentVariable));
        Assert.False(environment.ContainsKey(WikiClaudeRunner.AdditionalDirectoriesClaudeMd));
    }

    [Fact]
    public void Child_environment_fills_a_python_encoding_left_empty_and_keeps_the_other()
    {
        // 경계: 빈 값은 정하지 않은 것으로 보고 채운다. 한쪽만 정했으면 그쪽은 두고 다른 쪽만 넣는다.
        var user = new Dictionary<string, string?>(StringComparer.Ordinal) { ["PYTHONUTF8"] = string.Empty, ["PYTHONIOENCODING"] = "utf-8:replace" };
        var environment = new Dictionary<string, string?>(user, StringComparer.Ordinal);

        SystemClaudeProcessLauncher.ApplyEnvironment(environment, new ClaudeLaunch("claude", [], "/w", "", WikiClaudeRunner.ChildEnvironment(name => user.GetValueOrDefault(name))));

        Assert.Equal("1", environment["PYTHONUTF8"]);
        Assert.Equal("utf-8:replace", environment["PYTHONIOENCODING"]);
    }

    [Fact]
    public async Task The_wiki_launch_carries_the_python_encoding_into_the_process_start()
    {
        // 실제 실행 경로: 실행기가 만든 실행 정보가 ProcessStartInfo 까지 두 값을 싣는다(이 시험 프로세스에 사용자 값이 있으면 그 값).
        _launcher.Lines = [Init(), Result("ok")];

        await RunAsync(NewRunner(), Request(WikiMode.Skill));

        var info = SystemClaudeProcessLauncher.CreateStartInfo(_launcher.Launches.Single());
        foreach (var variable in WikiRunEncoding.Resolve(Environment.GetEnvironmentVariable))
        {
            Assert.Equal(variable.Value, info.Environment[variable.Name]);
        }
    }

    [Fact]
    public async Task The_child_gets_the_resolved_path_with_the_claude_folder_appended_not_prepended()
    {
        var separator = Path.PathSeparator;
        var login = string.Join(separator, "/home/u/.local/bin", "/usr/bin", "/opt/homebrew/bin");
        _launcher.Lines = [Init(), Result("ok")];

        await RunAsync(NewRunner(pathVariable: login), Request(WikiMode.Skill));

        var launch = _launcher.Launches.Single();
        Assert.Equal(login, launch.PathVariable);

        // 실제 시작 경로: 부모(launchd 기본값) PATH 대신 이 값을 쓰고, claude 폴더는 없을 때만 맨 뒤에 붙는다.
        var child = new Dictionary<string, string?> { ["PATH"] = "/usr/bin" + separator + "/bin" };
        SystemClaudeProcessLauncher.ApplyEnvironment(child, launch);
        Assert.Equal(login + separator + _dir, child["PATH"]);
    }

    /// <summary>실행에만 고른 모델: 설정의 모델 대신 쓰고, 다른 모델이면 설정의 노력은 넘기지 않는다.</summary>
    [Theory]
    [InlineData("haiku", "haiku", null)]
    [InlineData("opus", "opus", "high")]
    [InlineData(null, "opus", "high")]
    [InlineData("--verbose", "opus", "high")]
    public async Task Model_of_the_request_replaces_the_model_of_the_settings(string? chosen, string model, string? effort)
    {
        _launcher.Lines = [Init("Read", "Grep", "Glob"), Result("ok")];

        await RunAsync(NewRunner(model: "opus", effort: "high"), Request(WikiMode.Index) with { Model = chosen });

        var arguments = _launcher.Launches.Single().Arguments;
        AssertPair(arguments, "--model", model);
        if (effort is null)
        {
            Assert.DoesNotContain("--effort", arguments);
        }
        else
        {
            AssertPair(arguments, "--effort", effort);
        }
    }

    [Fact]
    public async Task Index_mode_passes_read_only_tools_and_no_resume()
    {
        _launcher.Lines = [Init("Read", "Grep", "Glob"), Result("ok")];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Index));

        Assert.IsType<AiFinal>(events[^1]);
        var arguments = _launcher.Launches.Single().Arguments;
        AssertPair(arguments, "--tools", "Read,Grep,Glob");
        Assert.DoesNotContain("--resume", arguments);
        Assert.DoesNotContain("--model", arguments);
        Assert.Equal(["--disallowedTools", "Bash", "Write", "Edit", "WebFetch", "WebSearch"], arguments.SkipWhile(a => a != "--disallowedTools"));
    }

    [Fact]
    public async Task Init_with_a_tool_outside_the_mode_closes_the_run()
    {
        _launcher.Lines = [Init("Read", "Grep", "Glob", "Bash"), Result("should not arrive")];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Index));

        var error = Assert.IsType<AiError>(Assert.Single(events));
        Assert.Equal("wiki_tools_mismatch", error.Code);
        Assert.Contains("Bash", error.Message, StringComparison.Ordinal);
        Assert.True(_launcher.Process!.Killed);
    }

    [Fact]
    public async Task Yield_of_claude_code_is_accepted_and_its_calls_are_not_shown()
    {
        // Claude Code 2.1.352 는 --tools 로 줄여도 기다리기 도구 Yield 를 붙인다. 바깥에 아무것도 하지 않으므로 받아들인다.
        _launcher.Lines =
        [
            Init("Read", "Grep", "Glob", "Yield"),
            Assistant("""{"type":"tool_use","id":"call-y","name":"Yield","input":{}}"""),
            Result("ok"),
        ];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Index));

        Assert.DoesNotContain(events, e => e is AiError or AiToolCall);
        Assert.IsType<AiFinal>(events[^1]);
    }

    [Fact]
    public async Task Ingest_init_with_edit_is_accepted()
    {
        _launcher.Lines = [Init("Read", "Grep", "Glob", "Edit", "Write"), Result("ok")];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Index) with { Profile = WikiToolProfile.Ingest });

        Assert.DoesNotContain(events, e => e is AiError);
        Assert.IsType<AiFinal>(events[^1]);
    }

    [Fact]
    public async Task ReadOnly_init_with_write_fails_closed()
    {
        _launcher.Lines = [Init("Read", "Grep", "Glob", "Write"), Result("should not arrive")];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Skill) with { Profile = WikiToolProfile.ReadOnly });

        Assert.Equal("wiki_tools_mismatch", Assert.IsType<AiError>(Assert.Single(events)).Code);
    }

    [Fact]
    public async Task Init_with_an_mcp_server_closes_the_run()
    {
        _launcher.Lines =
        [
            $$"""{"type":"system","subtype":"init","session_id":"{{SessionId}}","mcp_servers":[{"name":"wiki-search","status":"connected"}],"tools":["Read"]}""",
            Result("should not arrive"),
        ];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Skill));

        Assert.Equal("wiki_tools_mismatch", Assert.IsType<AiError>(Assert.Single(events)).Code);
    }

    [Fact]
    public async Task A_tool_call_outside_the_mode_mid_stream_closes_the_run()
    {
        _launcher.Lines =
        [
            Init("Read", "Grep", "Glob"),
            Assistant("""{"type":"tool_use","id":"call-1","name":"Bash","input":{"command":"ls"}}"""),
            Result("should not arrive"),
        ];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Index));

        Assert.IsType<AiStarted>(events[0]);
        Assert.Equal("wiki_tools_mismatch", Assert.IsType<AiError>(events[^1]).Code);
        Assert.DoesNotContain(events, e => e is AiToolCall or AiFinal);
        Assert.True(_launcher.Process!.Killed);
    }

    [Fact]
    public async Task Result_without_init_closes_the_run()
    {
        _launcher.Lines = [Result("no init")];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Skill));

        Assert.Equal("init_missing", Assert.IsType<AiError>(Assert.Single(events)).Code);
    }

    [Fact]
    public async Task Error_result_and_silent_exit_become_errors()
    {
        _launcher.Lines =
        [
            Init("Read"),
            $$"""{"type":"result","subtype":"error_during_execution","is_error":true,"session_id":"{{SessionId}}","result":"boom"}""",
        ];
        var events = await RunAsync(NewRunner(), Request(WikiMode.Skill));
        Assert.Equal(("boom", "cli_error"), (Assert.IsType<AiError>(events[^1]).Message, Assert.IsType<AiError>(events[^1]).Code));
        Assert.DoesNotContain(events, e => e is AiFinal or AiUsage);

        var silent = new FakeLauncher { Lines = [Init("Read")], ExitCode = 3, StandardError = "stderr tail" };
        var silentEvents = await RunAsync(NewRunner(launcher: silent), Request(WikiMode.Skill));
        var error = Assert.IsType<AiError>(silentEvents[^1]);
        Assert.Equal("cli_failed", error.Code);
        Assert.Contains("stderr tail", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Timeout_kills_the_process_and_reports_wiki_timeout()
    {
        _launcher.Blocking = true;

        var events = await RunAsync(NewRunner(), Request(WikiMode.Skill, timeout: TimeSpan.FromMilliseconds(100)));

        Assert.Equal("wiki_timeout", Assert.IsType<AiError>(Assert.Single(events)).Code);
        Assert.True(_launcher.Process!.Killed);
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_data, "ai", "wiki-runs")));
    }

    [Fact]
    public async Task Cancel_kills_the_process_and_ends_with_operation_canceled()
    {
        _launcher.Blocking = true;
        using var cts = new CancellationTokenSource();
        var runner = NewRunner();

        var run = Task.Run(async () =>
        {
            await foreach (var _ in runner.RunAsync(Request(WikiMode.Skill), cts.Token))
            {
            }
        });
        await _launcher.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.True(_launcher.Process!.Killed);
    }

    [Fact]
    public async Task Missing_folder_unsupported_agent_and_missing_cli_fail_before_launch()
    {
        var missing = Request(WikiMode.Skill) with { Folder = Path.Combine(_dir, "no-such-wiki") };
        Assert.Equal("wiki_folder_missing", await ErrorCodeAsync(NewRunner(), missing));

        var codex = Request(WikiMode.Skill) with { Agent = WikiAgentKind.Codex };
        Assert.Equal("wiki_agent_unsupported", await ErrorCodeAsync(NewRunner(), codex));

        Assert.Equal("cli_not_found", await ErrorCodeAsync(NewRunner(cliExists: false), Request(WikiMode.Skill)));
        Assert.Equal("prompt_empty", await ErrorCodeAsync(NewRunner(), Request(WikiMode.Skill) with { Prompt = " " }));

        Assert.Empty(_launcher.Launches);
    }

    [Theory]
    [InlineData(WikiMode.Skill, null)]
    [InlineData(WikiMode.Index, null)]
    [InlineData(WikiMode.Skill, "sid-prev")]
    [InlineData(WikiMode.Index, "sid-prev")]
    public async Task Images_ride_in_the_stdin_message_before_the_text_in_both_modes_and_on_resume(WikiMode mode, string? resumeId)
    {
        _launcher.Lines = [mode == WikiMode.Skill ? Init("Read", "Grep", "Glob", "Bash", "Write") : Init("Read", "Grep", "Glob"), Result("ok")];
        var images = new List<AiImageAttachment> { new("image/png", [1, 2, 3]), new("image/jpeg", [4, 5]) };

        var events = await RunAsync(NewRunner(), Request(mode, resumeId) with { Images = images });

        Assert.IsType<AiFinal>(events[^1]);
        var launch = _launcher.Launches.Single();
        if (resumeId is not null)
        {
            AssertPair(launch.Arguments, "--resume", resumeId);
        }

        Assert.DoesNotContain("--add-dir", launch.Arguments); // 파일로 쓰지 않는다: 메시지 안의 이미지 블록이다
        var content = JsonDocument.Parse(launch.StandardInput).RootElement.GetProperty("message").GetProperty("content");
        Assert.Equal(3, content.GetArrayLength());

        // 이미지가 앞, 글이 마지막 블록: 글이 앞이면 /스킬 이 스킬 호출로 펼쳐지지 않는다(2026-12-11 실측).
        Assert.Equal("image", content[0].GetProperty("type").GetString());
        Assert.Equal("image/png", content[0].GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal(Convert.ToBase64String([1, 2, 3]), content[0].GetProperty("source").GetProperty("data").GetString());
        Assert.Equal("image/jpeg", content[1].GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal("text", content[2].GetProperty("type").GetString());
        Assert.Equal("/sample-sql 반품 건수", content[2].GetProperty("text").GetString());
    }

    [Theory]
    [InlineData(WikiMode.Skill, null)]
    [InlineData(WikiMode.Index, "sid-prev")]
    public async Task Files_are_written_to_a_run_folder_outside_the_wiki_opened_with_add_dir_listed_in_the_prompt_and_removed(WikiMode mode, string? resumeId)
    {
        _launcher.Lines = [mode == WikiMode.Skill ? Init("Read", "Grep", "Glob", "Bash", "Write") : Init("Read", "Grep", "Glob"), Result("ok")];
        AiFileAttachment[] files =
        [
            new("query.sql", AiFileKind.Text, 12, Text: "-- 사원\nSELECT 1"),
            new("query.sql", AiFileKind.Text, 3, Text: "two"), // 같은 이름도 덮어쓰지 않는다
            new("spec.pdf", AiFileKind.Pdf, 4, Data: [0x25, 0x50, 0x44, 0x46]),
        ];
        string? addDir = null;
        List<string> paths = [];
        _launcher.OnStart = launch =>
        {
            addDir = launch.Arguments[launch.Arguments.ToList().IndexOf("--add-dir") + 1];
            Assert.StartsWith(_data, addDir, StringComparison.Ordinal); // 앱 데이터 폴더 아래(위키 폴더 밖)
            Assert.False(addDir.StartsWith(_wiki, StringComparison.Ordinal));
            var text = JsonDocument.Parse(launch.StandardInput).RootElement.GetProperty("message").GetProperty("content")[0].GetProperty("text").GetString()!;
            Assert.StartsWith("/sample-sql 반품 건수", text, StringComparison.Ordinal); // 스킬 호출은 그대로 첫머리
            Assert.Contains(WikiClaudeRunner.FilesHeading, text, StringComparison.Ordinal);
            Assert.Contains("Read 로 읽는다", text, StringComparison.Ordinal);
            paths = [.. Directory.EnumerateFiles(addDir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
            Assert.Equal(3, paths.Count);
            Assert.All(paths, p => Assert.Contains(p, text, StringComparison.Ordinal));
            Assert.Equal("-- 사원\nSELECT 1", File.ReadAllText(paths[0]));
            Assert.Equal("two", File.ReadAllText(paths[1]));
            Assert.Equal(new byte[] { 0x25, 0x50, 0x44, 0x46 }, File.ReadAllBytes(paths[2]));
        };

        var events = await RunAsync(NewRunner(), Request(mode, resumeId) with { Files = files });

        Assert.IsType<AiFinal>(events[^1]);
        Assert.NotNull(addDir);
        Assert.False(Directory.Exists(addDir)); // 실행이 끝나면 지운다
        Assert.All(paths, p => Assert.False(File.Exists(p)));
        if (resumeId is not null)
        {
            AssertPair(_launcher.Launches.Single().Arguments, "--resume", resumeId);
        }
    }

    [Fact]
    public async Task Unsupported_or_empty_images_are_refused_before_starting()
    {
        Assert.Equal("image_invalid", await ErrorCodeAsync(NewRunner(), Request(WikiMode.Skill) with { Images = [new AiImageAttachment("image/bmp", [1])] }));
        Assert.Equal("image_invalid", await ErrorCodeAsync(NewRunner(), Request(WikiMode.Index) with { Images = [new AiImageAttachment("image/png", [])] }));
        Assert.Empty(_launcher.Launches);
    }

    /// <summary>대화 위키 차례(설계 2026-12-18 §B): 실행 토큰은 orandactl 만 든 mcp-config 의 env 에만 있고, 인자·자식 환경·표준 입력에는 없다. 끝나면 폐기한다.</summary>
    [Fact]
    public async Task A_chat_wiki_run_with_an_app_session_attaches_only_orandactl_with_the_token_in_its_config()
    {
        string? configPath = null;
        string? config = null;
        _launcher.Lines =
        [
            InitApp("connected", "Read", "Grep", "Glob", "Bash", "Write", "mcp__orandactl__search_oranda", "mcp__orandactl__run_menu_command"),
            Assistant("""{"type":"tool_use","id":"call-1","name":"mcp__orandactl__run_menu_command","input":{"id":"view.sessions"}}"""),
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"call-1","content":"{\"status\":\"done\"}"}]}}""",
            Result("세션 모니터를 열었습니다."),
        ];
        _launcher.OnStart = launch =>
        {
            configPath = launch.Arguments[launch.Arguments.ToList().IndexOf("--mcp-config") + 1];
            config = File.ReadAllText(configPath);
            _gate.Raise(new AgentToolActivityEventArgs(AppRunId, 1, "run_menu_command", AiToolJudgement.Allowed, 17, null)); // 게이트가 이 실행의 호출을 끝냈다
        };
        var session = AppSession();

        var events = await RunAsync(NewRunner(appTools: AppTools()), Request(WikiMode.Skill) with { AppSession = session });

        Assert.DoesNotContain(events, e => e is AiError);
        Assert.Equal("run_menu_command", Assert.Single(events.OfType<AiToolCall>()).ToolName);
        var result = Assert.Single(events.OfType<AiToolResult>());
        Assert.Equal(("run_menu_command", AiToolJudgement.Allowed, 17), (result.ToolName, result.Judgement, result.Size)); // 게이트 판단을 도구 카드에 옮긴다
        Assert.IsType<AiFinal>(events[^1]);

        var token = Assert.Single(_tokens.Issued);
        using (var json = JsonDocument.Parse(config!))
        {
            var server = Assert.Single(json.RootElement.GetProperty("mcpServers").EnumerateObject());
            Assert.Equal("orandactl", server.Name);
            Assert.Equal(token, server.Value.GetProperty("env").GetProperty(AgentRunToken.EnvironmentVariable).GetString());
            Assert.Equal(["mcp", "--pipe", "bridge-pipe"], server.Value.GetProperty("args").EnumerateArray().Select(a => a.GetString()));
        }

        Assert.StartsWith(_data, configPath, StringComparison.Ordinal);
        var launch = _launcher.Launches.Single();
        AssertPair(launch.Arguments, "--tools", "Read,Grep,Glob,Bash,Write");
        AssertPair(launch.Arguments, "--allowedTools", "Read,Grep,Glob,Bash,Write,mcp__orandactl");
        Assert.Contains("--strict-mcp-config", launch.Arguments);
        Assert.DoesNotContain(launch.Arguments, a => a.Contains(token, StringComparison.Ordinal));
        Assert.DoesNotContain(token, launch.StandardInput, StringComparison.Ordinal);
        Assert.True(launch.Environment!.TryGetValue(AgentRunToken.EnvironmentVariable, out var inherited));
        Assert.Null(inherited); // 자식 환경의 토큰 변수는 여전히 지운다(토큰은 orandactl 만 받는다)

        Assert.Equal([token], _tokens.Revoked);
        Assert.True(session.IsRevoked);
        Assert.False(Directory.Exists(Path.GetDirectoryName(configPath)));
        Assert.False(_gate.HasSubscribers);
    }

    /// <summary>Claude Code 가 MCP 도구를 ToolSearch 로 늦게 실으면 시작 정보에 orandactl 도구가 없다. 서버가 붙었으면 받아들인다.</summary>
    [Fact]
    public async Task App_tools_deferred_to_tool_search_are_accepted()
    {
        _launcher.Lines = [InitApp("connected", "Read", "Grep", "Glob", "ToolSearch"), Result("ok")];

        var events = await RunAsync(NewRunner(appTools: AppTools()), Request(WikiMode.Index) with { AppSession = AppSession() });

        Assert.DoesNotContain(events, e => e is AiError);
        Assert.IsType<AiFinal>(events[^1]);
    }

    public static TheoryData<string?, bool, bool> NoAppToolCases() => new()
    {
        { null, true, false }, // 다리가 닫혀 있다
        { "bridge-pipe", false, false }, // orandactl 이 없다
        { "bridge-pipe", true, true }, // 실행 범위가 이미 폐기됐다
    };

    /// <summary>조건이 안 되면 오류 없이 오늘처럼 빈 mcp-config 로 돈다(앱 도구 없이 답한다).</summary>
    [Theory]
    [MemberData(nameof(NoAppToolCases))]
    public async Task Without_the_bridge_or_orandactl_a_chat_wiki_run_goes_on_with_the_empty_config(string? pipeName, bool orandactlExists, bool revoked)
    {
        string? config = null;
        _launcher.Lines = [Init("Read", "Grep", "Glob", "Bash", "Write"), Result("ok")];
        _launcher.OnStart = launch => config = File.ReadAllText(launch.Arguments[launch.Arguments.ToList().IndexOf("--mcp-config") + 1]);
        var session = AppSession();
        if (revoked)
        {
            session.Revoke();
        }

        var events = await RunAsync(NewRunner(appTools: AppTools(pipeName, orandactlExists)), Request(WikiMode.Skill) with { AppSession = session });

        Assert.DoesNotContain(events, e => e is AiError);
        Assert.IsType<AiFinal>(events[^1]);
        Assert.Equal(WikiClaudeRunner.EmptyMcpConfig, config);
        Assert.Empty(_tokens.Issued);
        AssertPair(_launcher.Launches.Single().Arguments, "--allowedTools", "Read,Grep,Glob,Bash,Write");
    }

    /// <summary>위키 등록·점검·팀 공유처럼 실행 범위 없이 부르는 실행은 앱 도구 조건이 다 갖춰져도 붙이지 않는다.</summary>
    [Fact]
    public async Task A_run_without_an_app_session_never_attaches_orandactl()
    {
        string? config = null;
        _launcher.Lines = [Init("Read", "Grep", "Glob"), Result("ok")];
        _launcher.OnStart = launch => config = File.ReadAllText(launch.Arguments[launch.Arguments.ToList().IndexOf("--mcp-config") + 1]);

        var events = await RunAsync(NewRunner(appTools: AppTools()), Request(WikiMode.Index));

        Assert.IsType<AiFinal>(events[^1]);
        Assert.Equal(WikiClaudeRunner.EmptyMcpConfig, config);
        Assert.Empty(_tokens.Issued);
        Assert.DoesNotContain(_launcher.Launches.Single().Arguments, a => a.Contains("orandactl", StringComparison.Ordinal));
    }

    /// <summary>이어 실행인데 이번엔 앱 도구가 없다: 앞 차례에서 본 orandactl 도구를 불러도 끊지 않는다(서버가 없으니 CLI 가 「없는 도구」 로 답한다).</summary>
    [Fact]
    public async Task Without_app_tools_a_call_to_an_orandactl_tool_does_not_stop_the_run()
    {
        _launcher.Lines =
        [
            Init("Read", "Grep", "Glob"),
            Assistant("""{"type":"tool_use","id":"call-1","name":"mcp__orandactl__run_menu_command","input":{"id":"view.sessions"}}"""),
            """{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"call-1","content":"No such tool available: mcp__orandactl__run_menu_command","is_error":true}]}}""",
            Result("메뉴에서 여세요."),
        ];

        var events = await RunAsync(NewRunner(), Request(WikiMode.Index, resumeId: "sid-prev"));

        Assert.DoesNotContain(events, e => e is AiError);
        Assert.Equal("run_menu_command", Assert.Single(events.OfType<AiToolCall>()).ToolName);
        Assert.Equal(AiToolJudgement.Failed, Assert.Single(events.OfType<AiToolResult>()).Judgement);
        Assert.IsType<AiFinal>(events[^1]);
    }

    [Fact]
    public async Task With_app_tools_a_built_in_tool_outside_the_mode_mid_stream_still_closes_the_run()
    {
        _launcher.Lines =
        [
            InitApp("connected", "Read", "Grep", "Glob"),
            Assistant("""{"type":"tool_use","id":"call-1","name":"Bash","input":{"command":"ls"}}"""),
            Result("should not arrive"),
        ];

        var events = await RunAsync(NewRunner(appTools: AppTools()), Request(WikiMode.Index) with { AppSession = AppSession() });

        Assert.Equal("wiki_tools_mismatch", Assert.IsType<AiError>(events[^1]).Code);
        Assert.DoesNotContain(events, e => e is AiFinal);
        Assert.Equal(_tokens.Issued, _tokens.Revoked);
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_data, "ai", "runs")));
    }

    [Fact]
    public async Task With_app_tools_an_orandactl_that_did_not_connect_closes_the_run_and_cleans_up()
    {
        _launcher.Lines = [InitApp("failed", "Read", "Grep", "Glob"), Result("should not arrive")];

        var events = await RunAsync(NewRunner(appTools: AppTools()), Request(WikiMode.Index) with { AppSession = AppSession() });

        Assert.Equal("wiki_tools_mismatch", Assert.IsType<AiError>(Assert.Single(events)).Code);
        Assert.Single(_tokens.Issued);
        Assert.Equal(_tokens.Issued, _tokens.Revoked);
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_data, "ai", "runs")));
    }

    [Fact]
    public async Task With_app_tools_timeout_revokes_the_token_and_deletes_the_run_folder()
    {
        _launcher.Blocking = true;

        var events = await RunAsync(NewRunner(appTools: AppTools()), Request(WikiMode.Skill, timeout: TimeSpan.FromMilliseconds(100)) with { AppSession = AppSession() });

        Assert.Equal("wiki_timeout", Assert.IsType<AiError>(Assert.Single(events)).Code);
        Assert.Single(_tokens.Issued);
        Assert.Equal(_tokens.Issued, _tokens.Revoked);
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_data, "ai", "runs")));
        Assert.False(_gate.HasSubscribers);
    }

    [Fact]
    public async Task With_app_tools_cancel_revokes_the_token_and_deletes_the_run_folder()
    {
        _launcher.Blocking = true;
        using var cts = new CancellationTokenSource();
        var runner = NewRunner(appTools: AppTools());
        var request = Request(WikiMode.Skill) with { AppSession = AppSession() };

        var run = Task.Run(async () =>
        {
            await foreach (var _ in runner.RunAsync(request, cts.Token))
            {
            }
        });
        await _launcher.Started.Task.WaitAsync(TimeSpan.FromSeconds(60));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(60)));
        Assert.Single(_tokens.Issued);
        Assert.Equal(_tokens.Issued, _tokens.Revoked);
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_data, "ai", "runs")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Init_with_a_connected_orandactl_is_accepted_with_or_without_its_tools_listed(bool listed)
    {
        string[] tools = listed ? ["Read", "Grep", "Glob", "ToolSearch", "mcp__orandactl__search_oranda"] : ["Read", "Grep", "Glob", "ToolSearch"];
        var init = new ClaudeSessionStarted(SessionId, null, [new ClaudeMcpServer("orandactl", "connected")], tools);

        Assert.Null(WikiClaudeRunner.ValidateInit(init, WikiCliArguments.IndexTools, appTools: true));
    }

    public static TheoryData<string[], string[]> RejectedAppInits() => new()
    {
        { ["orandactl:connected", "wiki-search:connected"], ["Read"] }, // 다른 서버가 함께 붙었다
        { ["wiki-search:connected"], ["Read"] }, // orandactl 이 아닌 서버 하나
        { ["orandactl:failed"], ["Read"] }, // 연결 실패
        { ["orandactl:pending"], ["Read"] }, // 아직 연결되지 않았다
        { [], ["Read"] }, // 서버가 없다
        { ["orandactl:connected"], ["Read", "Bash"] }, // 방식이 켜지 않은 내장 도구
        { ["orandactl:connected"], ["Read", "mcp__wiki-search__find"] }, // 다른 서버의 도구
    };

    [Theory]
    [MemberData(nameof(RejectedAppInits))]
    public void Init_with_app_tools_rejects_anything_but_one_connected_orandactl(string[] servers, string[] tools)
    {
        var init = new ClaudeSessionStarted(
            SessionId, null, [.. servers.Select(s => s.Split(':')).Select(p => new ClaudeMcpServer(p[0], p[1]))], tools);

        Assert.Equal("wiki_tools_mismatch", WikiClaudeRunner.ValidateInit(init, WikiCliArguments.IndexTools, appTools: true)?.Code);
    }

    /// <summary>앱 도구를 붙이지 않은 실행은 오늘과 같다: 어떤 MCP 서버도, orandactl 도구도 받지 않는다.</summary>
    [Fact]
    public void Init_without_app_tools_still_rejects_any_server_and_orandactl_tools()
    {
        var connected = new ClaudeSessionStarted(SessionId, null, [new ClaudeMcpServer("orandactl", "connected")], ["Read"]);
        var tool = new ClaudeSessionStarted(SessionId, null, [], ["Read", "mcp__orandactl__search_oranda"]);

        Assert.Equal("wiki_tools_mismatch", WikiClaudeRunner.ValidateInit(connected, WikiCliArguments.IndexTools)?.Code);
        Assert.Equal("wiki_tools_mismatch", WikiClaudeRunner.ValidateInit(tool, WikiCliArguments.IndexTools)?.Code);
        Assert.Null(WikiClaudeRunner.ValidateInit(new ClaudeSessionStarted(SessionId, null, [], ["Read", "ToolSearch"]), WikiCliArguments.IndexTools));
    }

    [Fact]
    public void Registered_as_the_wiki_agent_runner()
    {
        var attribute = typeof(WikiClaudeRunner).GetCustomAttributes(typeof(Oranda.Core.Composition.OrandaServiceAttribute), false)
            .Cast<Oranda.Core.Composition.OrandaServiceAttribute>().Single();
        Assert.Equal(typeof(IWikiAgentRunner), attribute.ServiceType);
        Assert.Single(typeof(WikiClaudeRunner).GetConstructors());
    }

    private WikiRunRequest Request(WikiMode mode, string? resumeId = null, TimeSpan? timeout = null)
        => new(_wiki, mode, "/sample-sql 반품 건수", resumeId, timeout ?? TimeSpan.FromSeconds(30));

    private WikiClaudeRunner NewRunner(string? model = null, string? effort = null, bool cliExists = true, FakeLauncher? launcher = null, string? pathVariable = null, SystemCliRunner? appTools = null)
    {
        var cli = Path.Combine(_dir, "claude");
        return new WikiClaudeRunner(
            new FixedSettings(new AppSettings { Ai = new AiSettings { ExecutablePath = cli, Model = model, Effort = effort } }),
            new AppDataPaths(_data),
            launcher ?? _launcher,
            () => pathVariable,
            path => path == cli && cliExists,
            appTools);
    }

    /// <summary>앱 도구 골격(실행 토큰·다리·orandactl). <paramref name="pipeName"/> 이 null 이면 다리가 닫혀 있다.</summary>
    private SystemCliRunner AppTools(string? pipeName = "bridge-pipe", bool orandactlExists = true)
    {
        var orandactl = Path.Combine(_dir, "orandactl");
        return new SystemCliRunner(_tokens, _gate, new FixedEndpoint(pipeName), new AppDataPaths(_data), orandactl, path => orandactlExists && path == orandactl);
    }

    /// <summary>대화 위키 차례가 넘기는 실행 범위: 허용 수준 「끔」 의 빈 접속에 앱 도구만 연다(AiTuningFlow.OffSession 과 같은 모양).</summary>
    private static AgentSession AppSession() =>
        new(new AgentRunScope(AppRunId, new ConnectionProfile(string.Empty, string.Empty, string.Empty, AiAccess: AiAccessLevel.Off), new AiContext(null, null, AiAccessLevel.Off)) { Assistant = true });

    private static async Task<List<AiEvent>> RunAsync(WikiClaudeRunner runner, WikiRunRequest request)
    {
        var events = new List<AiEvent>();
        await foreach (var aiEvent in runner.RunAsync(request, CancellationToken.None))
        {
            events.Add(aiEvent);
        }

        return events;
    }

    private static async Task<string?> ErrorCodeAsync(WikiClaudeRunner runner, WikiRunRequest request)
        => Assert.IsType<AiError>(Assert.Single(await RunAsync(runner, request))).Code;

    private static string Init(params string[] tools)
        => $$$"""{"type":"system","subtype":"init","session_id":"{{{SessionId}}}","model":"claude-test","mcp_servers":[],"tools":{{{JsonSerializer.Serialize(tools)}}}}""";

    /// <summary>orandactl 서버 하나(상태 <paramref name="status"/>)가 붙은 시작 정보.</summary>
    private static string InitApp(string status, params string[] tools)
        => $$$"""{"type":"system","subtype":"init","session_id":"{{{SessionId}}}","model":"claude-test","mcp_servers":[{"name":"orandactl","status":"{{{status}}}"}],"tools":{{{JsonSerializer.Serialize(tools)}}}}""";

    private static string Assistant(string block)
        => $$"""{"type":"assistant","message":{"role":"assistant","content":[{{block}}]},"session_id":"{{SessionId}}"}""";

    private static string Result(string text)
        => $$$"""{"type":"result","subtype":"success","is_error":false,"session_id":"{{{SessionId}}}","result":{{{JsonSerializer.Serialize(text)}}},"total_cost_usd":0.01,"usage":{"input_tokens":12,"output_tokens":34}}""";

    private static void AssertPair(IReadOnlyList<string> arguments, string name, string value)
    {
        var index = arguments.ToList().IndexOf(name);
        Assert.True(index >= 0, $"{name} 가 없다");
        Assert.Equal(value, arguments[index + 1]);
    }
}
