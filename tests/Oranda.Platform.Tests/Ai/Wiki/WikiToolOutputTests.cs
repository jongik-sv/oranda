using System.Text.Json;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Settings;
using Oranda.Platform.Ai.Cli;
using Oranda.Platform.Ai.Wiki;
using Oranda.Platform.Storage;
using Oranda.Platform.Tests.Ai.Cli;
using Oranda.Testing;

namespace Oranda.Platform.Tests.Ai.Wiki;

/// <summary>
/// 위키 실행의 도구 결과 발췌(사용자 문제 제보 2026-12-11: 「실패 · 156 자」 만 보였다): 실패한 결과는 끝 쪽 발췌를 싣고, 평범한 결과는 싣지 않는다.
/// 자식에게 넘긴 PATH 를 문제 보고서용으로 읽을 수 있다.
/// </summary>
public sealed class WikiToolOutputTests : IDisposable
{
    private const string SessionId = "11111111-2222-3333-4444-555555555555";

    private readonly TempDirectory _dir = new("oranda-wikioutput-");
    private readonly FakeLauncher _launcher = new();
    private readonly string _data;
    private readonly string _wiki;

    public WikiToolOutputTests()
    {
        _data = Path.Combine(_dir, "data");
        _wiki = Path.Combine(_dir, "example-wiki");
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(_wiki);
    }

    public void Dispose() => _dir.Dispose();

    [Fact]
    public void The_tail_keeps_the_last_lines_and_caps_the_size()
    {
        var lines = Enumerable.Range(1, 100).Select(i => "line " + i).ToList();
        lines.Add("ModuleNotFoundError: No module named 'sqlglot'");
        var tail = AiToolOutput.Tail(string.Join("\r\n", lines))!;

        var kept = tail.Split('\n');
        Assert.Equal(AiToolOutput.CutMark, kept[0]); // 앞을 잘랐다
        Assert.Equal(AiToolOutput.MaxLines + 1, kept.Length);
        Assert.Equal("ModuleNotFoundError: No module named 'sqlglot'", kept[^1]); // 오류는 끝에 있다
        Assert.DoesNotContain("line 1\n", tail, StringComparison.Ordinal);

        var huge = AiToolOutput.Tail(new string('x', 10_000) + "\nTraceback (most recent call last)\nboom")!;
        Assert.True(huge.Length <= AiToolOutput.MaxChars + AiToolOutput.CutMark.Length + 1);
        Assert.EndsWith("boom", huge, StringComparison.Ordinal);

        Assert.Null(AiToolOutput.Tail("  \n "));
        Assert.Equal("plain", AiToolOutput.Tail("\u001b[31mplain\u001b[0m\n"));
    }

    [Fact]
    public async Task A_failed_bash_result_carries_its_output_tail_and_a_plain_result_does_not()
    {
        var error = string.Join('\n', Enumerable.Range(1, 40).Select(i => "  File \"/example/wiki/tools/step" + i + ".py\"")) +
            "\nModuleNotFoundError: No module named 'sqlglot'";
        _launcher.Lines =
        [
            Init("Read", "Grep", "Glob", "Bash", "Write"),
            Assistant("""{"type":"tool_use","id":"call-1","name":"Read","input":{"file_path":"index.md"}}"""),
            ToolResult("call-1", JsonSerializer.Serialize("EMP 테이블 안내"), isError: false),
            Assistant("""{"type":"tool_use","id":"call-2","name":"Bash","input":{"command":"python3 tools/to_sql.py"}}"""),
            ToolResult("call-2", JsonSerializer.Serialize(new[] { new { type = "text", text = "Exit code 1" }, new { type = "text", text = error } }), isError: true),
            Assistant("""{"type":"tool_use","id":"call-3","name":"Bash","input":{"command":"graphify query EMP || true"}}"""),
            ToolResult("call-3", JsonSerializer.Serialize("bash: line 1: graphify: command not found"), isError: false),
            Result("어떻게 진행할까요?"),
        ];

        var events = await RunAsync(NewRunner(), new WikiRunRequest(_wiki, WikiMode.Skill, "/sample-sql 부재료 재고", null, TimeSpan.FromSeconds(30)));
        var results = events.OfType<AiToolResult>().ToList();

        Assert.Equal(3, results.Count);
        Assert.Null(results[0].Output); // 평범한 결과는 싣지 않는다

        var failed = results[1];
        Assert.Equal(AiToolJudgement.Failed, failed.Judgement);
        Assert.NotNull(failed.Output);
        Assert.EndsWith("ModuleNotFoundError: No module named 'sqlglot'", failed.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("step1.py", failed.Output, StringComparison.Ordinal); // 끝 쪽만
        Assert.True(failed.Output!.Split('\n').Length <= AiToolOutput.MaxLines + 1);

        // 실패로 표시되지 않았어도 오류처럼 보이면 싣는다.
        Assert.Equal(AiToolJudgement.Allowed, results[2].Judgement);
        Assert.Equal("bash: line 1: graphify: command not found", results[2].Output);
    }

    [Fact]
    public async Task The_runner_remembers_the_path_it_passed_to_the_child()
    {
        _launcher.Lines = [Init("Read", "Grep", "Glob", "Bash", "Write"), Result("답")];
        var runner = NewRunner();
        Assert.Null(runner.LastChildPath);

        await RunAsync(runner, new WikiRunRequest(_wiki, WikiMode.Skill, "/sample-sql 질문", null, TimeSpan.FromSeconds(30)));

        // 실행 환경에 PATH 를 따로 넣지 않으면 물려받은 이 프로세스의 PATH 에 claude 폴더가 (없을 때만) 맨 뒤에 붙는다.
        var inherited = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var expected = inherited.Split(Path.PathSeparator).Contains(_dir) ? inherited : inherited + Path.PathSeparator + _dir;
        Assert.Equal(expected, runner.LastChildPath);
        Assert.IsAssignableFrom<IWikiRunEnvironment>(runner);
    }

    [Fact]
    public void The_child_path_prefers_an_explicit_path_in_the_launch_environment()
    {
        var sep = Path.PathSeparator; // Windows 는 ';' 이고 폴더 이름도 Path.GetDirectoryName 형태로 비교한다
        var bin = Path.GetDirectoryName("/example/bin/claude")!;
        var tools = Path.GetDirectoryName("/example/tools/claude")!;
        var explicitPath = bin + sep + "/usr/bin";
        var launch = new ClaudeLaunch("/example/bin/claude", [], _wiki, string.Empty, new Dictionary<string, string?> { ["PATH"] = explicitPath });
        Assert.Equal(explicitPath, WikiClaudeRunner.ChildPath(launch)); // claude 폴더가 이미 있어 붙이지 않는다
        var login = "/example/login" + sep + "/usr/bin";
        var based = new ClaudeLaunch("/example/tools/claude", [], _wiki, string.Empty, PathVariable: login);
        Assert.Equal(login + sep + tools, WikiClaudeRunner.ChildPath(based)); // 로그인 셸 PATH 기준값 + 폴더는 뒤에
    }

    private WikiClaudeRunner NewRunner()
    {
        var cli = Path.Combine(_dir, "claude");
        return new WikiClaudeRunner(
            new FixedSettings(new AppSettings { Ai = new AiSettings { ExecutablePath = cli } }),
            new AppDataPaths(_data),
            _launcher,
            () => null,
            path => path == cli);
    }

    private static async Task<List<AiEvent>> RunAsync(WikiClaudeRunner runner, WikiRunRequest request)
    {
        var events = new List<AiEvent>();
        await foreach (var aiEvent in runner.RunAsync(request, CancellationToken.None))
        {
            events.Add(aiEvent);
        }

        return events;
    }

    private static string Init(params string[] tools)
        => $$$"""{"type":"system","subtype":"init","session_id":"{{{SessionId}}}","model":"claude-test","mcp_servers":[],"tools":{{{JsonSerializer.Serialize(tools)}}}}""";

    private static string Assistant(string block)
        => $$"""{"type":"assistant","message":{"role":"assistant","content":[{{block}}]},"session_id":"{{SessionId}}"}""";

    private static string ToolResult(string callId, string contentJson, bool isError)
        => $$$"""{"type":"user","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"{{{callId}}}","content":{{{contentJson}}},"is_error":{{{(isError ? "true" : "false")}}}}]}}""";

    private static string Result(string text)
        => $$$"""{"type":"result","subtype":"success","is_error":false,"session_id":"{{{SessionId}}}","result":{{{JsonSerializer.Serialize(text)}}},"total_cost_usd":0.01,"usage":{"input_tokens":12,"output_tokens":34}}""";
}
