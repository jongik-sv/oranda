using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.ProblemReport;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;
using Oranda.Core.Settings;
using Oranda.Core.Text;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 문제 보고서(AI 대화 → Oranda 개발자에게 보낼 zip): 위키 차례 기록(상한·새 대화에 비움), report.md 의 프롬프트·원답·도구 줄, zip 의 네 파일,
/// 가리기(IPv4·host:port·DESCRIPTION=…·password=…, 접속 프로필의 호스트·사용자), 빼기로 한 부분, 가리는 대화의 가린 글.
/// </summary>
public class ProblemReportTests
{
    private static readonly AiWikiEntry Wiki = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000a1"), "업무 위키", "/tmp/example-wiki", WikiMode.Skill, "nl2sql", WikiAgentKind.ClaudeCode, "hash-1");

    private static readonly Guid ConnectionId = Guid.Parse("44444444-4444-4444-4444-444444444444");

    /// <summary>예시 접속 프로필(호스트·서비스·사용자는 모두 예시 값).</summary>
    private static readonly ConnectionProfile Profile = new("예시 개발", "APP_OWNER", "db01.example.com:1521/ORCLPDB1", Id: ConnectionId, Environment: ConnectionEnvironment.Test);

    private static readonly WikiRunRequest Request = new("/tmp/example-wiki", WikiMode.Skill, "/nl2sql\n부서별 사원 수", null, TimeSpan.FromSeconds(90));

    private sealed class FakeRunner : IWikiAgentRunner
    {
        public List<WikiRunRequest> Requests { get; } = [];

        public Func<WikiRunRequest, IReadOnlyList<AiEvent>> Events { get; set; } = _ => Answer("```sql oranda\nSELECT deptno, COUNT(*) FROM EMP GROUP BY deptno\n```");

        public static IReadOnlyList<AiEvent> Answer(string text, string session = "wiki-sess") =>
        [
            new AiStarted(session), new AiToolCall("c1", "Read", "index.md"), new AiToolResult("c1", "Read", 120, AiToolJudgement.Allowed),
            new AiToolCall("c2", "Grep", "pattern=EMP"), new AiToolResult("c2", "Grep", 0, AiToolJudgement.Failed, "no match"),
            new AiTextDelta(text), new AiUsage(10, 20), new AiFinal(text, null, session),
        ];

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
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

    /// <summary>위키 흐름 + 대화 창(새 탭은 열 수 없는 환경: 「Oranda 가 한 일」 은 안내 한 줄).</summary>
    private sealed class Harness
    {
        public FakeRunner Runner { get; } = new();

        public AiChatViewModel Chat { get; } = new();

        public bool Mask { get; set; }

        public AiTuningFlow Flow { get; }

        public Harness()
        {
            var settings = new AiSettings { Wiki = new AiWikiSettings { Entries = [Wiki] }.WithActive(ConnectionId, Wiki.Id) };
            Flow = new AiTuningFlow(
                new Editor(), new Driver(), Chat, (_, _, _) => { },
                maskRequired: _ => Mask,
                settings: () => settings,
                generalContext: _ => Task.FromResult(new AiGeneralScope(
                    new AiContext("예시 개발", ConnectionEnvironment.Test, AiAccessLevel.Query), Mask, ConnectionId, SqlDocumentActive: false, Dbms: Dbms.Oracle, Schema: "APP_OWNER")),
                confirmText: (_, _) => Task.FromResult(true),
                wikiRunner: Runner,
                wikiConsent: new Consent());
            Chat.SettingsProvider = () => settings;
            Chat.AppLogReader = () => ["Oranda.App Information: 0 : [wiki] editor SQL: other-document", "    DateTime=2026-12-11T03:04:05.0000000Z"];
            Chat.ProblemReportConnectionProvider = _ => Task.FromResult(new ProblemReportConnection("Oracle", "Test", [.. ProblemReportScrubber.SecretsOf(Profile)]));
            Flow.Attach();
        }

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

    private static async IAsyncEnumerable<AiEvent> Events(params AiEvent[] events)
    {
        foreach (var e in events)
        {
            await Task.Yield();
            yield return e;
        }
    }

    private static async Task Drain(IAsyncEnumerable<AiEvent> events)
    {
        await foreach (var _ in events)
        {
        }
    }

    private static Dictionary<string, string> Unzip(byte[] bytes)
    {
        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        });
    }

    private static async Task<Dictionary<string, string>> SaveAsync(ProblemReportViewModel model)
    {
        byte[]? written = null;
        model.PickPath = (name, _) => Task.FromResult<string?>(Path.Combine("/tmp/example-out", name));
        model.WriteFile = (_, bytes, _) =>
        {
            written = bytes;
            return Task.CompletedTask;
        };
        await model.SaveCommand.ExecuteAsync(null);
        Assert.NotNull(written);
        return Unzip(written!);
    }

    // ---- 기록 ----

    [Fact]
    public async Task The_recorder_keeps_the_last_50_turns_and_caps_text_and_tools()
    {
        var log = new ChatProblemLog([], () => DateTime.UtcNow);
        for (var i = 0; i < ChatProblemLog.MaxTurns + 5; i++)
        {
            await Drain(log.Watch(Events(new AiFinal("답 " + i, null, "s")), "질문 " + i, Wiki, Request, masking: false));
        }

        Assert.Equal(ChatProblemLog.MaxTurns, log.WikiTurns.Count);
        Assert.Equal(6, log.WikiTurns[0].Number); // 오래된 다섯 차례는 버렸다
        Assert.Equal("질문 54", log.WikiTurns[^1].Question);

        var longPrompt = new string('x', ChatProblemLog.MaxTextLength + 100);
        var calls = Enumerable.Range(0, ChatProblemLog.MaxToolsPerTurn + 10).Select(i => (AiEvent)new AiToolCall("c" + i, "Read", "a.md")).ToArray();
        await Drain(log.Watch(Events([.. calls, new AiFinal("ok", null, "s")]), "q", Wiki, Request with { Prompt = longPrompt }, masking: false));
        var last = log.WikiTurns[^1];
        Assert.True(last.Prompt.Length < longPrompt.Length);
        Assert.Contains(ProblemReportText.F(ProblemReportText.TurnTruncated, ChatProblemLog.MaxTextLength), last.Prompt);
        Assert.Equal(ChatProblemLog.MaxToolsPerTurn, last.Tools.Count);
    }

    [Fact]
    public async Task Errors_and_stops_are_recorded_with_their_code()
    {
        var log = new ChatProblemLog([], () => DateTime.UtcNow);
        await Drain(log.Watch(Events(new AiStarted("s-1"), new AiTextDelta("부분"), new AiError("위키 실행이 제한 시간(90초) 안에 끝나지 않아 중단했습니다.", "wiki_timeout")), "q", Wiki, Request, false));
        await Drain(log.Watch(Events(new AiStarted("s-2"), new AiTextDelta("멈추기 전")), "q2", Wiki, Request with { ResumeId = "s-1" }, false));

        var (error, stopped) = (log.WikiTurns[0], log.WikiTurns[1]);
        Assert.Equal(WikiTurnOutcome.Error, error.Outcome);
        Assert.Equal("wiki_timeout", error.ErrorCode);
        Assert.Equal("부분", error.RawAnswer);
        Assert.Equal("s-1", error.SessionId);
        Assert.Equal(WikiTurnOutcome.Stopped, stopped.Outcome);
        Assert.Equal("s-1", stopped.ResumeId);
        Assert.Equal("멈추기 전", stopped.RawAnswer);
        Assert.NotNull(stopped.Duration);
    }

    [Fact]
    public async Task A_wiki_turn_is_recorded_from_the_flow_and_a_new_conversation_clears_it()
    {
        var h = new Harness();

        await h.SendAsync("부서별 사원 수");

        var sent = Assert.Single(h.Runner.Requests);
        var turn = Assert.Single(h.Chat.ProblemLog.WikiTurns);
        Assert.Equal(sent.Prompt, turn.Prompt); // 보낸 그대로
        Assert.Null(turn.ResumeId);
        Assert.Equal("wiki-sess", turn.SessionId);
        Assert.Equal(WikiTurnOutcome.Completed, turn.Outcome);
        Assert.Equal("Query", turn.AnswerKind);
        Assert.Contains("SELECT deptno, COUNT(*) FROM EMP", turn.RawAnswer);
        Assert.Equal("Read,Grep", string.Join(",", turn.Tools.Select(t => t.Name)));
        Assert.Equal(AiToolJudgement.Allowed, turn.Tools[0].Result);
        Assert.Contains(AiTuningFlow.WikiNoTabText, turn.Actions); // 새 탭을 열 수 없는 환경
        Assert.Equal(30, turn.InputTokens + turn.OutputTokens);
        Assert.Equal(h.Chat.Entries.Count, h.Chat.ProblemLog.Conversation().Count);

        await h.SendAsync("이어서 직급별로");
        Assert.Equal("wiki-sess", h.Chat.ProblemLog.WikiTurns[^1].ResumeId); // 같은 대화는 세션을 잇는다

        h.Chat.StartNewConversation();
        Assert.Empty(h.Chat.ProblemLog.WikiTurns);
        Assert.Empty(h.Chat.ProblemLog.Conversation());
        h.Chat.ProblemLog.FinishWiki("Query"); // 새 대화 뒤 늦은 마침은 아무것도 되살리지 않는다
        Assert.Empty(h.Chat.ProblemLog.WikiTurns);
    }

    // ---- report.md · zip ----

    [Fact]
    public async Task The_report_has_the_prompt_answer_and_tool_lines_and_the_zip_has_four_files()
    {
        var h = new Harness();
        await h.SendAsync("부서별 사원 수");
        var model = await h.Chat.CreateProblemReportAsync();
        model.Memo = "새 탭이 열리지 않았습니다";

        var files = await SaveAsync(model);

        Assert.Equal(
            new[] { ProblemReportFiles.AppLogName, ProblemReportFiles.ReportName, ProblemReportFiles.ToolsName, ProblemReportFiles.WikiTurnsName },
            files.Keys.Order(StringComparer.Ordinal));
        Assert.Matches(@"^oranda-report-\d{8}-\d{6}\.zip$", model.SuggestedName);
        Assert.Equal(Path.Combine("/tmp/example-out", model.SuggestedName), model.SavedPath);
        Assert.Equal(ProblemReportText.F(ProblemReportText.Saved, model.SavedPath), model.SavedText);

        var report = files[ProblemReportFiles.ReportName];
        Assert.StartsWith("# " + ProblemReportText.ReportHeading, report, StringComparison.Ordinal);
        Assert.Contains("가린 것:", report.Split('\n')[2]); // 맨 위에 가린 것
        Assert.Contains("새 탭이 열리지 않았습니다", report);
        Assert.Contains("/nl2sql", report); // 보낸 프롬프트
        Assert.Contains("SELECT deptno, COUNT(*) FROM EMP GROUP BY deptno", report); // 원답
        Assert.Contains("Read `index.md` → ok", report);
        Assert.Contains("Grep `pattern=EMP` → failed", report);
        Assert.Contains("- " + ProblemReportText.TurnSession + ": wiki-sess", report);
        Assert.Contains("- " + ProblemReportText.TurnAnswerKind + ": Query", report);
        Assert.Contains(AiTuningFlow.WikiNoTabText, report);
        Assert.Contains("**" + ProblemReportText.User + "**: 부서별 사원 수", report);
        Assert.Contains("- " + ProblemReportText.EnvConnection + ": Oracle · Test", report);
        Assert.Contains("업무 위키 · 방식 ① /nl2sql · 에이전트 ClaudeCode · 폴더 /tmp/example-wiki", report);
        Assert.Equal(model.Preview, report); // 미리보기와 같은 글

        Assert.Contains("\"prompt\": \"/nl2sql", files[ProblemReportFiles.WikiTurnsName]);
        Assert.Contains("\"answerKind\": \"Query\"", files[ProblemReportFiles.WikiTurnsName]);
        Assert.Contains("\"name\": \"Grep\"", files[ProblemReportFiles.ToolsName]);
        Assert.Contains("\"result\": \"failed\"", files[ProblemReportFiles.ToolsName]);
        Assert.Contains("[wiki] editor SQL: other-document", files[ProblemReportFiles.AppLogName]);
    }

    /// <summary>앱 명령 확인 카드는 형식 이름이 아니라 무슨 명령이었고 어떻게 끝났는지로 남는다(대화 내용·위키 차례의 「Oranda 가 한 일」).</summary>
    [Fact]
    public async Task The_report_names_the_command_of_an_assistant_card()
    {
        var h = new Harness();
        await h.SendAsync("부서별 사원 수");
        var card = new Oranda.App.Features.Ai.Assistant.Commands.AssistantCommandCard("저장", "파일 > 저장", _ => throw new InvalidOperationException());
        h.Chat.AddCard(card);
        card.DismissCommand.Execute(null);
        h.Chat.ProblemLog.FinishWiki("Query");

        Assert.Contains(h.Chat.ProblemLog.WikiTurns[^1].Actions, a => a.Contains("파일 > 저장", StringComparison.Ordinal));
        var report = (await SaveAsync(await h.Chat.CreateProblemReportAsync()))[ProblemReportFiles.ReportName];
        Assert.Contains("파일 > 저장 · " + card.Status, report, StringComparison.Ordinal);
        Assert.DoesNotContain("AssistantCommandCard", report, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_profile_host_service_and_user_never_appear_even_when_recorded()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("APP_OWNER 스키마의 db01.example.com 에서 찾았습니다. ORCLPDB1 / app_owner\n```sql oranda\nSELECT * FROM APP_OWNER.EMP\n```");
        await h.SendAsync("APP_OWNER 의 EMP 를 db01.example.com:1521/ORCLPDB1 에서 보여줘");
        var model = await h.Chat.CreateProblemReportAsync();

        var files = await SaveAsync(model);

        Assert.Contains("APP_OWNER", h.Chat.ProblemLog.WikiTurns[0].Prompt); // 기록에는 있다(프롬프트의 접속 스키마)
        foreach (var (name, text) in files)
        {
            Assert.DoesNotContain("APP_OWNER", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("db01.example.com", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ORCLPDB1", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(":1521", text, StringComparison.Ordinal);
        }

        Assert.Contains("[가림].EMP", files[ProblemReportFiles.ReportName]);
    }

    [Fact]
    public async Task Unchecked_sections_are_left_out_of_the_report_and_the_zip()
    {
        var h = new Harness();
        await h.SendAsync("부서별 사원 수");
        var model = await h.Chat.CreateProblemReportAsync();
        model.IncludeWikiPrompts = false;
        model.IncludeAppLog = false;
        model.IncludeEnvironment = false;
        model.IncludeConversation = false;

        var files = await SaveAsync(model);

        Assert.Equal(new[] { ProblemReportFiles.ReportName, ProblemReportFiles.ToolsName }, files.Keys.Order(StringComparer.Ordinal));
        var report = files[ProblemReportFiles.ReportName];
        Assert.DoesNotContain("/nl2sql\n", report); // 프롬프트 없음
        Assert.DoesNotContain("**" + ProblemReportText.TurnPrompt + "**", report);
        Assert.DoesNotContain("## " + ProblemReportText.EnvironmentHeading + "\n", report);
        Assert.DoesNotContain("## " + ProblemReportText.ConversationHeading + "\n", report);
        Assert.DoesNotContain("## " + ProblemReportText.AppLogHeading, report);
        Assert.Contains("Read `index.md` → ok", report); // 도구 기록은 남겼다
        Assert.Contains(ProblemReportText.F(ProblemReportText.LeftOut, string.Join(", ", ProblemReportText.Conversation, ProblemReportText.WikiPrompts, ProblemReportText.AppLog, ProblemReportText.Environment)), report);
        Assert.Equal(report, model.Preview);

        model.IncludeWikiTools = false;
        files = await SaveAsync(model);
        Assert.Equal(new[] { ProblemReportFiles.ReportName }, files.Keys);
        Assert.DoesNotContain("## " + ProblemReportText.WikiTurnsHeading, files[ProblemReportFiles.ReportName]);
    }

    [Fact]
    public async Task A_masking_conversation_keeps_the_masked_text_and_hides_bind_values()
    {
        var log = new ChatProblemLog([], () => DateTime.UtcNow);
        var masked = Request with { Prompt = "/nl2sql\n편집기 SQL:\nSELECT ename FROM EMP WHERE sal > :v1 AND deptno = :v2" };
        await Drain(log.Watch(Events(new AiFinal("```sql oranda\nSELECT ename FROM EMP WHERE sal > :v1\n```", null, "s")), "급여 높은 사원", Wiki, masked, masking: true));
        log.WikiTurns[0].Actions.Add("바인드 값을 넣었습니다: FR_DD=20261101, TO_DD=20261130");
        var input = new ProblemReportInput { CreatedAt = DateTimeOffset.UnixEpoch, TimeZone = TimeZoneInfo.Utc, WikiTurns = log.WikiTurns };

        var files = ProblemReportBuilder.Build(input);

        Assert.Contains("SELECT ename FROM EMP WHERE sal > :v1 AND deptno = :v2", files.ReportMd); // 보낸 그대로(가린 SQL)
        Assert.Contains("SELECT ename FROM EMP WHERE sal > :v1", files.WikiTurnsJson);
        Assert.Contains("FR_DD=[가림], TO_DD=[가림]", files.ReportMd);
        Assert.DoesNotContain("20261101", files.ReportMd);
        Assert.DoesNotContain("20261101", files.WikiTurnsJson);
        Assert.Contains(ProblemReportText.MaskingLine, files.ReportMd);
        Assert.Contains("- " + ProblemReportText.TurnMasking + ": " + ProblemReportText.Yes, files.ReportMd);
    }

    [Fact]
    public async Task Wiki_turn_images_are_recorded_as_count_and_sizes_only()
    {
        var log = new ChatProblemLog([], () => DateTime.UtcNow);
        var withImages = Request with { Images = [new AiImageAttachment("image/png", [9, 9, 9]), new AiImageAttachment("image/jpeg", [7, 7])] };
        await Drain(log.Watch(Events(new AiFinal("ok", null, "s")), "이 화면", Wiki, withImages, masking: false));
        var input = new ProblemReportInput { CreatedAt = DateTimeOffset.UnixEpoch, TimeZone = TimeZoneInfo.Utc, WikiTurns = log.WikiTurns };

        var files = ProblemReportBuilder.Build(input);

        Assert.Equal(new long[] { 3, 2 }, log.WikiTurns[0].ImageBytes);
        Assert.Contains("- " + ProblemReportText.TurnImages + ": 2장 (바이트: 3, 2)", files.ReportMd);
        Assert.Contains("\"imageBytes\"", files.WikiTurnsJson);
        Assert.DoesNotContain(Convert.ToBase64String([9, 9, 9]), files.WikiTurnsJson);
    }

    [Fact]
    public async Task Wiki_turn_files_are_recorded_as_names_kinds_and_sizes_only()
    {
        var log = new ChatProblemLog([], () => DateTime.UtcNow);
        var withFiles = Request with { Files = [new AiFileAttachment("query.sql", AiFileKind.Text, 8, Text: "SELECT 'secret-value' FROM dual")] };
        await Drain(log.Watch(Events(new AiFinal("ok", null, "s")), "이 쿼리", Wiki, withFiles, masking: false));
        var input = new ProblemReportInput { CreatedAt = DateTimeOffset.UnixEpoch, TimeZone = TimeZoneInfo.Utc, WikiTurns = log.WikiTurns };

        var files = ProblemReportBuilder.Build(input);

        Assert.Contains("- " + ProblemReportText.TurnFiles + ": query.sql (Text, 8 B)", files.ReportMd);
        Assert.Contains("\"query.sql\"", files.WikiTurnsJson);
        Assert.DoesNotContain("secret-value", files.ReportMd);
        Assert.DoesNotContain("secret-value", files.WikiTurnsJson);
    }

    // ---- 가리기 ----

    [Theory]
    [InlineData("접속 192.0.2.10 이 끊겼습니다", "192.0.2.10")]
    [InlineData("db.example.com:1521/ORCLPDB 로 붙습니다", "db.example.com")]
    [InlineData("localhost:1521 에서", "localhost:1521")]
    [InlineData("192.0.2.10:8629", "192.0.2.10")]
    [InlineData("(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=db.example.com)(PORT=1521))(CONNECT_DATA=(SERVICE_NAME=ORCLPDB)))", "SERVICE_NAME")]
    [InlineData("tns: DESCRIPTION=(ADDRESS=(HOST=h1)) 끝", "h1")]
    [InlineData("User Id=scott;Password=tiger;Data Source=x", "tiger")]
    [InlineData("pwd: tiger 로 접속", "tiger")]
    [InlineData("jdbc:oracle:thin:@//db.example.com:1521/ORCLPDB", "ORCLPDB")]
    [InlineData("sqlplus scott/tiger@db.example.com/ORCLPDB", "tiger")]
    [InlineData("api_key=abc123def456", "abc123def456")]
    [InlineData("Authorization: Bearer abcdefghijklmnop.qrs", "abcdefghijklmnop")]
    public void The_scrubber_removes_addresses_descriptors_and_passwords(string text, string secret)
    {
        var scrubber = new ProblemReportScrubber();

        var result = scrubber.Scrub(text);

        Assert.DoesNotContain(secret, result, StringComparison.Ordinal);
        Assert.Contains("[가림]", result, StringComparison.Ordinal);
        Assert.True(scrubber.Count > 0);
    }

    [Theory]
    [InlineData("DateTime=2026-12-11T03:04:05.1234567Z")]
    [InlineData("SELECT * FROM EMP WHERE deptno = 10")]
    [InlineData("[wiki] editor SQL: other-document")]
    [InlineData("걸린 시간 12.5초 · 1,234 자")]
    [InlineData("WHERE code = :v1 AND x = 'a:b'")]
    public void The_scrubber_leaves_ordinary_text_alone(string text)
    {
        var scrubber = new ProblemReportScrubber();

        Assert.Equal(text, scrubber.Scrub(text));
        Assert.Equal(0, scrubber.Count);
    }

    [Fact]
    public void Profile_secrets_are_masked_case_insensitively_as_whole_words_only()
    {
        var scrubber = new ProblemReportScrubber(ProblemReportScrubber.SecretsOf(Profile));

        Assert.Equal("[가림].EMP · [가림] · [가림]", scrubber.Scrub("app_owner.EMP · ORCLPDB1 · DB01.EXAMPLE.COM"));
        Assert.Equal("APP_OWNERS", scrubber.Scrub("APP_OWNERS")); // 낱말 일부는 두지 않는다
        Assert.DoesNotContain("1521", ProblemReportScrubber.SecretsOf(Profile)); // 숫자만인 조각(포트)은 글자 그대로 가리지 않는다(host:port 모양이 가린다)
    }

    [Fact]
    public void The_environment_keeps_the_version_and_masks_only_literal_secrets()
    {
        var input = new ProblemReportInput
        {
            CreatedAt = DateTimeOffset.UnixEpoch,
            Environment = new ProblemReportEnvironment { AppVersion = "0.1.22.0", Os = "macOS", DotNet = ".NET 10.0.1", UiLanguage = "ko", AiTarget = "Claude Code", Wikis = [Wiki] },
            Secrets = ["APP_OWNER"],
        };

        var report = ProblemReportBuilder.Build(input).ReportMd;

        Assert.Contains("- " + ProblemReportText.EnvVersion + ": 0.1.22.0", report);
        Assert.Contains("- " + ProblemReportText.EnvConnection + ": " + ProblemReportText.EnvNoConnection, report);
        Assert.Contains("/tmp/example-wiki", report); // 위키 폴더는 그대로
    }

    [Fact]
    public void The_environment_names_the_connection_its_wiki_the_conversation_kind_and_the_models()
    {
        // 사용자 문제 제보 2026-12-21: 어느 접속이었고 그 접속에 위키가 켜져 있었는지를 보고서로 알 수 없었다
        var input = new ProblemReportInput
        {
            CreatedAt = DateTimeOffset.UnixEpoch,
            Environment = new ProblemReportEnvironment
            {
                AppVersion = "0.1.42.0", AiTarget = "Claude Code", Model = "opus", Wikis = [Wiki],
                ConnectionDbms = "Oracle", ConnectionEnvironment = "Production", ConnectionName = "APP_OWNER 운영",
                CommandConversation = true, LightModel = "Claude Code · haiku", ChatModel = "자동",
            },
            Secrets = ["APP_OWNER"],
        };

        var report = ProblemReportBuilder.Build(input).ReportMd;

        Assert.Contains("- " + ProblemReportText.EnvConnection + ": Oracle · Production · 「[가림] 운영」", report); // 이름 안의 가릴 값은 가린다
        Assert.Contains("- " + ProblemReportText.EnvConnectionWiki + ": " + ProblemReportText.EnvNoConnectionWiki, report);
        Assert.Contains("- " + ProblemReportText.EnvConversationKind + ": " + ProblemReportText.EnvCommandConversation, report);
        Assert.Contains("- " + ProblemReportText.EnvLightModel + ": Claude Code · haiku", report);
        Assert.Contains("- " + ProblemReportText.EnvChatModel + ": 자동", report);

        var withWiki = ProblemReportBuilder.Build(input with { Environment = input.Environment with { ConnectionWiki = "업무 위키", CommandConversation = false } }).ReportMd;
        Assert.Contains("- " + ProblemReportText.EnvConnectionWiki + ": 업무 위키", withWiki);
        Assert.Contains("- " + ProblemReportText.EnvConversationKind + ": " + ProblemReportText.EnvGeneralConversation, withWiki);
    }

    // ---- 앱 로그 ----

    [Fact]
    public void The_app_log_keeps_wiki_and_error_entries_with_their_continuation_lines()
    {
        string[] lines =
        [
            "Oranda.App Information: 0 : 시작했습니다",
            "    DateTime=2026-12-11T01:00:00.0000000Z",
            "Oranda.App Information: 0 : [wiki] editor SQL: masking",
            "    DateTime=2026-12-11T01:00:01.0000000Z",
            "Oranda.App Error: 0 : 명령 실행 실패: System.InvalidOperationException: 예시",
            "   at Example.Run()",
            "    DateTime=2026-12-11T01:00:02.0000000Z",
            "Oranda.App Information: 0 : 다른 일",
        ];

        var kept = ProblemReportLog.Filter(lines);

        Assert.Equal(lines[2..7], kept);
    }

    [Fact]
    public void Reading_a_log_file_that_is_open_for_writing_works()
    {
        var path = Path.Combine(Path.GetTempPath(), "oranda-problem-report-" + Guid.NewGuid().ToString("N") + ".log");
        try
        {
            using (var writer = new StreamWriter(new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true })
            {
                writer.WriteLine("Oranda.App Warning: 0 : [wiki] 경고");
                Assert.Equal("Oranda.App Warning: 0 : [wiki] 경고", Assert.Single(ProblemReportLog.ReadToday(path)!));
            }

            Assert.Null(ProblemReportLog.ReadToday(path + ".missing"));
        }
        finally
        {
            File.Delete(path);
        }
    }

    // ---- 글 ----

    [Fact]
    public void Every_problem_report_text_has_an_english_entry()
    {
        var texts = typeof(ProblemReportText).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(t => t.Any(c => c is >= '가' and <= '힣'))
            .ToList();

        Assert.True(texts.Count > 40);
        foreach (var text in texts)
        {
            Assert.True(LiteralTranslator.Table.ContainsKey(text), "literals-en 없음: " + text);
        }
    }
}
