using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.External.Commands;
using Oranda.App.Features.Execution;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.App.Shell.Keymaps;
using Oranda.App.Tests.Features.Ai.External.Commands;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.Shell;
using Oranda.Core.Text;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>앱 안 대화의 <c>run_menu_command</c>: 앱 안 등급, 실행·거절·확인 카드, 도구 창 열기, 토글 상태(설계 2026-12-16 ai-menu-help §3.2·§3.3).</summary>
[ResetUiLanguage]
// SqlEditorHost.Current·ResultGridCommands 의 값을 바꿔 끼운다: 앱 전체가 같이 쓰므로 다른 시험과 동시에 돌면 그쪽 화면 시험이 깨진다.
[Collection("GridEditStatics")]
public class AssistantCommandTests
{
    private const string Run = "run-menu";
    private const string AiSettings = "oranda.ai.settings.open";
    private const string RunStatement = "oranda.exec.runStatement";
    private const string DbmsOutput = "oranda.exec.toggleDbmsOutput";

    /// <summary>실제 레지스트리·문맥 키에 가짜 처리기를 둔 장비. 명령 id 는 등급표가 아는 실제 id.</summary>
    internal sealed class Rig : IServiceProvider
    {
        public CommandFixture Commands { get; } = new();

        public AssistantCardHost CardHost { get; } = new();

        public EventBus Bus { get; } = new();

        public List<object> Cards { get; } = [];

        public IDisposable? Chat { get; private set; }

        public Rig(bool chat = true)
        {
            Commands.Add(AiSettings, placements: ["menu:tools/aiSettings@10"]);
            Commands.Add(RunStatement, placements: ["menu:sql/run@10"], aliases: ["oranda.exec.oldRun"]);
            if (chat)
            {
                Chat = CardHost.Attach(Run, Cards.Add);
            }
        }

        public object? GetService(Type type) =>
            type == typeof(ICommandRegistry) ? Commands.Registry
            : type == typeof(IShellText) ? Commands.Text
            : type == typeof(IContextKeys) ? Commands.Keys
            : type == typeof(AssistantCardHost) ? CardHost
            : type == typeof(IEventBus) ? Bus
            : null;

        public int Runs(string id) => Commands.Handlers[id].Runs;

        public Task<AgentToolOutput> Call(string? id, string? state = null, CancellationToken ct = default) => CallOn(this, id, state, ct);

        /// <summary>DBMS_OUTPUT 켜고 끄기를 실제 실행 상태에 잇는다.</summary>
        public ExecutionState AddDbmsOutput(bool on)
        {
            var state = ExecutionState.For(Bus);
            state.DbmsOutputEnabled = on;
            Commands.Add(DbmsOutput, body: () =>
            {
                state.DbmsOutputEnabled = !state.DbmsOutputEnabled;
                return Task.CompletedTask;
            });
            return state;
        }
    }

    internal static async Task<AgentToolOutput> CallOn(IServiceProvider services, string? id, string? state = null, CancellationToken ct = default)
    {
        var handler = new RunMenuCommandHandler(services) { OnUiThread = body => body() };
        var context = new AiContext("dev", ConnectionEnvironment.Development, AiAccessLevel.Off);
        var session = new AgentSession(new AgentRunScope(Run, new ConnectionProfile("dev", "scott", "h/s"), context));
        var args = new JsonObject();
        if (id is not null)
        {
            args["id"] = id;
        }

        if (state is not null)
        {
            args["state"] = state;
        }

        return await handler.ExecuteAsync(new AssistantToolInvocation(session, args), ct);
    }

    internal static string Text(AgentToolOutput output, string field) => output.Result![field]!.GetValue<string>();

    internal static void AssertRefused(AgentToolOutput output, string code)
    {
        Assert.Equal(code, output.ErrorCode);
        Assert.True(output.AppWritten); // 아니면 관문이 까닭 대신 일반 문구를 보낸다
        Assert.True(output.ErrorMessage!.Length <= 300, "관문이 300자에서 자른다: " + output.ErrorMessage);
    }

    // ---- 등급 ----

    [Theory]
    [InlineData("oranda.ai.settings.open", AssistantCommandGrade.Now)]
    [InlineData("oranda.ai.setup.open", AssistantCommandGrade.Now)]
    [InlineData("oranda.ai.wikiMyQueries", AssistantCommandGrade.Now)]
    [InlineData("oranda.ai.wikiAreas", AssistantCommandGrade.Now)]
    [InlineData("oranda.ai.tune", AssistantCommandGrade.UserOnly)]
    [InlineData("oranda.exec.runStatement", AssistantCommandGrade.UserOnly)]
    [InlineData("oranda.txn.commit", AssistantCommandGrade.UserOnly)]
    [InlineData("oranda.grid.fetchAll", AssistantCommandGrade.Confirm)]
    [InlineData("oranda.tools.keymapPreset.default", AssistantCommandGrade.Confirm)]
    [InlineData("oranda.tools.keymapPreset.nope", AssistantCommandGrade.UserOnly)]
    [InlineData("oranda.file.save", AssistantCommandGrade.Confirm)]
    [InlineData("oranda.view.history", AssistantCommandGrade.Now)]
    [InlineData("oranda.grid.sortAscending", AssistantCommandGrade.Confirm)] // 행을 많이 가져오거나 쿼리를 다시 돌릴 수 있다
    [InlineData("oranda.grid.sortDescending", AssistantCommandGrade.Confirm)]
    [InlineData("oranda.grid.clearSort", AssistantCommandGrade.Confirm)]
    [InlineData("oranda.view.resetLayout", AssistantCommandGrade.Confirm)] // 도구 창 배치를 통째로 바꾼다
    [InlineData("oranda.exec.cancel", AssistantCommandGrade.Now)] // 급할 때 부르고, 문장은 다시 실행할 수 있다
    [InlineData("oranda.panel.binds", AssistantCommandGrade.Now)]
    [InlineData("oranda.nope", AssistantCommandGrade.UserOnly)]
    public void In_app_grade(string id, AssistantCommandGrade expected) => Assert.Equal(expected, AssistantCommandGrades.Grade(id));

    [Theory]
    [InlineData(AssistantCommandGrade.Now, "now")]
    [InlineData(AssistantCommandGrade.Confirm, "confirm")]
    [InlineData(AssistantCommandGrade.UserOnly, "user_only")]
    public void Grade_names_on_the_wire(AssistantCommandGrade grade, string wire) => Assert.Equal(wire, AssistantCommandGrades.ToWire(grade));

    /// <summary>바깥 표가 거부하는 명령 가운데 앱 안에서만 여는 것은 이 여덟뿐이다. 바깥 표가 바로인데 DB 를 읽는 것은 모두 확인이다.</summary>
    [Fact]
    public void Only_listed_commands_open_up_and_data_reads_always_ask()
    {
        var opened = CommandGradeTable.KnownIds
            .Where(id => CommandGradeTable.Grade(id) == CommandGrade.Deny && AssistantCommandGrades.Grade(id) != AssistantCommandGrade.UserOnly)
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "oranda.ai.settings.open", "oranda.ai.setup.open", "oranda.ai.wikiAreas", "oranda.ai.wikiMyQueries",
                "oranda.tools.keymapPreset.default", "oranda.tools.keymapPreset.orange5", "oranda.tools.keymapPreset.plsqldev", "oranda.tools.keymapPreset.sqldev",
            ],
            opened);
        Assert.All(
            CommandGradeTable.KnownIds.Where(id => CommandGradeTable.Scope(id) == CommandScope.DataRead),
            id => Assert.NotEqual(AssistantCommandGrade.Now, AssistantCommandGrades.Grade(id)));
    }

    [Fact]
    public async Task The_runner_keeps_the_external_table_unless_a_grading_function_is_given()
    {
        var rig = new Rig();
        var keys = rig.Commands.Keys;

        Assert.Equal(CommandRefusal.Denied, new AgentCommandRunner(rig.Commands.Registry, keys).Check(AiSettings).Refusal);
        var opened = new AgentCommandRunner(rig.Commands.Registry, keys, _ => CommandGrade.Now);
        var result = await opened.RunAsync(AiSettings, (_, _) => throw new InvalidOperationException("no question expected"), CancellationToken.None);

        Assert.Equal(CommandRunStatus.Done, result.Status);
        Assert.Equal(1, rig.Runs(AiSettings));
    }

    // ---- 실행 ----

    [Theory]
    [InlineData(CommandIds.History, CommandIds.History)]
    [InlineData("oranda.view.oldHistory", CommandIds.History)] // 별칭은 정식 id 로 푼다
    [InlineData(AiSettings, AiSettings)] // 바깥에서는 거부, 앱 안에서는 바로
    public async Task A_now_command_runs_once_and_reports_done(string asked, string ran)
    {
        var rig = new Rig();

        var output = await rig.Call(asked);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal(1, rig.Runs(ran));
        Assert.Equal("done", Text(output, "status"));
        var command = rig.Commands.Registry.Find(ran)!;
        Assert.Equal(rig.Commands.Text.Title(command), Text(output, "title"));
        Assert.Equal(CommandCatalog.MenuPath(command, rig.Commands.Text), Text(output, "menu_path"));
        Assert.False(output.Result!.AsObject().ContainsKey("state")); // 켜고 끄는 명령이 아니다
        Assert.False(output.Result!.AsObject().ContainsKey("running")); // 끝났다
        Assert.Empty(rig.Cards);
    }

    [Fact]
    public async Task A_confirm_command_does_not_run_and_leaves_one_card()
    {
        var rig = new Rig();

        var output = await rig.Call(CommandIds.Save);

        Assert.Equal("needs_user", Text(output, "status"));
        Assert.Equal(0, rig.Runs(CommandIds.Save));
        var card = Assert.IsType<AssistantCommandCard>(Assert.Single(rig.Cards));
        Assert.Equal(Text(output, "title"), card.Title);
        Assert.Equal(Text(output, "menu_path"), card.MenuPath);
        Assert.False(card.IsFinished);
    }

    [Fact]
    public async Task Without_a_chat_for_the_card_nothing_runs_and_it_is_an_error()
    {
        var rig = new Rig(chat: false);

        var output = await rig.Call(CommandIds.Save);

        AssertRefused(output, AgentErrorCodes.ToolFailed);
        Assert.Equal(0, rig.Runs(CommandIds.Save));
    }

    [Fact]
    public async Task A_canceled_call_leaves_no_card()
    {
        var rig = new Rig();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Call(CommandIds.Save, ct: new CancellationToken(canceled: true)));

        Assert.Empty(rig.Cards);
    }

    [Fact]
    public async Task A_disabled_command_says_why()
    {
        var rig = new Rig();
        rig.Commands.Add("oranda.db.info", enablement: "hasSession", placements: ["menu:database/info@10"]);

        var output = await rig.Call("oranda.db.info");

        AssertRefused(output, AgentErrorCodes.CommandDisabled);
        Assert.Contains(rig.Commands.Text.TryLookup("Menu.disabled.hasSession")!, output.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Runs("oranda.db.info"));
    }

    /// <summary>메뉴가 숨기는 명령(쓰이는 탭이 없음)은 활성 조건이 참이어도 실행하지 않는다.</summary>
    [Fact]
    public async Task A_command_whose_tab_is_not_open_does_not_run()
    {
        var rig = new Rig();
        rig.Commands.Registry.Register(
            new CommandDefinition { Id = "oranda.edit.find", Title = "Cmd.oranda.edit.find", Category = CommandCategory.Edit, When = "editorFocus", Placements = ["menu:edit/find@10"] },
            rig.Commands.Handlers["oranda.edit.find"] = new Counting());

        var output = await rig.Call("oranda.edit.find");

        AssertRefused(output, AgentErrorCodes.CommandDisabled);
        Assert.Contains("이 명령이 쓰이는 탭", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Runs("oranda.edit.find"));

        rig.Commands.Keys.Set("sqlDocActive", true);
        Assert.Equal("done", Text(await rig.Call("oranda.edit.find"), "status"));
        Assert.Equal(1, rig.Runs("oranda.edit.find"));
    }

    [Theory]
    [InlineData(RunStatement)]
    [InlineData("oranda.exec.oldRun")]
    public async Task A_user_only_command_is_denied_with_its_menu_place(string asked)
    {
        var rig = new Rig();

        var output = await rig.Call(asked);

        AssertRefused(output, AgentErrorCodes.CommandDenied);
        Assert.Contains(CommandCatalog.MenuPath(rig.Commands.Registry.Find(RunStatement)!, rig.Commands.Text)!, output.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, rig.Runs(RunStatement));
        Assert.Empty(rig.Cards);
    }

    /// <summary>오른쪽 클릭에만 놓인 명령은 메뉴 막대의 「결과」 메뉴에 비친다. 그 자리를 알려 준다.</summary>
    [Fact]
    public async Task A_context_menu_command_is_described_by_its_mirrored_menu_place()
    {
        var rig = new Rig();
        rig.Commands.Add("oranda.grid.copy", placements: ["context:grid/copy@10"]);
        var text = rig.Commands.Text;

        var output = await rig.Call("oranda.grid.copy");

        AssertRefused(output, AgentErrorCodes.CommandDenied);
        Assert.Contains(text.Lookup("Menu.result") + " > " + text.Title(rig.Commands.Registry.Find("oranda.grid.copy")!), output.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>모르는 id 는 실패가 아니라 거부로 돌려준다. 실패로 세면 일부 CLI 드라이버가 답 전체를 버린다.</summary>
    [Theory]
    [InlineData("oranda.nope", AgentErrorCodes.CommandDenied)]
    [InlineData("oranda.panel.nope", AgentErrorCodes.CommandDenied)]
    [InlineData(null, AgentErrorCodes.InvalidArguments)]
    public async Task Unknown_or_missing_ids_are_refused(string? id, string code) => AssertRefused(await new Rig().Call(id), code);

    [Fact]
    public async Task A_command_that_throws_is_an_error_not_done()
    {
        var rig = new Rig();
        rig.Commands.Add("oranda.view.compileErrors", body: () => throw new InvalidOperationException("secret detail"));

        var output = await rig.Call("oranda.view.compileErrors");

        AssertRefused(output, AgentErrorCodes.ToolFailed);
        Assert.DoesNotContain("secret detail", output.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>기다리는 시간을 넘긴 명령(긴 조회, 사람이 닫을 대화상자)은 시작만 했다. AI 가 「했다」 고 말하지 않게 따로 알린다.</summary>
    [Fact]
    public async Task A_command_that_is_still_running_after_the_wait_is_reported_as_started()
    {
        var rig = new Rig();
        var gate = new TaskCompletionSource();
        rig.Commands.Add("oranda.schema.refresh", body: () => gate.Task);

        var output = await rig.Call("oranda.schema.refresh");
        gate.SetResult();

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("done", Text(output, "status"));
        Assert.True(output.Result!["running"]!.GetValue<bool>());
        Assert.Equal(1, rig.Runs("oranda.schema.refresh"));
    }

    /// <summary>
    /// 감사 메모의 꼴. 대화의 도구 카드(<c>ToolCardText.ActionOf</c>)가 여기서 첫 <c>status=</c> 를 읽어 한 일·이미 그 상태·확인 기다림을 가른다.
    /// 꼴이 바뀌면 카드가 조용히 「확인 안 됨」 이 되므로 글자 그대로 붙잡아 둔다.
    /// </summary>
    [Fact]
    public async Task The_audit_note_of_every_result_is_fixed()
    {
        var rig = new Rig();
        rig.AddDbmsOutput(on: false);
        rig.Commands.Add("oranda.exec.toggleStatistics");
        var gate = new TaskCompletionSource();
        rig.Commands.Add("oranda.schema.refresh", body: () => gate.Task);
        async Task<string?> Note(string id, string? state = null) => (await rig.Call(id, state)).AuditNote;

        Assert.Equal("grade=now,status=done", await Note(CommandIds.History));
        Assert.Equal("grade=now,status=done,running=true", await Note("oranda.schema.refresh"));
        Assert.Equal("grade=now,status=done,wanted=on", await Note(DbmsOutput, "on"));
        Assert.Equal("grade=now,status=unchanged,wanted=on", await Note(DbmsOutput, "on"));
        Assert.Equal("grade=confirm,status=needs_user", await Note(CommandIds.Save));
        Assert.Equal("grade=now,status=needs_user,wanted=on", await Note("oranda.exec.toggleStatistics", "on"));

        // 실행하지 않은 거절은 메모가 없고 오류 코드로 가린다.
        Assert.Null(await Note(RunStatement));
        Assert.Null(await Note("oranda.nope"));
        gate.SetResult();
    }

    // ---- 토글 상태 ----

    [Fact]
    public async Task A_toggle_reports_the_state_read_after_running()
    {
        var rig = new Rig();
        var state = ExecutionState.For(rig.Bus);
        var before = state.DbmsOutputEnabled;
        rig.Commands.Add(DbmsOutput, body: () =>
        {
            state.DbmsOutputEnabled = !state.DbmsOutputEnabled;
            return Task.CompletedTask;
        });

        Assert.Equal(before ? "off" : "on", Text(await rig.Call(DbmsOutput), "state"));
        Assert.Equal(before ? "on" : "off", Text(await rig.Call(DbmsOutput), "state"));
    }

    [Fact]
    public async Task A_toggle_that_did_not_change_anything_is_not_reported_as_done()
    {
        var rig = new Rig();
        rig.Commands.Add(DbmsOutput); // 아무것도 바꾸지 않는 처리기

        AssertRefused(await rig.Call(DbmsOutput), AgentErrorCodes.ToolFailed);
    }

    [Fact]
    public async Task A_toggle_whose_state_cannot_be_read_says_unknown()
    {
        var rig = new Rig();
        rig.Commands.Add("oranda.exec.toggleStatistics");

        Assert.Equal("unknown", Text(await rig.Call("oranda.exec.toggleStatistics"), "state"));
        Assert.Null(AssistantToggleStates.Read(CommandIds.History, rig));
    }

    // ---- 원하는 상태 ----

    /// <summary>메뉴처럼 뒤집기만 하면 이미 켜진 것을 「켜줘」 라고 했을 때 꺼진다. 이미 그 상태면 실행하지 않는다.</summary>
    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    public async Task A_toggle_already_in_the_wanted_state_does_not_run(string wanted)
    {
        var rig = new Rig();
        rig.AddDbmsOutput(on: wanted == "on");

        var output = await rig.Call(DbmsOutput, state: wanted);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal(AssistantStatus.Unchanged, Text(output, "status"));
        Assert.Equal(wanted, Text(output, "state"));
        Assert.Equal(rig.Commands.Text.Title(rig.Commands.Registry.Find(DbmsOutput)!), Text(output, "title"));
        Assert.Equal(0, rig.Runs(DbmsOutput));
        Assert.Equal("grade=now,status=unchanged,wanted=" + wanted, output.AuditNote);
    }

    [Theory]
    [InlineData("on")]
    [InlineData("off")]
    public async Task A_toggle_in_the_other_state_runs_once_and_reports_the_wanted_state(string wanted)
    {
        var rig = new Rig();
        rig.AddDbmsOutput(on: wanted == "off");

        var output = await rig.Call(DbmsOutput, state: wanted);

        Assert.Equal("done", Text(output, "status"));
        Assert.Equal(wanted, Text(output, "state"));
        Assert.Equal(1, rig.Runs(DbmsOutput));
        Assert.Empty(rig.Cards);
    }

    /// <summary>지금 상태를 모르면 바로 등급이라도 사람에게 묻는다. 카드는 누르면 뒤집힌다고 알린다.</summary>
    [Fact]
    public async Task A_toggle_whose_state_cannot_be_read_asks_when_a_state_is_wanted()
    {
        const string statistics = "oranda.exec.toggleStatistics";
        var rig = new Rig();
        rig.Commands.Add(statistics);
        Assert.Equal(AssistantCommandGrade.Now, AssistantCommandGrades.Grade(statistics));

        var output = await rig.Call(statistics, state: "on");

        Assert.Equal("needs_user", Text(output, "status"));
        Assert.Equal("unknown", Text(output, "state"));
        Assert.Equal(0, rig.Runs(statistics));
        var card = Assert.IsType<AssistantCommandCard>(Assert.Single(rig.Cards));
        Assert.Equal(AssistantCommandText.L(AssistantCommandText.StateUnknown), card.Note);

        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(1, rig.Runs(statistics));
        Assert.True(card.IsFinished);
    }

    [Fact]
    public async Task A_wanted_state_is_ignored_for_a_command_that_is_not_a_toggle()
    {
        var rig = new Rig();

        var output = await rig.Call(CommandIds.History, state: "on");

        Assert.Equal("done", Text(output, "status"));
        Assert.Equal(1, rig.Runs(CommandIds.History));
        Assert.False(output.Result!.AsObject().ContainsKey("state"));
        Assert.Equal("grade=now,status=done", output.AuditNote);
    }

    /// <summary>실행했는데 원하는 상태가 되지 않았으면 「했다」 가 아니다.</summary>
    [Fact]
    public async Task A_toggle_that_did_not_reach_the_wanted_state_is_an_error()
    {
        var rig = new Rig();
        ExecutionState.For(rig.Bus).DbmsOutputEnabled = false;
        rig.Commands.Add(DbmsOutput);

        var output = await rig.Call(DbmsOutput, state: "on");

        AssertRefused(output, AgentErrorCodes.ToolFailed);
        Assert.Contains("still off", output.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_user_only_toggle_stays_denied_whatever_state_is_wanted()
    {
        var rig = new Rig();
        rig.Commands.Add("oranda.txn.toggleAutoCommit", placements: ["menu:sql/toggleAutoCommit@120"]);

        AssertRefused(await rig.Call("oranda.txn.toggleAutoCommit", state: "on"), AgentErrorCodes.CommandDenied);
        AssertRefused(await rig.Call("oranda.txn.toggleAutoCommit", state: "off"), AgentErrorCodes.CommandDenied);
        Assert.Equal(0, rig.Runs("oranda.txn.toggleAutoCommit"));
    }

    [Fact]
    public async Task Result_grid_toggles_read_the_grid_on_screen()
    {
        var oldActive = ResultGridCommands.Active;
        var oldHost = SqlEditorHost.Current;
        try
        {
            ResultGridCommands.Active = null;
            SqlEditorHost.Current = new SqlEditorHost();
            var rig = new Rig();
            string[] ids =
            [
                "oranda.grid.toggleTextMode", "oranda.grid.toggleRepeatHide", "oranda.grid.toggleFilterBar",
                "oranda.grid.toggleQuickFilter", "oranda.grid.toggleColumnFilter", "oranda.grid.pinResultTab", "oranda.grid.freezeColumns",
            ];
            Assert.All(ids, id => Assert.Equal("unknown", AssistantToggleStates.Read(id, rig))); // 결과가 없다

            var tab = SqlEditorHost.Current.OpenTextTab("SELECT * FROM EMP", "t", null);
            var results = new ResultTabsViewModel();
            tab.ResultPane = results;
            var item = results.AddQuery(new OneRow(), "결과 1", new SqlStatement("SELECT * FROM EMP", new TextRange(0, 17), StatementKind.Query));
            await item.Pane!.Model!.LoadFirstPageAsync();
            ResultGridCommands.Active = item.Pane.Model;

            Assert.All(ids, id => Assert.NotEqual("unknown", AssistantToggleStates.Read(id, rig)));
            Assert.Equal("off", AssistantToggleStates.Read("oranda.grid.pinResultTab", rig));
            item.IsPinned = true;
            Assert.Equal("on", AssistantToggleStates.Read("oranda.grid.pinResultTab", rig));
            var bar = item.Pane.IsFilterBarVisible;
            item.Pane.IsFilterBarVisible = !bar;
            Assert.Equal(bar ? "off" : "on", AssistantToggleStates.Read("oranda.grid.toggleFilterBar", rig));

            // 열 고정: 다른 열까지로 바꾸면 켜진 채이므로 「바뀌지 않았다」 는 실패가 아니다.
            var model = item.Pane.Model!;
            Action freeze = () => { };
            rig.Commands.Add("oranda.grid.freezeColumns", body: () =>
            {
                freeze();
                return Task.CompletedTask;
            });
            Assert.Equal("off", Text(await rig.Call("oranda.grid.freezeColumns"), "state"));
            model.FreezeColumns(1);
            Assert.Equal("on", Text(await rig.Call("oranda.grid.freezeColumns"), "state"));

            // 열 고정은 고른 열까지로 자리만 바꾸기도 한다. 다른 열을 고른 채 「풀어줘」 라고 하면 자리를 옮기지 않고 푼다.
            freeze = model.FreezeUpToActive;
            Assert.Equal(1, model.FrozenCount);
            model.SelectCell(new GridCell(0, 1));
            Assert.Equal("unchanged", Text(await rig.Call("oranda.grid.freezeColumns", state: "on"), "status"));
            Assert.Equal(1, model.FrozenCount);
            Assert.Equal("off", Text(await rig.Call("oranda.grid.freezeColumns", state: "off"), "state"));
            Assert.Equal(0, model.FrozenCount);
            Assert.Equal("on", Text(await rig.Call("oranda.grid.freezeColumns", state: "on"), "state"));
            Assert.Equal(2, model.FrozenCount);

            // 열 필터: 큰 결과에서는 걸린 필터를 지우느라 늦게 바뀐다. 기다린 시간 안에 그대로면 실패라 하지 않고 모른다고 한다.
            rig.Commands.Add("oranda.grid.toggleColumnFilter");
            var late = await rig.Call("oranda.grid.toggleColumnFilter");
            Assert.Equal("done", Text(late, "status"));
            Assert.Equal("unknown", Text(late, "state"));
        }
        finally
        {
            ResultGridCommands.Active = oldActive;
            SqlEditorHost.Current = oldHost;
        }
    }

    /// <summary>
    /// 결과 영역에 부탁만 하고 돌아오는 명령: 처리기는 바로 끝나지만 질의는 아직 돈다. 실제 처리기와 결과 영역으로, 일이 끝났을 때와 아닐 때를 본다.
    /// 사람이 취소한 것은 실패가 아니다.
    /// </summary>
    [Theory]
    [InlineData("oranda.grid.countRows", false)]
    [InlineData("oranda.grid.countRows", true)]
    [InlineData("oranda.grid.fetchAll", false)]
    [InlineData("oranda.grid.fetchAll", true)]
    [InlineData("oranda.grid.filterByValue", false)]
    [InlineData("oranda.grid.followForeignKey", false)]
    public async Task A_grid_command_that_only_starts_a_query_is_reported_as_started(string id, bool finishes)
    {
        var gate = new TaskCompletionSource();
        if (finishes)
        {
            gate.SetResult();
        }

        await OnRealGridAsync(id, gate, new OperationCanceledException(), async card =>
        {
            await card.RunCommand.ExecuteAsync(null);
            var expected = AssistantCommandText.L(finishes ? AssistantCommandText.Ran : AssistantCommandText.Started);
            Assert.Equal(expected, card.Status);
            Assert.True(card.IsFinished);

            gate.TrySetResult();
            await Task.Delay(100);
            Assert.Equal(expected, card.Status);
        });
    }

    /// <summary>
    /// 이 명령들은 질의가 실패해도 예외를 밖으로 내지 않고 결과 영역이나 기록에만 남긴다. 그래도 카드는 「실행했습니다」·「시작했습니다」 로 남지 않는다.
    /// </summary>
    [Theory]
    [InlineData("oranda.grid.countRows", false)]
    [InlineData("oranda.grid.countRows", true)]
    [InlineData("oranda.grid.fetchAll", false)]
    [InlineData("oranda.grid.fetchAll", true)]
    [InlineData("oranda.grid.filterByValue", false)]
    [InlineData("oranda.grid.filterByValue", true)]
    [InlineData("oranda.grid.followForeignKey", false)]
    [InlineData("oranda.grid.followForeignKey", true)]
    public async Task A_query_failure_that_stays_in_the_result_pane_reaches_the_card(string id, bool late)
    {
        var gate = new TaskCompletionSource();
        if (!late)
        {
            gate.SetResult();
        }

        await OnRealGridAsync(id, gate, new InvalidOperationException("boom"), async card =>
        {
            await card.RunCommand.ExecuteAsync(null);
            if (late)
            {
                Assert.Equal(AssistantCommandText.L(AssistantCommandText.Started), card.Status);
                gate.SetResult();
                for (var i = 0; i < 200 && card.Status == AssistantCommandText.L(AssistantCommandText.Started); i++)
                {
                    await Task.Delay(25);
                }
            }

            Assert.Equal(AssistantCommandText.L(AssistantCommandText.Failed), card.Status);
            Assert.True(card.IsFinished);
        });
    }

    /// <summary>결과 영역이 질의를 시작하지도 않고 상태 줄에 까닭만 보인 것을 「실행했습니다」 라고 하지 않는다.</summary>
    [Theory]
    [InlineData("oranda.grid.countRows")]
    [InlineData("oranda.grid.filterByValue")]
    [InlineData("oranda.grid.followForeignKey")]
    public Task A_query_the_result_pane_refuses_is_not_shown_as_run(string id) =>
        OnRealGridAsync(id, new TaskCompletionSource(), new OperationCanceledException(), async card =>
        {
            (ResultGridCommands.CountRows, ResultGridCommands.Filter, ResultGridCommands.OpenRelatedRows) = (null, null, null);

            await card.RunCommand.ExecuteAsync(null);

            Assert.Equal(AssistantCommandText.L(AssistantCommandText.Failed), card.Status);
        });

    /// <summary>실제 그리드 처리기와 결과 영역에 이은 확인 카드. 질의는 <paramref name="gate"/> 가 열린 뒤 <paramref name="outcome"/> 으로 끝난다(취소면 행 수 세기와 모두 가져오기는 성공한다).</summary>
    private static async Task OnRealGridAsync(string id, TaskCompletionSource gate, Exception outcome, Func<AssistantCommandCard, Task> body)
    {
        var (oldActive, oldHost, oldFetch) = (ResultGridCommands.Active, SqlEditorHost.Current, ResultGridCommands.RunFetch);
        var (oldCount, oldFilter, oldRelated) = (ResultGridCommands.CountRows, ResultGridCommands.Filter, ResultGridCommands.OpenRelatedRows);
        var failure = outcome is OperationCanceledException ? null : outcome;
        try
        {
            SqlEditorHost.Current = new SqlEditorHost();
            var tab = SqlEditorHost.Current.OpenTextTab("SELECT * FROM EMP", "t", null);
            var results = new ResultTabsViewModel();
            tab.ResultPane = results;
            var item = results.AddQuery(new OneRowThenMore(gate.Task, failure), "결과 1", new SqlStatement("SELECT * FROM EMP", new TextRange(0, 17), StatementKind.Query));
            await item.Pane!.Model!.LoadFirstPageAsync();
            ResultGridCommands.Active = item.Pane.Model;
            item.Pane.Model!.SelectCell(new GridCell(0, 0));
            ResultGridCommands.CountRows = async (_, _) =>
            {
                await gate.Task;
                return failure is null ? 1 : throw failure;
            };
            ResultGridCommands.Filter = async (_, _) =>
            {
                await gate.Task;
                throw outcome;
            };
            ResultGridCommands.OpenRelatedRows = async (_, _) =>
            {
                await gate.Task;
                throw outcome;
            };
            ResultGridCommands.RunFetch = async (fetch, ct) =>
            {
                try
                {
                    await fetch(ct);
                }
                catch (Exception)
                {
                    // 실행 엔진(ExecutionController.FetchAsync)처럼 기록에만 남긴다.
                }
            };

            var rig = new Rig();
            rig.Commands.Add(id, body: () => new ResultGridCommandHandler().ExecuteAsync(new CommandContext(id, rig.Commands.Keys, null), default));
            Assert.Equal("needs_user", Text(await rig.Call(id), "status"));

            await body(Assert.IsType<AssistantCommandCard>(Assert.Single(rig.Cards)));
        }
        finally
        {
            gate.TrySetResult();
            (ResultGridCommands.Active, SqlEditorHost.Current, ResultGridCommands.RunFetch) = (oldActive, oldHost, oldFetch);
            (ResultGridCommands.CountRows, ResultGridCommands.Filter, ResultGridCommands.OpenRelatedRows) = (oldCount, oldFilter, oldRelated);
        }
    }

    /// <summary>첫 행은 바로, 다음 페이지는 문이 열린 뒤에 준다.</summary>
    private sealed class OneRowThenMore(Task gate, Exception? failure) : IResultSet
    {
        public IReadOnlyList<ResultColumn> Columns { get; } = [new(0, "EMPNO", "NUMBER", ColumnDataKind.Number)];

        public bool IsComplete => false;

        public long? KnownRowCount => null;

        public async Task<ResultPage> GetPageAsync(int pageIndex, CancellationToken ct)
        {
            if (pageIndex == 0)
            {
                return new ResultPage(0, 0, 1, [[1m]]);
            }

            await gate;
            return failure is null ? new ResultPage(pageIndex, 1, 0, [[]]) { IsLast = true } : throw failure;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class OneRow : IResultSet
    {
        public IReadOnlyList<ResultColumn> Columns { get; } = [new(0, "EMPNO", "NUMBER", ColumnDataKind.Number), new(1, "DEPTNO", "NUMBER", ColumnDataKind.Number), new(2, "SAL", "NUMBER", ColumnDataKind.Number)];

        public bool IsComplete => true;

        public long? KnownRowCount => 1;

        public Task<ResultPage> GetPageAsync(int pageIndex, CancellationToken ct) =>
            Task.FromResult(new ResultPage(pageIndex, 0, 1, [[1m], [10m], [100m]]) { IsLast = true });

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ---- 실제 셸 ----

    private static IDisposable Attach(ShellHarness h, List<object> cards) => h.Get<AssistantCardHost>().Attach(Run, cards.Add);

    /// <summary>앱이 처리자를 등록했고, AI 가 실행할 수 있는 명령 가운데 상태가 있는 것은 이것뿐이다(새 토글이 생기면 상태 출처를 정한다).</summary>
    [Fact]
    public Task The_app_registers_the_handler_and_every_runnable_toggle_is_accounted_for() => HeadlessHost.Run(() =>
    {
        using var h = new ShellHarness();

        Assert.Single(h.Get<IEnumerable<IAssistantToolHandler>>(), x => x.ToolName == AssistantToolNames.RunMenuCommand);
        var toggles = h.Get<ICommandRegistry>().Commands
            .Where(c => AssistantCommandGrades.Grade(c.Id) != AssistantCommandGrade.UserOnly && AssistantToggleStates.Read(c.Id, h.Services) is not null)
            .Select(c => c.Id)
            .Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "oranda.exec.toggleBlankLineDelimiter", "oranda.exec.toggleDbmsOutput", "oranda.exec.toggleStatistics",
                "oranda.grid.freezeColumns", "oranda.grid.pinResultTab", "oranda.grid.toggleColumnFilter", "oranda.grid.toggleFilterBar", "oranda.grid.toggleQuickFilter",
                "oranda.grid.toggleRepeatHide", "oranda.grid.toggleTextMode",
                "oranda.monitor.locks.showHistory", "oranda.monitor.locks.toggleAutoRefresh", "oranda.monitor.toggleAutoRefresh", "oranda.monitor.toggleDelta",
                "oranda.plsql.toggleSpecBody", "oranda.window.toggleResultPane",
            ],
            toggles);
    });

    [Fact]
    public Task A_tool_window_opens_and_a_second_call_does_not_close_it() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var docking = h.Get<IShellUi>().Docking;
        docking.HideTool("oranda.panel.binds");
        Assert.False(docking.IsToolVisible("oranda.panel.binds"));

        var first = await CallOn(h.Services, "oranda.panel.binds");

        Assert.Equal("done", Text(first, "status"));
        Assert.True(docking.IsToolVisible("oranda.panel.binds"));
        var text = h.Get<IShellText>();
        Assert.Equal(
            string.Join(" > ", text.Lookup("Menu.view"), text.Lookup("Menu.view.panels"), Text(first, "title")),
            Text(first, "menu_path"));
        Assert.Equal("done", Text(await CallOn(h.Services, "oranda.panel.binds"), "status"));
        Assert.True(docking.IsToolVisible("oranda.panel.binds"));
    });

    /// <summary>관문은 UI 스레드 밖에서 부른다. 앱 기본값이 스스로 UI 스레드로 넘어간다.</summary>
    [Fact]
    public Task A_call_from_another_thread_runs_on_the_ui_thread() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var context = new AiContext("dev", ConnectionEnvironment.Development, AiAccessLevel.Off);
        var session = new AgentSession(new AgentRunScope(Run, new ConnectionProfile("dev", "scott", "h/s"), context));
        var cards = new List<object>();
        var onUi = false;
        using var chat = h.Get<AssistantCardHost>().Attach(Run, card =>
        {
            onUi = Avalonia.Threading.Dispatcher.UIThread.CheckAccess();
            cards.Add(card);
        });

        var output = await Task.Run(async () => await new RunMenuCommandHandler(h.Services)
            .ExecuteAsync(new AssistantToolInvocation(session, new JsonObject { ["id"] = "oranda.tools.keymapPreset.default" }), CancellationToken.None));

        Assert.Equal("needs_user", Text(output, "status"));
        Assert.Single(cards);
        Assert.True(onUi);
    });

    [Theory]
    [InlineData("oranda.panel.extensionTest")] // 개발 빌드에만 있는 창
    [InlineData("oranda.panel.sessionMonitor")] // 도구 창이 아니라 문서 탭(명령으로 연다)
    public Task Windows_that_are_not_in_the_menu_are_refused(string id) => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        Assert.NotNull(h.Get<IToolPanelRegistry>().Find(id));

        AssertRefused(await CallOn(h.Services, id), AgentErrorCodes.CommandDenied);
    });

    [Fact]
    public Task With_no_editor_open_find_does_not_run() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        await h.Get<IEnumerable<IStartupTask>>().OfType<SqlEditorDockWiring>().Single().RunAsync(default);
        await h.Get<ICommandRegistry>().ExecuteAsync("oranda.file.closeAll", h.Get<IContextKeys>());
        HeadlessHost.Pump(4);
        Assert.Empty(SqlEditorHost.Current.Tabs);

        var output = await CallOn(h.Services, "oranda.edit.find");

        AssertRefused(output, AgentErrorCodes.CommandDisabled);
        Assert.Contains("이 명령이 쓰이는 탭", output.ErrorMessage, StringComparison.Ordinal);
    });

    [Fact]
    public Task The_result_pane_toggle_tells_whether_it_is_open_now() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var docking = h.Get<IShellUi>().Docking;
        await h.Get<IEnumerable<IStartupTask>>().OfType<SqlEditorDockWiring>().Single().RunAsync(default); // 편집기 탭 ↔ 문맥 키
        Assert.Equal("done", Text(await CallOn(h.Services, "oranda.file.newSqlEditor"), "status"));
        HeadlessHost.Pump(4);

        for (var i = 0; i < 2; i++)
        {
            var before = docking.IsToolVisible("oranda.panel.results");
            var output = await CallOn(h.Services, "oranda.window.toggleResultPane");
            Assert.False(output.IsError, output.ErrorMessage);
            Assert.Equal(before ? "off" : "on", Text(output, "state"));
            Assert.Equal(!before, docking.IsToolVisible("oranda.panel.results"));
        }
    });

    [Fact]
    public Task A_denied_command_tells_the_shortcut_too() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var shortcut = KeyBindingTable.ForScreen(h.Get<KeymapService>().ShortcutText(RunStatement));
        Assert.False(string.IsNullOrEmpty(shortcut));

        Assert.Contains(shortcut!, (await CallOn(h.Services, RunStatement)).ErrorMessage, StringComparison.Ordinal);
    });

    /// <summary>처리기는 활성 문서의 모니터에만 동작한다. 모니터 탭이 뒤에 있어도 조용히 아무 일도 안 하지 않고 그 탭을 앞으로 가져온다.</summary>
    [Fact]
    public Task A_monitor_command_acts_on_the_open_monitor_even_when_another_tab_is_in_front() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var cards = new List<object>();
        using var chat = Attach(h, cards);
        var docking = h.Get<IShellUi>().Docking;
        var monitor = docking.OpenDocument(SessionMonitorCommands.PanelId)!;
        var vm = Assert.IsType<SessionMonitorViewModel>(monitor.Panel);
        h.Get<ContextKeyService>().Set("monitorSessionOpen", true);
        docking.OpenDocument("oranda.panel.lockMonitor");
        Assert.NotSame(monitor, docking.ActiveDocument);
        var before = vm.DeltaMode;

        var output = await CallOn(h.Services, "oranda.monitor.toggleDelta");
        Assert.Equal("needs_user", Text(output, "status"));
        Assert.Equal(before ? "on" : "off", Text(output, "state")); // 아직 바꾸지 않았다
        var card = Assert.IsType<AssistantCommandCard>(Assert.Single(cards));
        await card.RunCommand.ExecuteAsync(null);

        Assert.NotEqual(before, vm.DeltaMode);
        Assert.Same(monitor, docking.ActiveDocument);
        Assert.True(card.IsFinished);
    });

    /// <summary>확인 등급 토글: 이미 원하는 상태면 카드도 남기지 않는다. 카드는 누를 때 다시 보고, 그 사이 사람이 바꿨으면 실행하지 않는다.</summary>
    [Fact]
    public Task The_card_of_a_toggle_keeps_the_wanted_state() => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var cards = new List<object>();
        using var chat = Attach(h, cards);
        var vm = Assert.IsType<SessionMonitorViewModel>(h.Get<IShellUi>().Docking.OpenDocument(SessionMonitorCommands.PanelId)!.Panel);
        h.Get<ContextKeyService>().Set("monitorSessionOpen", true);
        vm.DeltaMode = false;

        Assert.Equal("unchanged", Text(await CallOn(h.Services, "oranda.monitor.toggleDelta", state: "off"), "status"));
        Assert.Empty(cards);

        var output = await CallOn(h.Services, "oranda.monitor.toggleDelta", state: "on");
        Assert.Equal("needs_user", Text(output, "status"));
        Assert.Equal("off", Text(output, "state"));
        var card = Assert.IsType<AssistantCommandCard>(Assert.Single(cards));
        Assert.False(card.HasNote); // 지금 상태를 안다

        vm.DeltaMode = true; // 사람이 화면에서 먼저 켰다
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(vm.DeltaMode);
        Assert.Equal(AssistantCommandText.L(AssistantCommandText.AlreadyThere), card.Status);
        Assert.True(card.IsFinished);

        vm.DeltaMode = false;
        await CallOn(h.Services, "oranda.monitor.toggleDelta", state: "on");
        await Assert.IsType<AssistantCommandCard>(cards[^1]).RunCommand.ExecuteAsync(null);
        Assert.True(vm.DeltaMode);
    });
}
