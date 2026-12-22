using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Text;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.ProblemReport;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Setup;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;
using Oranda.Core.Settings;
using Oranda.Core.Text;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 위키 실행 문제를 정확히 알리기(사용자 요청 2026-12-11 「사람들에게 정확하게 문제에 대해서 알려줘야해」): 도구 카드의 오류 발췌,
/// 진단 카드(무엇·어디서·누가 고칠 수 있나 + 문제 보고서 단추), 문제 보고서의 도구 출력·진단·「실행 환경」.
/// 예시 값만 쓴다(EMP, /example/wiki, /example/home).
/// </summary>
public class AiWikiDiagnosisTests
{
    private const string Home = "/example/home";

    private static readonly AiWikiEntry Wiki = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000b2"), "예시 위키", "/example/wiki", WikiMode.Skill, "nl2sql", WikiAgentKind.ClaudeCode, "hash-1");

    private static readonly Guid ConnectionId = Guid.Parse("55555555-5555-5555-5555-555555555555");

    private const string PythonCommand = """{"command":"python3 tools/to_sql.py --q EMP","description":"SQL 만들기"}""";

    private static readonly string PythonError = string.Join('\n',
        "Exit code 1",
        "Traceback (most recent call last):",
        "  File \"/example/home/wiki/tools/to_sql.py\", line 3, in <module>",
        "    import sqlglot",
        "ModuleNotFoundError: No module named 'sqlglot'");

    private const string GraphifyError = "bash: line 1: graphify: command not found";

    /// <summary>실제 제보와 같은 모양: 위키 Bash 두 번이 패키지 없음·명령 없음으로 실패하고 위키가 어떻게 할지 되묻는다(SQL 없음).</summary>
    private static IReadOnlyList<AiEvent> RealCase(string answer = "환경 문제로 진행하지 못했습니다. 어떻게 할까요") =>
    [
        new AiStarted("wiki-sess"),
        new AiToolCall("c1", "Read", """{"file_path":"index.md"}"""), new AiToolResult("c1", "Read", 120, AiToolJudgement.Allowed),
        new AiToolCall("c2", "Bash", PythonCommand), new AiToolResult("c2", "Bash", 156, AiToolJudgement.Failed) { Output = PythonError },
        new AiToolCall("c3", "Bash", """{"command":"graphify query EMP"}"""), new AiToolResult("c3", "Bash", 41, AiToolJudgement.Failed) { Output = GraphifyError },
        new AiTextDelta(answer), new AiUsage(10, 20), new AiFinal(answer, null, "wiki-sess"),
    ];

    // ---- 진단 ----

    [Fact]
    public void The_real_case_names_the_missing_package_and_the_missing_command_with_where_they_failed()
    {
        var tools = new List<WikiToolTrace>
        {
            new(1, "Read", """{"file_path":"index.md"}""", AiToolJudgement.Allowed, null),
            new(2, "Bash", PythonCommand, AiToolJudgement.Failed, PythonError),
            new(3, "Bash", """{"command":"graphify query EMP"}""", AiToolJudgement.Failed, GraphifyError),
        };

        var problems = WikiRunDiagnosis.Diagnose(tools, "어떻게 할까요?", null);

        Assert.Equal(2, problems.Count);
        var python = problems[0];
        Assert.Equal((WikiProblemKind.PythonModule, "sqlglot"), (python.Kind, python.Subject));
        Assert.Equal("ModuleNotFoundError: No module named 'sqlglot'", python.ErrorLine);
        Assert.Equal("위키 도구 2번째 단계 · Bash · python3 tools/to_sql.py --q EMP", python.Where);
        Assert.Null(python.PythonPath); // 발췌·명령에 경로가 없다
        var command = problems[1];
        Assert.Equal((WikiProblemKind.CommandNotFound, "graphify"), (command.Kind, command.Subject));
        Assert.Equal(GraphifyError, command.ErrorLine);
        Assert.Contains("3번째 단계 · Bash · graphify query EMP", command.Where, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zsh: command not found: uv", "uv")]
    [InlineData("/bin/sh: graphify: command not found", "graphify")]
    [InlineData("bash: /example/bin/tool: No such file or directory", "/example/bin/tool")]
    [InlineData("'graphify' is not recognized as an internal or external command,", "graphify")]
    public void Command_not_found_variants_name_the_command(string line, string command)
    {
        var problem = Assert.Single(WikiRunDiagnosis.Diagnose([new WikiToolTrace(1, "Bash", "{}", AiToolJudgement.Failed, "Exit code 127\n" + line)], null, null));
        Assert.Equal((WikiProblemKind.CommandNotFound, command), (problem.Kind, problem.Subject));
        Assert.Equal("위키 도구 1번째 단계 · Bash", problem.Where); // 명령이 없으면 도구 이름까지
    }

    [Fact]
    public void The_python_path_shown_in_the_excerpt_goes_into_the_headline()
    {
        const string output = "running /example/brew/bin/python3 tools/to_sql.py\nModuleNotFoundError: No module named 'sqlglot.dialects'";
        var problem = Assert.Single(WikiRunDiagnosis.Diagnose([new WikiToolTrace(1, "Bash", PythonCommand, AiToolJudgement.Failed, output)], null, null));

        Assert.Equal(("sqlglot.dialects", "/example/brew/bin/python3"), (problem.Subject, problem.PythonPath));
        var item = Assert.Single(new WikiDiagnosisCard([problem], null, () => { }).Items);
        Assert.Equal(WikiDiagnosisText.F(WikiDiagnosisText.PythonModuleWithPath, "sqlglot.dialects", "/example/brew/bin/python3"), item.Headline);
        Assert.Equal("누가 고칠 수 있나: " + WikiDiagnosisText.WhoEnvironment, item.Who);
    }

    [Fact]
    public void An_unknown_failure_shows_the_last_failing_tools_error_line()
    {
        var tools = new List<WikiToolTrace>
        {
            new(1, "Bash", """{"command":"make index"}""", AiToolJudgement.Failed, "Exit code 2\nwarning: old cache"),
            new(2, "Bash", """{"command":"tools/check EMP"}""", AiToolJudgement.Failed, "Exit code 2\nError: wiki index is broken\nsee the docs"),
        };

        var problem = Assert.Single(WikiRunDiagnosis.Diagnose(tools, "SQL 을 만들지 못했습니다.", null));

        Assert.Equal(WikiProblemKind.Unknown, problem.Kind);
        Assert.Equal("Error: wiki index is broken", problem.ErrorLine);
        Assert.Contains("2번째 단계 · Bash · tools/check EMP", problem.Where, StringComparison.Ordinal);
    }

    /// <summary>
    /// 앱 도구(orandactl) 호출의 실패는 위키 문제가 아니다(리드 결정 2026-12-18, 설계 wiki-app-tools §B): 이어 실행에 서버가 없어 「없는 도구」 를 받거나 앱 도구가 실패해도
    /// 「위키 실행 문제」 를 내지 않는다. 같은 차례의 위키 도구 실패는 그대로 본다.
    /// </summary>
    [Fact]
    public void Failed_app_tool_calls_are_not_wiki_problems()
    {
        List<WikiToolTrace> appOnly =
        [
            new(1, "run_menu_command", "{}", AiToolJudgement.Failed, "No such tool available: mcp__orandactl__run_menu_command"),
            new(2, "mcp__orandactl__change_setting", "{}", AiToolJudgement.Failed, "Exit code 127\nzsh: command not found: python3"),
        ];
        Assert.Empty(WikiRunDiagnosis.Diagnose(appOnly, "메뉴 보기 > 세션 모니터에서 여세요.", null));

        var mixed = new List<WikiToolTrace>(appOnly) { new(3, "Bash", "tools/check EMP", AiToolJudgement.Failed, "Error: wiki index is broken") };
        var problem = Assert.Single(WikiRunDiagnosis.Diagnose(mixed, null, null));
        Assert.Contains("Bash", problem.Where, StringComparison.Ordinal);

        Assert.True(WikiRunDiagnosis.IsAppTool("search_oranda"));
        Assert.True(WikiRunDiagnosis.IsAppTool("mcp__orandactl__list_buttons"));
        Assert.False(WikiRunDiagnosis.IsAppTool("Bash"));
        Assert.False(WikiRunDiagnosis.IsAppTool("mcp__other__search_oranda"));
    }

    [Fact]
    public void No_failure_means_no_problem()
    {
        var tools = new List<WikiToolTrace> { new(1, "Read", "{}", AiToolJudgement.Allowed, null), new(2, "Grep", "{}", AiToolJudgement.Failed, null) };
        Assert.Empty(WikiRunDiagnosis.Diagnose(tools, "위키에서 관련 테이블을 찾지 못했습니다.", null));

        // Read 결과 안의 오류 같은 글(문서 내용)은 보지 않는다.
        Assert.Empty(WikiRunDiagnosis.Diagnose([new WikiToolTrace(1, "Read", "{}", AiToolJudgement.Allowed, "ModuleNotFoundError: No module named 'x'")], null, null));
    }

    [Fact]
    public void Timeout_and_login_errors_are_named()
    {
        var timeout = Assert.Single(WikiRunDiagnosis.Diagnose([], null, new AiError("위키 실행이 제한 시간(90초) 안에 끝나지 않아 중단했습니다.", "wiki_timeout")));
        Assert.Equal(WikiProblemKind.Timeout, timeout.Kind);
        Assert.Equal(WikiDiagnosisText.WhereRun, timeout.Where);

        var login = Assert.Single(WikiRunDiagnosis.Diagnose([], null, new AiError("Not logged in · Please run /login", AiSetupErrorCodes.CliNotLoggedIn)));
        Assert.Equal(WikiProblemKind.NotLoggedIn, login.Kind);

        var other = Assert.Single(WikiRunDiagnosis.Diagnose([], null, new AiError("claude 실행 오류\n자세히", "cli_error")));
        Assert.Equal((WikiProblemKind.Unknown, "claude 실행 오류"), (other.Kind, other.ErrorLine));

        var missing = Assert.Single(WikiRunDiagnosis.Diagnose([], null, new AiError("claude 실행 파일을 찾지 못했습니다.", "cli_not_found")));
        Assert.Equal((WikiProblemKind.CommandNotFound, "claude"), (missing.Kind, missing.Subject));
    }

    [Fact]
    public void The_card_restores_placeholders_for_display_but_the_report_lines_keep_them()
    {
        var vault = new LiteralVault();
        var placeholder = vault.Add("'SECRET-X'");
        var problem = new WikiProblem(WikiProblemKind.Unknown, string.Empty, "Error: no rows for " + placeholder, "위키 도구 1번째 단계 · Bash");

        var card = new WikiDiagnosisCard([problem], vault, () => { });

        Assert.Equal("무엇: Error: no rows for 'SECRET-X'", card.Items[0].What);
        Assert.Contains(placeholder, card.ReportLines[0], StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-X", card.ReportLines[0], StringComparison.Ordinal);
    }

    // ---- 도구 카드 ----

    [Fact]
    public void A_failed_tool_card_shows_its_output_restored_for_display_and_the_error_line()
    {
        var vault = new LiteralVault();
        var placeholder = vault.Add("'SECRET-X'");
        var vm = new AiChatViewModel();
        vm.BeginTurn("부재료 재고");
        vm.DisplayVault = vault;
        vm.Apply(new AiToolCall("c1", "Bash", """{"command":"python3 run.py"}"""));
        vm.Apply(new AiToolResult("c1", "Bash", 80, AiToolJudgement.Failed) { Output = "query " + placeholder + "\nModuleNotFoundError: No module named 'sqlglot'" });
        vm.DisplayVault = null;

        var card = vm.Entries.OfType<ChatToolEntry>().Single();
        Assert.Contains(placeholder, card.Output, StringComparison.Ordinal); // 받은 그대로 둔다
        Assert.Contains("query 'SECRET-X'", card.DisplayOutput, StringComparison.Ordinal); // 화면만 되돌린다
        Assert.Contains("output:", card.Details, StringComparison.Ordinal);
        Assert.Contains("'SECRET-X'", card.Details, StringComparison.Ordinal);
        Assert.Equal("ModuleNotFoundError: No module named 'sqlglot'", card.Reason); // 「실패 · 156 자」 만이 아니다

        // 결과 사건만 온 카드(부름을 못 받은 경우)도 발췌를 싣는다.
        vm.Apply(new AiToolResult("c2", "Bash", 10, AiToolJudgement.Failed) { Output = GraphifyError });
        Assert.Equal(GraphifyError, vm.Entries.OfType<ChatToolEntry>().Last().Output);
    }

    // ---- 위키 흐름 ----

    [Fact]
    public async Task A_no_sql_answer_after_environment_failures_gets_one_diagnosis_card_instead_of_the_bare_note()
    {
        var h = new Harness();
        h.Runner.Events = _ => RealCase("SQL 을 만들지 못했습니다.");

        await h.SendAsync("부재료 실시간 재고");

        Assert.DoesNotContain(AiTuningFlow.WikiNoSqlText, h.Texts);
        var card = Assert.Single(h.Cards);
        Assert.Equal(2, card.Items.Count);
        Assert.Equal(WikiDiagnosisText.F(WikiDiagnosisText.PythonModule, "sqlglot"), card.Items[0].Headline);
        Assert.Equal("무엇: ModuleNotFoundError: No module named 'sqlglot'", card.Items[0].What);
        Assert.Equal("어디서: 위키 도구 2번째 단계 · Bash · python3 tools/to_sql.py --q EMP", card.Items[0].Where);
        Assert.Equal(WikiDiagnosisText.F(WikiDiagnosisText.CommandNotFound, "graphify"), card.Items[1].Headline);

        // 「문제 보고서 저장…」 단추는 대화 창에 보고서 창을 열어 달라고 알린다.
        var requested = 0;
        h.Chat.ProblemReportRequested += (_, _) => requested++;
        Assert.True(card.OpenReportCommand.CanExecute(null));
        card.OpenReportCommand.Execute(null);
        Assert.Equal(1, requested);

        // 문제 보고서 기록에 진단 줄이 남는다.
        var turn = h.Chat.ProblemLog.WikiTurns[^1];
        Assert.Equal(2, turn.Diagnosis.Count);
        Assert.Contains("sqlglot", turn.Diagnosis[0], StringComparison.Ordinal);
        Assert.Equal(PythonError, turn.Tools.Single(t => t.CallId == "c2").Output);
    }

    [Fact]
    public async Task A_question_back_after_failures_keeps_the_question_note_and_adds_the_card()
    {
        var h = new Harness();
        h.Runner.Events = _ => RealCase("환경 문제가 있습니다. 어떻게 진행할까요?");

        await h.SendAsync("부재료 실시간 재고");

        Assert.Contains(AiTuningFlow.WikiQuestionText, h.Texts);
        Assert.Single(h.Cards);
    }

    [Fact]
    public async Task A_no_sql_answer_without_failures_keeps_the_old_note()
    {
        var h = new Harness();
        const string answer = "위키에서 관련 테이블을 찾지 못했습니다.";
        h.Runner.Events = _ => [new AiStarted("s"), new AiToolCall("c1", "Read", "{}"), new AiToolResult("c1", "Read", 10, AiToolJudgement.Allowed), new AiFinal(answer, null, "s")];

        await h.SendAsync("EMP 조회해줘");

        Assert.Contains(AiTuningFlow.WikiNoSqlText, h.Texts);
        Assert.Empty(h.Cards);
    }

    [Fact]
    public async Task A_timeout_gets_a_diagnosis_card_too()
    {
        var h = new Harness();
        h.Runner.Events = _ =>
        [
            new AiStarted("s"),
            new AiToolCall("c1", "Bash", """{"command":"graphify query EMP"}"""), new AiToolResult("c1", "Bash", 41, AiToolJudgement.Failed) { Output = GraphifyError },
            new AiError("위키 실행이 제한 시간(90초) 안에 끝나지 않아 중단했습니다.", "wiki_timeout"),
        ];

        await h.SendAsync("EMP 조회해줘");

        var card = Assert.Single(h.Cards);
        Assert.Equal([WikiProblemKind.CommandNotFound, WikiProblemKind.Timeout], card.Problems.Select(p => p.Kind));
        Assert.Equal(2, h.Chat.ProblemLog.WikiTurns[^1].Diagnosis.Count);
    }

    // ---- 문제 보고서 ----

    [Fact]
    public async Task The_report_has_scrubbed_tool_outputs_the_diagnosis_and_the_runtime_environment_with_home_as_tilde()
    {
        var h = new Harness();
        var sep = System.IO.Path.PathSeparator; // Windows 는 ';', 명령 위치는 Path.Combine 으로 만든다
        var brewPython = System.IO.Path.Combine("/example/brew/bin", "python3");
        var homeClaude = System.IO.Path.Combine(Home + "/.local/bin", "claude");
        h.Runner.ChildPath = Home + "/.local/bin" + sep + "/example/brew/bin" + sep + "/usr/bin";
        var output = PythonError + "\nconnect 10.1.2.3 failed for " + Home + "/wiki";
        h.Runner.Events = _ =>
        [
            new AiStarted("wiki-sess"),
            new AiToolCall("c2", "Bash", PythonCommand), new AiToolResult("c2", "Bash", 156, AiToolJudgement.Failed) { Output = output },
            new AiFinal("SQL 을 만들지 못했습니다.", null, "wiki-sess"),
        ];
        h.Chat.HomeFolderReader = () => Home;
        h.Chat.RuntimeReader = child => ProblemReportRuntime.Capture(
            child,
            isExecutable: p => p == brewPython || p == System.IO.Path.Combine("/usr/bin", "python3") || p == homeClaude,
            directoryExists: p => p != "/example/brew/bin",
            appFolder: "/Applications/Oranda.app/Contents/MacOS/",
            terminal: false,
            variable: name => name == "PYTHONIOENCODING" ? "cp949" : null);

        await h.SendAsync("부재료 실시간 재고");
        var files = await SaveAsync(await h.Chat.CreateProblemReportAsync());
        var report = files[ProblemReportFiles.ReportName];

        // 도구 출력: 가리고 홈은 ~ 로.
        Assert.Contains(ProblemReportText.TurnToolOutput, report, StringComparison.Ordinal);
        Assert.Contains("ModuleNotFoundError: No module named 'sqlglot'", report, StringComparison.Ordinal);
        Assert.Contains("~/wiki/tools/to_sql.py", report, StringComparison.Ordinal);
        Assert.DoesNotContain("10.1.2.3", report, StringComparison.Ordinal);
        Assert.DoesNotContain(Home, report, StringComparison.Ordinal);

        // 진단 줄.
        Assert.Contains("- " + ProblemReportText.TurnDiagnosis + ": " + WikiDiagnosisText.F(WikiDiagnosisText.PythonModule, "sqlglot"), report, StringComparison.Ordinal);

        // 실행 환경: 위키 실행이 넘긴 PATH, 항목마다(홈은 ~), 명령 위치, 시작 방식.
        Assert.Contains("## " + ProblemReportText.RuntimeHeading, report, StringComparison.Ordinal);
        Assert.Contains(ProblemReportText.RuntimeFromWiki, report, StringComparison.Ordinal);
        Assert.Contains("  - ~/.local/bin\n", report.Replace("\r\n", "\n", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("  - /example/brew/bin " + ProblemReportText.RuntimeMissingFolder, report, StringComparison.Ordinal);
        Assert.Contains("  - python3: " + brewPython, report, StringComparison.Ordinal); // PATH 앞 항목이 이긴다
        Assert.Contains("  - graphify: " + ProblemReportText.RuntimeNotFound, report, StringComparison.Ordinal);
        Assert.Contains("  - claude: ~" + homeClaude[Home.Length..], report, StringComparison.Ordinal);
        Assert.Contains(ProblemReportText.LaunchApplications + " · " + ProblemReportText.LaunchNoTerminal, report, StringComparison.Ordinal);

        // Python 인코딩: 사용자가 정하지 않은 것은 Oranda 가 넣은 UTF-8, 정한 것은 그 값 그대로(위키 실행기와 같은 규칙).
        Assert.Contains("- " + ProblemReportText.RuntimePythonEncoding + ":", report, StringComparison.Ordinal);
        Assert.Contains("  - PYTHONUTF8=1 (" + ProblemReportText.RuntimeVariableAdded + ")", report, StringComparison.Ordinal);
        Assert.Contains("  - PYTHONIOENCODING=cp949 (" + ProblemReportText.RuntimeVariableInherited + ")", report, StringComparison.Ordinal);

        // json 에도.
        Assert.Contains("\"output\":", files[ProblemReportFiles.ToolsName], StringComparison.Ordinal);
        Assert.Contains("~/wiki", files[ProblemReportFiles.ToolsName], StringComparison.Ordinal);
        Assert.Contains("\"diagnosis\":", files[ProblemReportFiles.WikiTurnsName], StringComparison.Ordinal);
        Assert.DoesNotContain(Home, files[ProblemReportFiles.ToolsName] + files[ProblemReportFiles.WikiTurnsName], StringComparison.Ordinal);
    }

    [Fact]
    public void Home_becomes_tilde_only_at_a_path_boundary()
    {
        Assert.Equal("~/a and /example/homeX/b and ~", ProblemReportRuntime.Tilde("/example/home/a and /example/homeX/b and /example/home", Home));
        Assert.Equal("/x", ProblemReportRuntime.Tilde("/x", "/"));
    }

    [Fact]
    public void Every_new_diagnosis_text_has_an_english_entry()
    {
        string[] runtime = [ProblemReportText.RuntimePythonEncoding, ProblemReportText.RuntimeVariableInherited, ProblemReportText.RuntimeVariableAdded];
        foreach (var text in WikiDiagnosisText.All.Append("문제 보고서 저장…").Concat(runtime))
        {
            Assert.True(LiteralTranslator.Table.ContainsKey(text), "literals-en 없음: " + text);
        }
    }

    // ---- 도움 ----

    private sealed class FakeRunner : IWikiAgentRunner, IWikiRunEnvironment
    {
        public Func<WikiRunRequest, IReadOnlyList<AiEvent>> Events { get; set; } = _ => [new AiFinal("```sql oranda\nSELECT 1 FROM dual\n```", null, "s")];

        public string? ChildPath { get; set; }

        public string? LastChildPath { get; private set; }

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            LastChildPath = ChildPath;
            foreach (var e in Events(request))
            {
                await Task.Yield();
                yield return e;
            }
        }
    }

    private sealed class Consent : IWikiConsentGate
    {
        public Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct) => Task.FromResult(true);
    }

    private sealed class Editor : IEditorContext
    {
        public EditorSnapshot? GetActiveDocument() => null;

        public SqlStatement? GetCurrentStatement() => null;

        public Task<bool> ProposeEditAsync(TextEdit edit, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class Driver : IAiDriver
    {
        public AiDriverCapabilities Capabilities { get; } = new(false, true, true, false, false, true);

        public async IAsyncEnumerable<AiEvent> RunAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return new AiFinal("일반 답", null, "general-1");
        }
    }

    private sealed class Harness
    {
        public FakeRunner Runner { get; } = new();

        public AiChatViewModel Chat { get; } = new();

        public AiTuningFlow Flow { get; }

        public Harness()
        {
            var settings = new AiSettings { Wiki = new AiWikiSettings { Entries = [Wiki] }.WithActive(ConnectionId, Wiki.Id) };
            Flow = new AiTuningFlow(
                new Editor(), new Driver(), Chat, (_, _, _) => { },
                maskRequired: _ => false,
                settings: () => settings,
                generalContext: _ => Task.FromResult(new AiGeneralScope(
                    new AiContext("예시 개발", ConnectionEnvironment.Test, AiAccessLevel.Query), false, ConnectionId, SqlDocumentActive: false, Dbms: Dbms.Oracle, Schema: "APP_OWNER")),
                confirmText: (_, _) => Task.FromResult(true),
                wikiRunner: Runner,
                wikiConsent: new Consent());
            Chat.SettingsProvider = () => settings;
            Chat.AppLogReader = () => [];
            Flow.Attach();
        }

        public IEnumerable<string> Texts => Chat.Entries.OfType<ChatAssistantEntry>().Select(e => e.Text);

        public IEnumerable<WikiDiagnosisCard> Cards => Chat.Entries.OfType<ChatCardEntry>().Select(e => e.Card).OfType<WikiDiagnosisCard>();

        public async Task SendAsync(string text)
        {
            Chat.Draft = text;
            Chat.SendCommand.Execute(null);
            await Task.Delay(10);
            while (Chat.IsRunning || Flow.IsRunning || Chat.IsBusy)
            {
                await Task.Delay(5);
            }

            await Task.Delay(20);
        }
    }

    private static async Task<Dictionary<string, string>> SaveAsync(ProblemReportViewModel model)
    {
        byte[]? written = null;
        model.PickPath = (name, _) => Task.FromResult<string?>(Path.Combine("/example/out", name));
        model.WriteFile = (_, bytes, _) =>
        {
            written = bytes;
            return Task.CompletedTask;
        };
        await model.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(written);
        using var zip = new ZipArchive(new MemoryStream(written!), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        });
    }
}
