using System.Text.Json.Nodes;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Sessions;

namespace Oranda.Core.Tests.Ai;

// 앱 안 일반 대화의 앱 도구 6개(설계 2026-12-16 ai-menu-help §3.1, 단추 둘은 2026-12-18 wiki-app-tools-and-buttons C): 켠 실행에만 보이고, 허용 수준·DB 세션 없이 처리자로 간다.
public partial class AgentGateTests
{
    private static readonly string[] AssistantNames =
        [AssistantToolNames.SearchOranda, AssistantToolNames.ReadManual, AssistantToolNames.RunMenuCommand, AssistantToolNames.ChangeSetting,
            AssistantToolNames.ListButtons, AssistantToolNames.PressButton, AssistantOpenNames.OpenWith];

    private const string SearchArgs = """{"query":"락 모니터"}""";

    private sealed class AssistantFixture
    {
        public AssistantFixture(IReadOnlyList<IAssistantToolHandler>? handlers = null, IServiceProvider? services = null)
        {
            Gate = new AgentGate(Source, Inner.Extractor, Inner.Handlers.Values, Inner.Audit, masker: new FakeMasker(), services: services)
            {
                AssistantHandlers = services is null ? handlers ?? Handlers : null,
            };
            Gate.ToolCompleted += (_, e) => Inner.Events.Add(e);
        }

        public GateFixture Inner { get; } = new();

        public NoDatabaseSource Source { get; } = new();

        public List<FakeAssistantHandler> Handlers { get; } = [.. AssistantNames.Select(n => new FakeAssistantHandler(n))];

        public AgentGate Gate { get; }

        public FakeAssistantHandler Handler(string name) => Handlers.Single(h => h.ToolName == name);

        public Task<AgentGateResponse> Call(AgentSession session, string tool, string? json = null, CancellationToken ct = default) =>
            Gate.CallToolAsync(session, tool, json is null ? null : JsonNode.Parse(json), ct);
    }

    /// <summary>앱 도구는 DB 세션을 잡지 않는다: 잡으려 하면 실패한다.</summary>
    private sealed class NoDatabaseSource : IAgentSessionSource
    {
        public int Acquired { get; private set; }

        public AgentSession? Find(string runId) => null;

        public ValueTask<ISession> AcquireDbSessionAsync(AgentSession session, CancellationToken ct)
        {
            Acquired++;
            throw new InvalidOperationException("no database session expected");
        }
    }

    private sealed class FakeAssistantHandler(string toolName) : IAssistantToolHandler
    {
        public string ToolName { get; } = toolName;

        public List<AssistantToolInvocation> Calls { get; } = [];

        public Func<AssistantToolInvocation, CancellationToken, Task<AgentToolOutput>> Respond { get; set; } =
            (_, _) => Task.FromResult(AgentToolOutput.Ok(new JsonObject { ["ok"] = true }));

        public async ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
        {
            Calls.Add(invocation);
            return await Respond(invocation, ct);
        }
    }

    private sealed class HandlerServices(params IAssistantToolHandler[] handlers) : IServiceProvider
    {
        public int Asked { get; private set; }

        public object? GetService(Type serviceType)
        {
            if (serviceType != typeof(IEnumerable<IAssistantToolHandler>))
            {
                return null;
            }

            Asked++;
            return handlers;
        }
    }

    private sealed class BrokenServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => throw new InvalidOperationException("secret composition detail");
    }

    private static AgentSession AssistantSession(AiAccessLevel level = AiAccessLevel.Off, bool external = false) =>
        new(Session(Dev(level)).Run with { Assistant = true, External = external }) { Client = "test-client" };

    // ---------------------------------------------------------------- 목록

    [Fact]
    public void Assistant_tools_are_listed_even_when_access_is_off()
    {
        var fx = new AssistantFixture();
        Assert.Equal([.. AssistantNames, .. RunNames], fx.Gate.ListTools(AssistantSession()).Select(t => t.Name)); // 실행·결과 도구(AgentGateTests.AssistantRun)도 함께
    }

    [Fact]
    public void Assistant_tools_are_added_to_database_tools()
    {
        var fx = new AssistantFixture();
        var database = fx.Gate.ListTools(Session(Dev(AiAccessLevel.Plan))).Select(t => t.Name).ToList();
        Assert.Contains(AgentToolNames.GetIndexInfo, database);

        Assert.Equal([.. database, .. AssistantNames, .. RunNames], fx.Gate.ListTools(AssistantSession(AiAccessLevel.Plan)).Select(t => t.Name));
    }

    [Fact]
    public async Task Assistant_tools_are_hidden_without_the_flag()
    {
        var fx = new AssistantFixture();
        var session = Session(); // 기본 범위, 가장 넓은 수준
        Assert.Empty(fx.Gate.ListTools(session).Select(t => t.Name).Intersect(AssistantNames));
        Assert.Empty(fx.Gate.ListTools(Session(Dev(AiAccessLevel.Off))));

        foreach (var name in AssistantNames)
        {
            AssertDenied(await fx.Call(session, name), AgentErrorCodes.UnknownTool);
        }

        Assert.All(fx.Handlers, h => Assert.Empty(h.Calls));
    }

    [Fact]
    public async Task External_runs_never_get_assistant_tools()
    {
        var fx = new AssistantFixture();
        var session = AssistantSession(AiAccessLevel.QueryRows, external: true);
        Assert.Empty(fx.Gate.ListTools(session).Select(t => t.Name).Intersect(AssistantNames));
        foreach (var name in AssistantNames)
        {
            AssertDenied(await fx.Call(session, name), AgentErrorCodes.UnknownTool);
        }

        Assert.All(fx.Handlers, h => Assert.Empty(h.Calls));

        // 허가로 붙은 밖의 CLI 도 마찬가지다.
        var external = new ExternalFixture(ExtDev());
        Assert.Empty(external.Gate.ListTools(external.Issue.Grant).Select(t => t.Name).Intersect(AssistantNames));
        AssertDenied(await external.Call(AssistantToolNames.SearchOranda, SearchArgs), AgentErrorCodes.UnknownTool);
    }

    // ---------------------------------------------------------------- 호출

    [Theory]
    [InlineData(AiAccessLevel.Off)]
    [InlineData(AiAccessLevel.QueryRows)]
    public async Task Assistant_call_does_not_open_a_database_session(AiAccessLevel level)
    {
        var fx = new AssistantFixture();
        var session = AssistantSession(level);

        var response = await fx.Call(session, AssistantToolNames.SearchOranda, """{"query":"락 모니터","limit":3}""");

        Assert.False(response.Result.IsError, response.Result.Text);
        Assert.Equal(AiToolJudgement.Allowed, response.Judgement);
        Assert.Equal("""{"ok":true}""", response.Result.Text);
        Assert.Equal(0, fx.Source.Acquired);
        var call = Assert.Single(fx.Handler(AssistantToolNames.SearchOranda).Calls);
        Assert.Same(session, call.Session);
        Assert.Equal("락 모니터", (string?)call.Arguments[AssistantFields.Query]);
        Assert.Equal(3, (int)call.Arguments[AssistantFields.Limit]!);
    }

    [Fact]
    public async Task Database_tools_stay_closed_when_access_is_off()
    {
        var fx = new AssistantFixture();
        AssertDenied(await fx.Call(AssistantSession(), AgentToolNames.DescribeObject, """{"object":"TB_ORDER"}"""), AgentErrorCodes.Level);
        Assert.Equal(0, fx.Source.Acquired);
    }

    [Fact]
    public async Task Assistant_call_writes_one_audit_row_and_raises_ToolCompleted()
    {
        var fx = new AssistantFixture();
        fx.Handler(AssistantToolNames.RunMenuCommand).Respond = (_, _) => Task.FromResult(
            AgentToolOutput.Ok(new JsonObject { ["status"] = AssistantStatus.Done }) with { AuditNote = "grade=now" });

        var response = await fx.Call(AssistantSession(), AssistantToolNames.RunMenuCommand, """{"id":"oranda.view.lockMonitor"}""");

        var audit = Assert.Single(fx.Inner.Audit.Entries);
        Assert.Equal(AssistantToolNames.RunMenuCommand, audit.Tool);
        Assert.Equal("id=oranda.view.lockMonitor", audit.Arguments);
        Assert.Equal("run-1", audit.RunId);
        Assert.Equal("test-client", audit.Client);
        Assert.Equal(AiAccessLevel.Off, audit.AccessLevel);
        Assert.Equal(AiToolJudgement.Allowed, audit.Verdict);
        Assert.Equal("grade=now", audit.Reason);
        Assert.Equal(response.Result.Text.Length, audit.ResultChars);

        var activity = Assert.Single(fx.Inner.Events);
        Assert.Equal("run-1", activity.RunId);
        Assert.Equal(AssistantToolNames.RunMenuCommand, activity.ToolName);
        Assert.Equal(AiToolJudgement.Allowed, activity.Judgement);
    }

    // 감사 줄: 사람이 대화에 친 글(비밀번호일 수도 있다)이 모델을 거쳐 인자로 올 수 있으므로 자유 글은 길이만 남긴다.
    [Theory]
    [InlineData(AssistantToolNames.ChangeSetting, """{"key":"editor.fontSize","value":"hunter2"}""", "key=editor.fontSize, value=<7 chars>")]
    [InlineData(AssistantToolNames.ChangeSetting, """{"key":"내 비밀번호 hunter2","value":"14"}""", "key=<14 chars>, value=<2 chars>")]
    [InlineData(AssistantToolNames.SearchOranda, """{"query":"password hunter2","limit":5}""", "query=<16 chars>, limit=5")]
    [InlineData(AssistantToolNames.ReadManual, """{"page":"manual/tools/lock-monitor_2.md","section":"락 보기"}""", "page=manual/tools/lock-monitor_2.md, section=<4 chars>")]
    [InlineData(AssistantToolNames.ReadManual, """{"page":"password: hunter2"}""", "page=<17 chars>")]
    [InlineData(AssistantToolNames.RunMenuCommand, """{"id":"hunter2 hunter2"}""", "id=<15 chars>")]
    [InlineData(AssistantToolNames.RunMenuCommand, """{"id":"oranda.view\n"}""", "id=<12 chars>")]
    public async Task Assistant_audit_row_keeps_ids_and_only_the_length_of_free_text(string tool, string json, string expected)
    {
        var fx = new AssistantFixture();

        var response = await fx.Call(AssistantSession(), tool, json);

        Assert.False(response.Result.IsError, response.Result.Text);
        Assert.Equal(expected, Assert.Single(fx.Inner.Audit.Entries).Arguments);
    }

    [Fact]
    public async Task Assistant_audit_row_does_not_cut_a_long_id_but_logs_its_length()
    {
        var fx = new AssistantFixture();

        await fx.Call(AssistantSession(), AssistantToolNames.RunMenuCommand, $$"""{"id":"{{new string('a', 101)}}"}""");

        Assert.Equal("id=<101 chars>", Assert.Single(fx.Inner.Audit.Entries).Arguments);
    }

    // 거부된 호출의 인자도 감사에 남으므로 형이 틀린 값도 그대로 적지 않는다.
    [Theory]
    [InlineData(AssistantToolNames.ChangeSetting, """{"key":"editor.fontSize","value":271828}""", "key=editor.fontSize, value=<invalid>")]
    [InlineData(AssistantToolNames.ChangeSetting, """{"key":["hunter2"],"value":{"pw":"hunter2"}}""", "key=<invalid>, value=<invalid>")]
    [InlineData(AssistantToolNames.SearchOranda, """{"query":"글꼴","limit":"hunter2"}""", "query=<2 chars>, limit=<invalid>")]
    public async Task Refused_assistant_calls_do_not_leave_their_values_in_the_audit_row(string tool, string json, string expected)
    {
        var fx = new AssistantFixture();

        AssertDenied(await fx.Call(AssistantSession(), tool, json), AgentErrorCodes.InvalidArguments);

        Assert.Equal(expected, Assert.Single(fx.Inner.Audit.Entries).Arguments);
    }

    [Fact]
    public async Task Assistant_audit_row_has_no_literal_masking_mark_because_nothing_was_masked()
    {
        var fx = new AssistantFixture();
        var run = AssistantSession(AiAccessLevel.QueryRows).Run;
        var session = new AgentSession(run with { Literals = new LiteralVault(), Context = run.Context with { LocalAi = true } }) { Client = "test-client" };

        await fx.Call(session, AssistantToolNames.RunMenuCommand, """{"id":"oranda.view.lockMonitor"}""");
        await fx.Call(session, AssistantToolNames.RunMenuCommand, "[]");

        Assert.Equal(["data=local_ai, id=oranda.view.lockMonitor", "data=local_ai"], fx.Inner.Audit.Entries.Select(e => e.Arguments));
    }

    [Fact]
    public async Task Revoked_session_refuses_assistant_tools()
    {
        var fx = new AssistantFixture();
        var session = AssistantSession();

        // 처리자가 도는 동안 폐기되면 결과를 버린다.
        var handler = fx.Handler(AssistantToolNames.SearchOranda);
        handler.Respond = (invocation, _) =>
        {
            invocation.Session.Revoke();
            return Task.FromResult(AgentToolOutput.Ok(new JsonObject { ["late"] = true }));
        };
        AssertDenied(await fx.Call(session, AssistantToolNames.SearchOranda, SearchArgs), AgentErrorCodes.RunRevoked);

        Assert.Empty(fx.Gate.ListTools(session));
        AssertDenied(await fx.Call(session, AssistantToolNames.SearchOranda, SearchArgs), AgentErrorCodes.RunRevoked);
        Assert.Single(handler.Calls);

        // 처리자가 폐기 토큰의 취소로 끝나도 실패가 아니라 폐기로 알린다.
        var waiting = AssistantSession();
        handler.Respond = async (invocation, ct) =>
        {
            invocation.Session.Revoke();
            await Task.Delay(Timeout.Infinite, ct);
            return AgentToolOutput.Ok(new JsonObject());
        };
        AssertDenied(await fx.Call(waiting, AssistantToolNames.SearchOranda, SearchArgs), AgentErrorCodes.RunRevoked);
    }

    [Fact]
    public async Task Canceled_assistant_call_propagates_and_keeps_the_audit_row()
    {
        var fx = new AssistantFixture();
        using var cts = new CancellationTokenSource();
        fx.Handler(AssistantToolNames.SearchOranda).Respond = async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return AgentToolOutput.Ok(new JsonObject());
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fx.Call(AssistantSession(), AssistantToolNames.SearchOranda, SearchArgs, cts.Token));
        Assert.Equal(AgentErrorCodes.Canceled, Assert.Single(fx.Inner.Audit.Entries).Reason);
    }

    [Fact]
    public async Task Assistant_calls_of_one_run_do_not_overlap()
    {
        var fx = new AssistantFixture();
        var counter = new OverlapCounter();
        foreach (var handler in fx.Handlers)
        {
            handler.Respond = async (_, ct) =>
            {
                counter.Enter();
                await Task.Delay(20, ct);
                counter.Leave();
                return AgentToolOutput.Ok(new JsonObject());
            };
        }

        var session = AssistantSession();
        await Task.WhenAll(
            fx.Call(session, AssistantToolNames.SearchOranda, SearchArgs),
            fx.Call(session, AssistantToolNames.ReadManual, """{"page":"editor/run"}"""),
            fx.Call(session, AssistantToolNames.RunMenuCommand, """{"id":"a"}"""));
        Assert.Equal(1, counter.Max);
    }

    // ---------------------------------------------------------------- 실패와 결과

    [Fact]
    public async Task Handler_exception_shows_only_the_type_name()
    {
        var fx = new AssistantFixture();
        fx.Handler(AssistantToolNames.ChangeSetting).Respond = (_, _) => throw new InvalidOperationException("secret detail C:\\Users\\someone\\settings.json");

        // 행 값까지 보이는 수준에서도 예외 글은 내지 않는다(파일 경로·탭 글이 섞일 수 있다).
        var response = await fx.Call(AssistantSession(AiAccessLevel.QueryRows), AssistantToolNames.ChangeSetting, """{"key":"theme","value":"dark"}""");

        Assert.Equal(AiToolJudgement.Failed, response.Judgement);
        Assert.Equal(AgentErrorCodes.ToolException, Code(response));
        Assert.Contains(nameof(InvalidOperationException), response.Result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", response.Result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", response.Result.Text, StringComparison.Ordinal);
        Assert.Equal(AgentErrorCodes.ToolException, Assert.Single(fx.Inner.Audit.Entries).Reason);
    }

    [Fact]
    public async Task Handler_that_cannot_be_created_shows_only_the_type_name()
    {
        var fx = new AssistantFixture(services: new BrokenServices());
        var response = await fx.Call(AssistantSession(AiAccessLevel.QueryRows), AssistantToolNames.SearchOranda, SearchArgs);

        Assert.Equal(AgentErrorCodes.ToolException, Code(response));
        Assert.Contains(nameof(InvalidOperationException), response.Result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", response.Result.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("settings_window_open")]
    [InlineData("settings_read_only")]
    [InlineData("invalid_value")]
    [InlineData("setting_not_found")]
    [InlineData("manual_not_found")]
    public async Task Assistant_error_codes_are_listed_and_count_as_denied(string code)
    {
        Assert.Contains(code, AgentErrorCodes.All);
        Assert.Equal(AgentCliExit.Denied, AgentCliExit.For(code));

        var fx = new AssistantFixture();
        fx.Handler(AssistantToolNames.ChangeSetting).Respond = (_, _) => Task.FromResult(AgentToolOutput.Error(code, "Allowed range is 8..32."));
        var response = await fx.Call(AssistantSession(), AssistantToolNames.ChangeSetting, """{"key":"editor.fontSize","value":"99"}""");

        AssertDenied(response, code);
        Assert.Contains("Allowed range is 8..32.", response.Result.Text, StringComparison.Ordinal); // 앱이 쓴 글은 「끔」 에서도 그대로 보인다
    }

    [Fact]
    public async Task Assistant_error_text_is_cleaned_and_unmarked_errors_are_hidden()
    {
        var fx = new AssistantFixture();
        var handler = fx.Handler(AssistantToolNames.RunMenuCommand);
        const string args = """{"id":"oranda.view.lockMonitor"}""";

        handler.Respond = (_, _) => Task.FromResult(AgentToolOutput.Error(AgentErrorCodes.CommandNotFound, "No such command at 192.0.2.10:1521"));
        var cleaned = await fx.Call(AssistantSession(), AssistantToolNames.RunMenuCommand, args);
        Assert.Equal(AiToolJudgement.Failed, cleaned.Judgement); // 거부로 분류하지 않은 코드
        Assert.Equal(AgentErrorCodes.CommandNotFound, Code(cleaned));
        Assert.Contains("No such command", cleaned.Result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("192.0.2.10", cleaned.Result.Text, StringComparison.Ordinal);

        handler.Respond = (_, _) => Task.FromResult(AgentToolOutput.Error("raw text from somewhere"));
        var hidden = await fx.Call(AssistantSession(AiAccessLevel.QueryRows), AssistantToolNames.RunMenuCommand, args);
        Assert.Equal(AgentErrorCodes.ToolFailed, Code(hidden));
        Assert.DoesNotContain("raw text", hidden.Result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Assistant_result_is_limited_in_size_and_may_hold_json_text()
    {
        var fx = new AssistantFixture();
        var handler = fx.Handler(AssistantToolNames.ReadManual);
        const string args = """{"page":"ai/external-agents"}""";

        // 도움말 본문의 JSON 예시는 행 값이 아니다: 「끔」 에서도 막지 않는다.
        handler.Respond = (_, _) => Task.FromResult(AgentToolOutput.Ok(new JsonObject { ["text"] = """{"rows":[["a"]]}""" }));
        var manual = await fx.Call(AssistantSession(), AssistantToolNames.ReadManual, args);
        Assert.False(manual.Result.IsError, manual.Result.Text);

        handler.Respond = (_, _) => Task.FromResult(AgentToolOutput.Ok(new JsonObject { ["text"] = new string('x', AgentGate.MaxResultChars) }));
        var large = await fx.Call(AssistantSession(), AssistantToolNames.ReadManual, args);
        Assert.Equal(AiToolJudgement.Failed, large.Judgement);
        Assert.Equal(AgentErrorCodes.ResultTooLarge, Code(large));
    }

    // ---------------------------------------------------------------- 인자

    [Fact]
    public async Task Unknown_argument_is_refused_or_dropped_like_other_tools()
    {
        var fx = new AssistantFixture();
        var session = AssistantSession();

        AssertDenied(await fx.Call(session, AssistantToolNames.SearchOranda, """{"query":"락","extra":1}"""), AgentErrorCodes.InvalidArguments);
        AssertDenied(await fx.Call(session, AssistantToolNames.SearchOranda, """{"Query":"락"}"""), AgentErrorCodes.InvalidArguments);
        AssertDenied(await fx.Call(session, AssistantToolNames.SearchOranda), AgentErrorCodes.InvalidArguments);
        AssertDenied(await fx.Call(session, AssistantToolNames.SearchOranda, """{"query":"락","limit":11}"""), AgentErrorCodes.InvalidArguments);
        AssertDenied(await fx.Call(session, AssistantToolNames.SearchOranda, """{"query":"락","limit":0}"""), AgentErrorCodes.InvalidArguments);
        Assert.Empty(fx.Handler(AssistantToolNames.SearchOranda).Calls);

        // 선택 인자의 null 은 「없음」 이다(다른 도구와 같다).
        var ok = await fx.Call(session, AssistantToolNames.ReadManual, """{"page":"editor/run","section":null}""");
        Assert.False(ok.Result.IsError, ok.Result.Text);
        Assert.False(Assert.Single(fx.Handler(AssistantToolNames.ReadManual).Calls).Arguments.ContainsKey(AssistantFields.Section));
    }

    [Fact]
    public async Task Setting_value_is_always_text()
    {
        // 게이트의 인자 검사는 형 하나만 읽는다: 숫자·켬/끔도 글로 받고 처리자가 읽는다.
        var fx = new AssistantFixture();
        AssertDenied(await fx.Call(AssistantSession(), AssistantToolNames.ChangeSetting, """{"key":"editor.fontSize","value":14}"""), AgentErrorCodes.InvalidArguments);
        AssertDenied(await fx.Call(AssistantSession(), AssistantToolNames.ChangeSetting, """{"key":"editor.fontSize","value":null}"""), AgentErrorCodes.InvalidArguments);

        var ok = await fx.Call(AssistantSession(), AssistantToolNames.ChangeSetting, """{"key":"editor.fontSize","value":"14"}""");
        Assert.False(ok.Result.IsError, ok.Result.Text);
        Assert.Equal("14", (string?)Assert.Single(fx.Handler(AssistantToolNames.ChangeSetting).Calls).Arguments[AssistantFields.Value]);
    }

    /// <summary>켜고 끄는 명령의 원하는 상태는 선택 인자이고 on·off 만 받는다. 감사에는 길이만 남는다(값은 처리자가 적는다).</summary>
    [Fact]
    public async Task Wanted_state_of_a_command_is_on_or_off_or_absent()
    {
        var fx = new AssistantFixture();
        AssertDenied(await fx.Call(AssistantSession(), AssistantToolNames.RunMenuCommand, """{"id":"oranda.view.lockMonitor","state":"toggle"}"""), AgentErrorCodes.InvalidArguments);
        AssertDenied(await fx.Call(AssistantSession(), AssistantToolNames.RunMenuCommand, """{"id":"oranda.view.lockMonitor","state":true}"""), AgentErrorCodes.InvalidArguments);
        Assert.Empty(fx.Handler(AssistantToolNames.RunMenuCommand).Calls);

        foreach (var state in new[] { "\"on\"", "\"off\"", "null" })
        {
            var ok = await fx.Call(AssistantSession(), AssistantToolNames.RunMenuCommand, $$"""{"id":"oranda.view.lockMonitor","state":{{state}}}""");
            Assert.False(ok.Result.IsError, ok.Result.Text);
        }

        Assert.Equal(["on", "off", null], fx.Handler(AssistantToolNames.RunMenuCommand).Calls.Select(c => (string?)c.Arguments[AssistantFields.State]));
        Assert.Equal("id=oranda.view.lockMonitor, state=<2 chars>", fx.Inner.Audit.Entries[2].Arguments);
        var tool = AssistantTools.Find(AssistantToolNames.RunMenuCommand)!;
        Assert.Contains(AssistantStatus.Unchanged, tool.Description, StringComparison.Ordinal);
        Assert.Contains(AssistantStatus.NeedsUser, tool.Description, StringComparison.Ordinal);
        Assert.Contains("running", tool.Description, StringComparison.Ordinal); // 끝나지 않은 실행을 「했다」 고 하지 않게
    }

    /// <summary>AI 는 이 설명으로 결과를 읽는다: 켜고 끄는 명령의 상태와, 지금 쓸 수 없는 까닭이 어디 있는지 적혀 있어야 한다.</summary>
    [Fact]
    public void Search_names_the_fields_that_tell_what_is_true_now()
    {
        var description = AssistantTools.Find(AssistantToolNames.SearchOranda)!.Description;
        Assert.Contains("commands (id, menu_path, shortcut, grade, enabled, disabled_reason, state)", description, StringComparison.Ordinal);
        Assert.Contains("settings (key, tab, current, default, allowed, grade, disabled_reason)", description, StringComparison.Ordinal);
        Assert.Contains("manual (page, section, url)", description, StringComparison.Ordinal);
        Assert.Contains("state (on, off or unknown) is there only for a command that switches something", description, StringComparison.Ordinal);
        Assert.Contains("disabled_reason is there only when it cannot be used now", description, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- 정의와 처리자 찾기

    [Fact]
    public void Assistant_tool_definitions_need_no_access_level_and_collide_with_no_other_tool()
    {
        Assert.Equal(AssistantNames, AssistantTools.All.Select(t => t.Name));
        Assert.All(AssistantTools.All, t =>
        {
            Assert.Equal(AiAccessLevel.Off, t.MinimumLevel);
            Assert.Equal(AgentToolHost.App, t.Host);
            Assert.Matches("^[a-z][a-z_]*$", t.Name);
            Assert.Same(t, AssistantTools.Find(t.Name));
            Assert.Null(AppTools.Find(t.Name)); // 외부 목록(기존 12개 포함)과 겹치면 게이트의 스키마 캐시도 섞인다
            Assert.False((bool)JsonNode.Parse(t.InputSchemaJson)!["additionalProperties"]!);
        });
        Assert.Equal(
            [AgentToolSafety.Read, AgentToolSafety.Read, AgentToolSafety.Ui, AgentToolSafety.Confirm, AgentToolSafety.Read, AgentToolSafety.Ui, AgentToolSafety.Ui],
            AssistantTools.All.Select(t => t.Safety));
        Assert.Null(AssistantTools.Find(AgentToolNames.DescribeObject));
    }

    [Fact]
    public async Task Assistant_handlers_come_from_the_services_on_first_use()
    {
        var handler = new FakeAssistantHandler(AssistantToolNames.SearchOranda);
        var services = new HandlerServices(handler);
        var fx = new AssistantFixture(services: services);
        Assert.Equal(0, services.Asked);

        Assert.False((await fx.Call(AssistantSession(), AssistantToolNames.SearchOranda, SearchArgs)).Result.IsError);
        Assert.False((await fx.Call(AssistantSession(), AssistantToolNames.SearchOranda, SearchArgs)).Result.IsError);
        Assert.Equal(2, handler.Calls.Count);
        Assert.Equal(1, services.Asked);

        // 등록하지 않은 도구는 실패로 알린다.
        var missing = await fx.Call(AssistantSession(), AssistantToolNames.ReadManual, """{"page":"editor/run"}""");
        Assert.Equal(AiToolJudgement.Failed, missing.Judgement);
        Assert.Equal(AgentErrorCodes.NotImplemented, Code(missing));
    }

    [Fact]
    public void Two_assistant_handlers_for_one_tool_are_an_assembly_error() =>
        Assert.Throws<ArgumentException>(() => new AssistantFixture(
            [new FakeAssistantHandler(AssistantToolNames.SearchOranda), new FakeAssistantHandler(AssistantToolNames.SearchOranda)]));
}
