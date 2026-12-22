using System.Text.Json.Nodes;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;

namespace Oranda.Core.Tests.Ai;

// 앱 안 일반 대화의 실행·결과 도구(AssistantRunTools, 사용자 결정 2026-12-21): 켠 실행에만 보이고, 세션이 아니라 대화의 범위(IAssistantRunScopes)로 처리한다.
// 대화 접속의 수준이 끔이면 거부, 자리표시는 대화 사전으로 되돌리고, 사전에 없는 자리표시는 거부한다.
public partial class AgentGateTests
{
    private static readonly string[] RunNames =
        [AppToolNames.NewTab, AppToolNames.CheckSql, AppToolNames.FormatSql, AppToolNames.ProposeEdit, AppToolNames.GetBinds, AppToolNames.SetBinds, AppToolNames.RunTab, AppToolNames.ExportResult, AppToolNames.GetResult, AppToolNames.GetHistory, AssistantRunTools.OpenHistory, AppToolNames.GetLastError];

    private sealed class RunScopes : IAssistantRunScopes
    {
        public Dictionary<string, AssistantRunScope> Scopes { get; } = [];

        public ValueTask<AssistantRunScope?> FindAsync(string runId, CancellationToken ct) =>
            ValueTask.FromResult(Scopes.TryGetValue(runId, out var scope) ? scope : null);
    }

    private sealed class RunFixture
    {
        public RunFixture()
        {
            Gate = new AgentGate(Source, Inner.Extractor, Inner.Handlers.Values, Inner.Audit, masker: new FakeMasker())
            {
                AssistantHandlers = Handlers,
                AssistantRunScopes = Scopes,
            };
        }

        public GateFixture Inner { get; } = new();

        public NoDatabaseSource Source { get; } = new();

        public RunScopes Scopes { get; } = new();

        public List<FakeAssistantHandler> Handlers { get; } = [.. RunNames.Select(n => new FakeAssistantHandler(n))];

        public AgentGate Gate { get; }

        public FakeAssistantHandler Handler(string name) => Handlers.Single(h => h.ToolName == name);

        /// <summary>대화(일반 대화의 빈 세션: 수준 끔·문장 없음)와 그 대화의 범위.</summary>
        public AgentSession Chat(ConnectionProfile? profile, LiteralVault? literals = null, bool mask = false, bool local = false)
        {
            var session = AssistantSession(AiAccessLevel.Off);
            Scopes.Scopes[session.RunId] = new AssistantRunScope(AssistantRunPolicy.GrantFor(session.RunId, profile, local), literals, mask);
            return session;
        }

        public Task<AgentGateResponse> Call(AgentSession session, string tool, string json) =>
            Gate.CallToolAsync(session, tool, JsonNode.Parse(json), CancellationToken.None);
    }

    /// <summary>
    /// 기능 9(테스트 데이터)의 구조 읽기, 사용자 결정 2026-12-21: 일반 대화의 describe_object 는 접속 전체의 표·뷰를 이름으로 읽는다(외부 허가의 Metadata 와 같은 규칙).
    /// 없는 객체는 그대로 scope 거부이고, 다른 DB 도구(통계·인덱스)와 튜닝·외부 실행은 문장 범위 그대로다.
    /// </summary>
    [Fact]
    public async Task General_chat_describes_any_table_of_the_connection_but_other_tools_keep_the_statement_scope()
    {
        var fx = new GateFixture();
        var chat = AssistantSession(AiAccessLevel.Plan);

        Assert.False((await Call(fx, chat, AgentToolNames.DescribeObject, """{"object":"TB_ORDER"}""")).Result.IsError);
        Assert.False((await Call(fx, chat, AgentToolNames.DescribeObject, """{"object":"APP.TB_CUST"}""")).Result.IsError);
        var outside = await Call(fx, chat, AgentToolNames.DescribeObject, """{"object":"HR.SALARY"}""");
        Assert.False(outside.Result.IsError, outside.Result.Text); // 문장 밖 표도 읽는다
        Assert.Equal("HR.SALARY", (string?)fx.Handlers[AgentToolNames.DescribeObject].Calls[^1].Arguments["object"]);
        AssertDenied(await Call(fx, chat, AgentToolNames.DescribeObject, """{"object":"APP.NO_SUCH_TABLE"}"""), "scope");

        AssertDenied(await Call(fx, chat, AgentToolNames.GetTableStats, """{"table":"HR.SALARY"}"""), "scope");
        AssertDenied(await Call(fx, chat, AgentToolNames.GetIndexInfo, """{"table":"HR.SALARY"}"""), "scope");
        AssertDenied(await Call(fx, Session(), AgentToolNames.DescribeObject, """{"object":"HR.SALARY"}"""), "scope"); // 튜닝 실행
        AssertDenied(await Call(fx, AssistantSession(AiAccessLevel.Plan, external: true), AgentToolNames.DescribeObject, """{"object":"HR.SALARY"}"""), "scope"); // 외부 실행 표지
        Assert.Equal(3, fx.Handlers[AgentToolNames.DescribeObject].Calls.Count);
    }

    private static AgentSession EmptyTabChat(AiAccessLevel level)
    {
        var run = AssistantSession(level).Run;
        return new AgentSession(run with { Context = run.Context with { StatementText = null, DescribeOnly = true } }) { Client = "test-client" };
    }

    /// <summary>
    /// 사용자 결정 2026-12-21: 활성 SQL 탭에 문장이 없는 일반 대화(AiContext.DescribeOnly)는 DB 도구 중 describe_object 만 열리고 접속의 어느 표든 읽는다.
    /// 다른 DB 도구는 목록에 없고 불러도 DB 세션을 얻기 전에 no_statement 로 거부된다. 허용 수준이 끔이면 describe_object 도 없다.
    /// </summary>
    [Fact]
    public async Task A_general_chat_without_a_statement_lists_and_runs_only_describe_object()
    {
        var fx = new GateFixture();
        var empty = EmptyTabChat(AiAccessLevel.Metadata);

        Assert.Equal([AgentToolNames.DescribeObject], fx.Gate.ListTools(empty).Select(t => t.Name).Except(AssistantNames).Except(RunNames));
        Assert.False((await Call(fx, empty, AgentToolNames.DescribeObject, """{"object":"TB_ORDER"}""")).Result.IsError);
        var outside = await Call(fx, empty, AgentToolNames.DescribeObject, """{"object":"HR.SALARY"}""");
        Assert.False(outside.Result.IsError, outside.Result.Text);
        AssertDenied(await Call(fx, empty, AgentToolNames.DescribeObject, """{"object":"APP.NO_SUCH_TABLE"}"""), "scope");

        var plan = EmptyTabChat(AiAccessLevel.Plan);
        AssertDenied(await Call(fx, plan, AgentToolNames.GetTableStats, """{"table":"TB_ORDER"}"""), "no_statement");
        AssertDenied(await Call(fx, plan, AgentToolNames.ExplainPlan, """{"sql":"SELECT * FROM TB_ORDER"}"""), "no_statement");
        AssertDenied(await Call(fx, plan, AgentToolNames.GetTuningContext, "{}"), "no_statement");
        Assert.Empty(fx.Handlers[AgentToolNames.GetTableStats].Calls);
        Assert.Empty(fx.Handlers[AgentToolNames.ExplainPlan].Calls);
        Assert.Empty(fx.Extractor.AnalyzedTexts); // 문장 검사까지 가지 않는다(거부는 DB 세션을 얻기 전이다)
        Assert.Equal([AgentToolNames.DescribeObject], fx.Gate.ListTools(plan).Select(t => t.Name).Except(AssistantNames).Except(RunNames));

        var off = EmptyTabChat(AiAccessLevel.Off);
        Assert.Empty(fx.Gate.ListTools(off).Select(t => t.Name).Except(AssistantNames).Except(RunNames));
        AssertDenied(await Call(fx, off, AgentToolNames.DescribeObject, """{"object":"TB_ORDER"}"""), "level");
        Assert.Equal(2, fx.Handlers[AgentToolNames.DescribeObject].Calls.Count);

        // 앱 도구(메뉴·설정·도움말)와 실행·결과 도구는 문장 없는 대화에서도 그대로 열리고 no_statement 로 막히지 않는다(「다크 모드로 바꿔줘」).
        var app = new AssistantFixture();
        Assert.Subset(app.Gate.ListTools(plan).Select(t => t.Name).ToHashSet(), AssistantNames.ToHashSet());
        Assert.False((await app.Call(plan, AssistantToolNames.SearchOranda, SearchArgs)).Result.IsError);
        Assert.Single(app.Handler(AssistantToolNames.SearchOranda).Calls);

        var run = new RunFixture();
        var dev = Dev(AiAccessLevel.Plan);
        run.Scopes.Scopes[plan.RunId] = new AssistantRunScope(AssistantRunPolicy.GrantFor(plan.RunId, dev, false), null, false);
        run.Handler(AppToolNames.RunTab).Respond = (_, _) => Task.FromResult(AgentToolOutput.Ok(new JsonObject { ["status"] = "needs_user" }) with { ProfileId = dev.Id });
        Assert.Subset(run.Gate.ListTools(plan).Select(t => t.Name).ToHashSet(), RunNames.ToHashSet());
        var runTab = await run.Call(plan, AppToolNames.RunTab, """{"range":"document"}""");
        Assert.False(runTab.Result.IsError, runTab.Result.Text);
        Assert.Single(run.Handler(AppToolNames.RunTab).Calls);
    }

    /// <summary>
    /// 실행한 SQL 글 규칙 하나(사용자 결정 2026-12-22 「SQL 은 빼지 말자」): 환경과 상관없이 보낸다. 가려야 하는 대화면 가릴 수 있을 때만(가려서) 보내고, 못 가리면 뺀다.
    /// </summary>
    [Theory]
    [InlineData(false, false, true)] // 가리지 않는 대화(개발·가림 끔, 로컬 AI): 원문
    [InlineData(false, true, true)]
    [InlineData(true, true, true)] // 운영·가림 켬 + 사전·가리개 있음: 가린 글
    [InlineData(true, false, false)] // 가려야 하는데 못 가림: 뺀다(닫힌 쪽)
    public void Run_sql_text_is_sent_masked_and_left_out_only_when_it_cannot_be_masked(bool masksLiterals, bool canMask, bool expected) =>
        Assert.Equal(expected, AssistantRunPolicy.SendsRunSqlText(masksLiterals, canMask));

    /// <summary>운영 규칙 하나(통합 2026-12-21): 운영 + 클라우드 모델만 Query 로 줄이고, 로컬 모델·개발·낮은 수준은 그대로.</summary>
    [Theory]
    [InlineData(ConnectionEnvironment.Production, AiAccessLevel.QueryRows, false, AiAccessLevel.Query)]
    [InlineData(ConnectionEnvironment.Production, AiAccessLevel.QueryRows, true, AiAccessLevel.QueryRows)]
    [InlineData(ConnectionEnvironment.Production, AiAccessLevel.Plan, false, AiAccessLevel.Plan)]
    [InlineData(ConnectionEnvironment.Development, AiAccessLevel.QueryRows, false, AiAccessLevel.QueryRows)]
    [InlineData(ConnectionEnvironment.Test, AiAccessLevel.QueryRows, false, AiAccessLevel.QueryRows)]
    public void Chat_level_caps_only_production_sent_to_a_cloud_model(ConnectionEnvironment environment, AiAccessLevel level, bool local, AiAccessLevel expected)
    {
        Assert.Equal(expected, AssistantRunPolicy.ChatLevel(environment, level, local));
        var profile = new ConnectionProfile("p", "scott", "h/s", Environment: environment, AiAccess: level, Id: Guid.NewGuid());
        Assert.Equal(expected, AssistantRunPolicy.ChatConnection(profile, local).Level);
    }

    [Fact]
    public void Run_tools_are_listed_for_assistant_runs_only()
    {
        var fx = new RunFixture();
        Assert.Equal([.. AssistantNames, .. RunNames], fx.Gate.ListTools(AssistantSession()).Select(t => t.Name));
        Assert.Empty(fx.Gate.ListTools(Session()).Select(t => t.Name).Intersect(RunNames));
        Assert.Empty(fx.Gate.ListTools(AssistantSession(AiAccessLevel.QueryRows, external: true)).Select(t => t.Name).Intersect(RunNames));
    }

    [Fact]
    public async Task Run_tool_goes_to_the_handler_with_the_chat_connection_even_when_the_session_is_off()
    {
        var fx = new RunFixture();
        var dev = Dev(AiAccessLevel.Plan);
        var session = fx.Chat(dev);
        fx.Handler(AppToolNames.RunTab).Respond = (_, _) => Task.FromResult(AgentToolOutput.Ok(new JsonObject { ["status"] = "needs_user" }) with { ProfileId = dev.Id });

        var response = await fx.Call(session, AppToolNames.RunTab, """{"range":"document"}""");

        Assert.False(response.Result.IsError, response.Result.Text);
        Assert.Equal("""{"status":"needs_user"}""", response.Result.Text);
        var call = Assert.Single(fx.Handler(AppToolNames.RunTab).Calls);
        Assert.Same(session, call.Session);
        Assert.Equal("document", (string?)call.Arguments[AppFields.Range]);
        Assert.Equal(0, fx.Source.Acquired);
    }

    [Theory]
    [InlineData(AppToolNames.ExportResult, """{"format":"xlsx","out":"/tmp/x.xlsx"}""")]
    [InlineData(AppToolNames.RunTab, """{"connection":"prod-erp"}""")]
    [InlineData(AppToolNames.ExportResult, """{"format":"pdf"}""")]
    [InlineData(AppToolNames.ExportResult, "{}")]
    public async Task Path_connection_and_bad_formats_are_not_arguments_of_the_chat_tools(string tool, string json)
    {
        // 경로는 사람이 저장 대화상자에서 고르고, 접속은 대화가 정한다: 외부 도구의 out·connection 은 앱 안 정의에 없다.
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan));

        AssertDenied(await fx.Call(session, tool, json), AgentErrorCodes.InvalidArguments);
        Assert.All(fx.Handlers, h => Assert.Empty(h.Calls));
    }

    [Fact]
    public async Task External_and_chat_tools_of_the_same_name_keep_their_own_arguments()
    {
        // 같은 이름(run_tab)의 외부 정의와 앱 안 정의를 번갈아 불러도 서로의 스키마를 쓰지 않는다(스키마 캐시는 이름이 아니라 글로 찾는다).
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan));
        await fx.Call(session, AppToolNames.RunTab, "{}");

        var external = new ExternalFixture(ExtDev());
        var response = await external.Call(AppToolNames.RunTab, """{"tab":"t1","base_version":3,"timeout_s":5}"""); // 앱 안 정의에는 base_version·timeout_s 가 없다

        Assert.NotEqual(AgentErrorCodes.InvalidArguments, Code(response));
    }

    [Fact]
    public async Task Run_tools_are_refused_when_the_chat_connection_is_off()
    {
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Off));

        foreach (var name in RunNames)
        {
            var json = name switch
            {
                AppToolNames.ExportResult => """{"format":"xlsx"}""",
                AppToolNames.NewTab => """{"text":"SELECT 1 FROM dual"}""",
                AppToolNames.SetBinds => """{"binds":{"ID":1}}""",
                AppToolNames.ProposeEdit => """{"base_version":0,"new_text":"SELECT 1 FROM dual"}""",
                AssistantRunTools.OpenHistory => """{"id":1}""",
                _ => "{}",
            };
            AssertDenied(await fx.Call(session, name, json), AgentErrorCodes.Level);
        }

        Assert.All(fx.Handlers, h => Assert.Empty(h.Calls));
    }

    [Fact]
    public async Task Production_chat_reaches_the_handler_which_must_add_a_card()
    {
        // 운영 접속도 실행 카드는 만든다(사람이 누른다). 거부는 처리자(카드·환경 규칙)가 하고, 관문은 수준 끔만 막는다.
        var fx = new RunFixture();
        var session = fx.Chat(Prod(AiAccessLevel.Query), new LiteralVault(), mask: true);

        var response = await fx.Call(session, AppToolNames.ExportResult, """{"format":"csv"}""");

        Assert.False(response.Result.IsError, response.Result.Text);
        Assert.Single(fx.Handler(AppToolNames.ExportResult).Calls);
    }

    [Fact]
    public async Task New_tab_text_placeholders_are_restored_with_the_chat_vault()
    {
        var fx = new RunFixture();
        var vault = new LiteralVault();
        var placeholder = vault.Add("'TB\\_%'");
        var session = fx.Chat(Dev(AiAccessLevel.Plan), vault, mask: true);

        var response = await fx.Call(session, AppToolNames.NewTab, new JsonObject { ["text"] = $"SELECT table_name FROM all_tables WHERE table_name LIKE {placeholder} ESCAPE '\\'" }.ToJsonString());

        Assert.False(response.Result.IsError, response.Result.Text);
        var text = (string?)Assert.Single(fx.Handler(AppToolNames.NewTab).Calls).Arguments[AppFields.Text];
        Assert.Equal("SELECT table_name FROM all_tables WHERE table_name LIKE 'TB\\_%' ESCAPE '\\'", text);
    }

    [Theory]
    [InlineData(AppToolNames.RunTab)]
    [InlineData(AppToolNames.SetBinds)]
    public async Task Bind_value_placeholders_are_restored_to_plain_values_with_the_chat_vault(string tool)
    {
        var fx = new RunFixture();
        var vault = new LiteralVault();
        var number = vault.Add("100");
        var text = vault.Add("'O''Brien'");
        var date = vault.Add("DATE '2026-11-01'");
        var session = fx.Chat(Dev(AiAccessLevel.Plan), vault, mask: true);
        var binds = new JsonObject
        {
            ["ID"] = number,
            ["NM"] = $"'{text}'",
            ["DT"] = new JsonObject { ["value"] = date, ["type"] = "date" },
            ["CODE"] = "v1", // 앞의 : 가 없으면 값 그대로(자리표시가 아니다)
            ["N"] = 7,
        };

        var response = await fx.Call(session, tool, new JsonObject { ["binds"] = binds }.ToJsonString());

        Assert.False(response.Result.IsError, response.Result.Text);
        var sent = Assert.Single(fx.Handler(tool).Calls).Arguments[AppFields.Binds]!.AsObject();
        Assert.Equal("100", (string?)sent["ID"]);
        Assert.Equal("O'Brien", (string?)sent["NM"]);
        Assert.Equal("2026-11-01", (string?)sent["DT"]!["value"]);
        Assert.Equal("date", (string?)sent["DT"]!["type"]);
        Assert.Equal("v1", (string?)sent["CODE"]);
        Assert.Equal(7, (int)sent["N"]!);
    }

    [Fact]
    public async Task Unknown_placeholder_in_a_bind_value_is_refused_and_nothing_is_called()
    {
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan), new LiteralVault(), mask: true);

        var response = await fx.Call(session, AppToolNames.RunTab, """{"binds":{"ID":":v9"}}""");

        AssertDenied(response, "literal_unknown");
        Assert.Empty(fx.Handler(AppToolNames.RunTab).Calls);
    }

    [Fact]
    public async Task Unmasked_chat_keeps_bind_values_that_look_like_placeholders()
    {
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan));

        var response = await fx.Call(session, AppToolNames.SetBinds, """{"binds":{"ID":":v9"}}""");

        Assert.False(response.Result.IsError, response.Result.Text);
        Assert.Equal(":v9", (string?)Assert.Single(fx.Handler(AppToolNames.SetBinds).Calls).Arguments[AppFields.Binds]!["ID"]);
    }

    [Fact]
    public async Task Bind_tools_work_in_a_masked_chat_without_a_vault_and_set_binds_needs_binds()
    {
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan), literals: null, mask: true);

        Assert.False((await fx.Call(session, AppToolNames.GetBinds, "{}")).Result.IsError);
        AssertDenied(await fx.Call(session, AppToolNames.SetBinds, "{}"), AgentErrorCodes.InvalidArguments);
        Assert.Single(fx.Handler(AppToolNames.GetBinds).Calls);
        Assert.Empty(fx.Handler(AppToolNames.SetBinds).Calls);
    }

    [Theory]
    [InlineData(AppToolNames.CheckSql, "{}")]
    [InlineData(AppToolNames.FormatSql, "{}")]
    [InlineData(AppToolNames.ProposeEdit, """{"base_version":1,"new_text":"SELECT 1 FROM dual"}""")]
    public async Task Edit_tools_need_the_vault_of_a_masked_chat(string tool, string json)
    {
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan), literals: null, mask: true);

        AssertDenied(await fx.Call(session, tool, json), AgentErrorCodes.LiteralMaskUnavailable);
        Assert.Empty(fx.Handler(tool).Calls);
    }

    [Fact]
    public async Task Proposed_text_placeholders_are_restored_before_the_proposal_is_made()
    {
        var fx = new RunFixture();
        var vault = new LiteralVault();
        var placeholder = vault.Add("'A'");
        var session = fx.Chat(Dev(AiAccessLevel.Plan), vault, mask: true);

        var response = await fx.Call(session, AppToolNames.ProposeEdit, new JsonObject { ["base_version"] = 3, ["new_text"] = $"SELECT n\nFROM t\nWHERE c = {placeholder}" }.ToJsonString());

        Assert.False(response.Result.IsError, response.Result.Text);
        Assert.Equal("SELECT n\nFROM t\nWHERE c = 'A'", (string?)Assert.Single(fx.Handler(AppToolNames.ProposeEdit).Calls).Arguments[AppFields.NewText]);
    }

    [Fact]
    public async Task Unknown_placeholder_in_new_tab_text_is_refused()
    {
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan), new LiteralVault(), mask: true);

        var response = await fx.Call(session, AppToolNames.NewTab, """{"text":"SELECT * FROM t WHERE a = :v9"}""");

        Assert.True(response.Result.IsError);
        Assert.Empty(fx.Handler(AppToolNames.NewTab).Calls);
    }

    [Fact]
    public async Task Unmasked_chat_passes_the_text_as_written()
    {
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan), literals: new LiteralVault(), mask: false); // 가리지 않는 대화: 사전이 있어도 쓰지 않는다

        await fx.Call(session, AppToolNames.NewTab, """{"text":"SELECT :v1 FROM dual"}""");

        Assert.Equal("SELECT :v1 FROM dual", (string?)Assert.Single(fx.Handler(AppToolNames.NewTab).Calls).Arguments[AppFields.Text]);
    }

    [Fact]
    public async Task A_chat_without_a_scope_can_only_open_an_unbound_tab()
    {
        // 차례가 끝났거나 붙지 않은 실행: 접속 없는 범위. 새 탭(접속 없는 글)은 처리자에게 가고, 실행·저장은 처리자가 접속 없음으로 거부한다.
        var fx = new RunFixture();
        var session = AssistantSession();

        var response = await fx.Call(session, AppToolNames.NewTab, """{"text":"SELECT 1 FROM dual"}""");

        Assert.False(response.Result.IsError, response.Result.Text);
        Assert.Single(fx.Handler(AppToolNames.NewTab).Calls);
    }

    [Fact]
    public async Task Handler_errors_come_back_as_refusals_with_their_code()
    {
        var fx = new RunFixture();
        var session = fx.Chat(Dev(AiAccessLevel.Plan));
        fx.Handler(AppToolNames.RunTab).Respond = (_, _) => Task.FromResult(AgentToolOutput.Error(AgentErrorCodes.Locked, "other connection"));

        AssertDenied(await fx.Call(session, AppToolNames.RunTab, "{}"), AgentErrorCodes.Locked);
    }

    [Theory]
    [InlineData(AppToolNames.RunTab, "{}")]
    [InlineData(AppToolNames.ExportResult, """{"format":"xlsx"}""")]
    [InlineData(AppToolNames.NewTab, """{"text":"SELECT 1 FROM dual"}""")]
    public async Task Card_grade_tools_never_fall_back_to_the_external_handler_of_the_same_name(string tool, string json)
    {
        // 카드를 넣는 앱 안 처리자가 없으면(조립 누락) 같은 이름의 외부 처리자로 바로 실행·저장하지 않고 닫는다.
        var external = new FakeAppHandler(tool);
        var scopes = new RunScopes();
        var gate = new AgentGate(new NoDatabaseSource(), new GateFixture().Extractor, [], new GateFixture().Audit, masker: new FakeMasker())
        {
            AssistantHandlers = [],
            AppHandlers = [external],
            AssistantRunScopes = scopes,
        };
        var session = AssistantSession(AiAccessLevel.Off);
        scopes.Scopes[session.RunId] = new AssistantRunScope(AssistantRunPolicy.GrantFor(session.RunId, Prod(AiAccessLevel.Query), localModel: false), new LiteralVault(), true);

        var response = await gate.CallToolAsync(session, tool, JsonNode.Parse(json), CancellationToken.None);

        Assert.True(response.Result.IsError);
        Assert.Equal(AgentErrorCodes.NotImplemented, Code(response));
        Assert.Empty(external.Calls);
    }

    [Theory]
    [InlineData(AppToolNames.GetResult, AiAccessLevel.Plan, false)]
    [InlineData(AppToolNames.GetResult, AiAccessLevel.Query, true)]
    [InlineData(AppToolNames.GetLastError, AiAccessLevel.Plan, true)]
    [InlineData(AppToolNames.GetHistory, AiAccessLevel.Metadata, true)]
    [InlineData(AssistantRunTools.OpenHistory, AiAccessLevel.Metadata, true)]
    public async Task Read_tools_keep_their_minimum_level_on_the_chat_connection(string tool, AiAccessLevel level, bool allowed)
    {
        // 모델이 값을 받는 읽기 도구는 사람이 누르는 실행과 달리 수준을 올리지 않는다: get_result 는 Query, get_last_error·이력은 Metadata 이상.
        var fx = new RunFixture();
        var session = fx.Chat(Dev(level));

        var response = await fx.Call(session, tool, tool == AssistantRunTools.OpenHistory ? """{"id":1}""" : "{}");

        if (allowed)
        {
            Assert.False(response.Result.IsError, response.Result.Text);
            Assert.Single(fx.Handler(tool).Calls);
        }
        else
        {
            AssertDenied(response, AgentErrorCodes.Level);
            Assert.Empty(fx.Handler(tool).Calls);
        }
    }

    [Fact]
    public async Task Read_tool_row_values_are_dropped_below_query_rows_and_sql_text_masked_with_the_chat_vault()
    {
        var fx = new RunFixture();
        var dev = Dev(AiAccessLevel.Query);
        var session = fx.Chat(dev, new LiteralVault(), mask: true);
        fx.Handler(AppToolNames.GetResult).Respond = (_, _) => Task.FromResult(AgentToolOutput.Ok(new JsonObject
        {
            ["fetched"] = 1,
            [AgentFields.RowValues] = new JsonArray(new JsonArray("secret")),
        }) with { ProfileId = dev.Id });
        fx.Handler(AppToolNames.GetLastError).Respond = (_, _) => Task.FromResult(AgentToolOutput.Ok(new JsonObject
        {
            ["code"] = "ORA-00904",
            ["sql_text"] = "SELECT * FROM t WHERE a = 'SECRET'",
        }) with { ProfileId = dev.Id });

        var result = await fx.Call(session, AppToolNames.GetResult, "{}");
        var error = await fx.Call(session, AppToolNames.GetLastError, "{}");

        Assert.DoesNotContain("secret", result.Result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", error.Result.Text, StringComparison.Ordinal);
        Assert.Contains(":v", error.Result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Human_run_raises_the_level_to_query_and_keeps_off()
    {
        var plan = AssistantRunPolicy.ConnectionFor(Dev(AiAccessLevel.Plan));
        Assert.Equal(AiAccessLevel.Query, AssistantRunPolicy.ForHumanRun(plan).Level);
        Assert.Equal(AiAccessLevel.QueryRows, AssistantRunPolicy.ForHumanRun(AssistantRunPolicy.ConnectionFor(Dev(AiAccessLevel.QueryRows))).Level);
        Assert.Equal(AgentErrorCodes.Level, AssistantRunPolicy.RunRefusal(AssistantRunPolicy.ConnectionFor(Dev(AiAccessLevel.Off))));
        Assert.Null(AssistantRunPolicy.RunRefusal(AssistantRunPolicy.ConnectionFor(Prod(AiAccessLevel.Query)))); // 운영도 사람이 카드로 실행한다
        Assert.True(AssistantRunPolicy.NeedsCard(AppToolNames.RunTab, ConnectionEnvironment.Development));
        Assert.True(AssistantRunPolicy.NeedsCard(AppToolNames.ExportResult, ConnectionEnvironment.Test));
        Assert.False(AssistantRunPolicy.NeedsCard(AppToolNames.NewTab, ConnectionEnvironment.Production));
    }

    [Theory]
    [InlineData(ConnectionEnvironment.Production, false, AiAccessLevel.Query)]
    [InlineData(ConnectionEnvironment.Production, true, AiAccessLevel.QueryRows)]
    [InlineData(ConnectionEnvironment.Development, false, AiAccessLevel.QueryRows)]
    public void Production_chat_with_a_cloud_model_is_capped_below_row_values(ConnectionEnvironment environment, bool local, AiAccessLevel expected)
    {
        var profile = new ConnectionProfile("p", "scott", "h/s", Environment: environment, AiAccess: AiAccessLevel.QueryRows);
        Assert.Equal(expected, Assert.Single(AssistantRunPolicy.GrantFor("r", profile, local).Connections).Level);
    }

    [Fact]
    public void Grant_of_a_chat_has_only_its_connection_and_never_unbound_tab_text()
    {
        var dev = Dev(AiAccessLevel.Plan);
        var grant = AssistantRunPolicy.GrantFor("r1", dev, localModel: true);
        Assert.Equal(dev.Id, Assert.Single(grant.Connections).ProfileId);
        Assert.False(grant.AllowUnboundTabText);
        Assert.True(grant.LocalModel);
        Assert.Empty(AssistantRunPolicy.GrantFor("r1", null, localModel: false).Connections);
        Assert.Null(AssistantRunScope.None.Connection);
        Assert.True(AssistantRunScope.None.MaskLiterals);
    }
}
