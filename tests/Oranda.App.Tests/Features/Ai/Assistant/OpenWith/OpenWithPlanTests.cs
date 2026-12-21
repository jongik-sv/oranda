using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;

namespace Oranda.App.Tests.Features.Ai.Assistant.OpenWith;

/// <summary>기능 4 「이 SQL 실행계획 보여줘」: <c>open_with</c> form plan(ai-chat-1221 레인 B).</summary>
public class OpenWithPlanTests
{
    private const string Sql = "SELECT * FROM emp WHERE deptno = 10";

    [Fact]
    public async Task Given_sql_goes_to_a_new_tab_of_this_connection_and_the_plan_window_shows_it()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk();
        var profile = OpenWithRig.Dev();

        var output = await OpenWithRig.CallAsync(Form(rig, desk), OpenWithRig.Session(profile), new JsonObject { ["form"] = "plan", ["sql"] = Sql });

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.Equal("plan", OpenWithRig.Text(output, "form"));
        Assert.True(output.Result!["new_tab"]!.GetValue<bool>());
        Assert.Contains("explain_plan", OpenWithRig.Text(output, "next"), StringComparison.Ordinal);
        Assert.Equal("form=plan,status=done", output.AuditNote);
        Assert.Equal([(Sql, profile.Id)], desk.NewTabs);
        Assert.Equal(["새 탭"], desk.Explained);
        Assert.Empty(rig.Cards);
    }

    [Fact]
    public async Task Without_sql_the_statement_at_the_cursor_of_the_front_tab_is_used()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk { FrontTab = new PlanTab(new object(), "쿼리 1", Guid.NewGuid()) };

        var output = await OpenWithRig.CallAsync(Form(rig, desk), OpenWithRig.Session(OpenWithRig.Dev()), new JsonObject { ["form"] = "plan" });

        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.Equal("쿼리 1", OpenWithRig.Text(output, "tab"));
        Assert.False(output.Result!["new_tab"]!.GetValue<bool>());
        Assert.Empty(desk.NewTabs);
        Assert.Equal(["쿼리 1"], desk.Explained);
    }

    [Fact]
    public async Task Without_a_front_tab_or_with_a_tab_of_another_connection_nothing_is_opened()
    {
        var rig = new OpenWithRig();
        var none = new FakePlanDesk();
        var session = OpenWithRig.Session(OpenWithRig.Dev());

        var noTab = await OpenWithRig.CallAsync(Form(rig, none), session, new JsonObject { ["form"] = "plan" });
        Assert.Equal(AgentErrorCodes.NoStatement, noTab.ErrorCode);

        var other = new FakePlanDesk { FrontTab = new PlanTab(new object(), "쿼리 2", Guid.NewGuid()), Why = OpenWithText.TabOtherConnection };
        var refused = await OpenWithRig.CallAsync(Form(rig, other), session, new JsonObject { ["form"] = "plan" });
        Assert.Equal(AgentErrorCodes.Connection, refused.ErrorCode);
        Assert.Contains("Pass the statement as sql", refused.ErrorMessage, StringComparison.Ordinal);

        var empty = new FakePlanDesk { FrontTab = new PlanTab(new object(), "쿼리 3", Guid.NewGuid()), Why = OpenWithText.NoStatementAtCaret };
        Assert.Equal(AgentErrorCodes.NoStatement, (await OpenWithRig.CallAsync(Form(rig, empty), session, new JsonObject { ["form"] = "plan" })).ErrorCode);
        Assert.Empty(other.Explained);
        Assert.Empty(empty.Explained);
    }

    [Fact]
    public async Task A_level_below_plan_or_explain_plan_turned_off_refuses_before_touching_any_tab()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk();

        var low = await OpenWithRig.CallAsync(Form(rig, desk), OpenWithRig.Session(OpenWithRig.Dev(level: AiAccessLevel.Metadata)), new JsonObject { ["form"] = "plan", ["sql"] = Sql });
        Assert.Equal(AgentErrorCodes.Level, low.ErrorCode);
        Assert.Contains("Plan", low.ErrorMessage, StringComparison.Ordinal);

        var off = await OpenWithRig.CallAsync(Form(rig, desk), OpenWithRig.Session(OpenWithRig.Dev(explain: false)), new JsonObject { ["form"] = "plan", ["sql"] = Sql });
        Assert.Equal(AgentErrorCodes.ExplainPlanDisabled, off.ErrorCode);

        Assert.Empty(desk.NewTabs);
        Assert.Empty(desk.Explained);
    }

    [Fact]
    public async Task A_plan_the_server_did_not_make_is_reported_as_not_done()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk { Failure = new PlanFailure(OpenWithText.PlanFailed, "the server did not return a plan") };

        var output = await OpenWithRig.CallAsync(Form(rig, desk), OpenWithRig.Session(OpenWithRig.Dev()), new JsonObject { ["form"] = "plan", ["sql"] = Sql });

        Assert.Equal(AgentErrorCodes.ToolFailed, output.ErrorCode);
        Assert.Contains("did not show a plan", output.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_production_connection_always_asks_with_a_card_and_explains_only_when_pressed()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk();
        var profile = OpenWithRig.Prod();

        var output = await OpenWithRig.CallAsync(Form(rig, desk), OpenWithRig.Session(profile), new JsonObject { ["form"] = "plan", ["sql"] = Sql });

        Assert.Equal("needs_user", OpenWithRig.Text(output, "status"));
        Assert.Equal("form=plan,status=needs_user", output.AuditNote);
        Assert.Empty(desk.NewTabs);
        var card = rig.Card();
        Assert.Equal(OpenWithText.PlanTitle, card.Title);
        Assert.Contains("운영 접속", card.Note, StringComparison.Ordinal);
        Assert.Contains("prod", card.TargetText, StringComparison.Ordinal);

        await card.RunCommand.ExecuteAsync(null);

        Assert.Equal([(Sql, profile.Id)], desk.NewTabs);
        Assert.Single(desk.Explained);
        Assert.True(card.IsFinished);
    }

    [Fact]
    public async Task A_card_for_the_front_tab_checks_the_tab_again_when_pressed()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk { FrontTab = new PlanTab(new object(), "쿼리 1", Guid.NewGuid()) };

        await OpenWithRig.CallAsync(Form(rig, desk), OpenWithRig.Session(OpenWithRig.Prod()), new JsonObject { ["form"] = "plan" });
        desk.Why = OpenWithText.TabClosed;
        var card = rig.Card();
        await card.RunCommand.ExecuteAsync(null);

        Assert.Empty(desk.Explained);
        Assert.False(card.IsFinished); // 까닭을 고친 뒤 다시 누를 수 있다
        Assert.Contains(OpenWithText.TabClosed, card.Status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_chat_to_ask_in_a_production_request_is_not_opened()
    {
        var rig = new OpenWithRig();
        rig.CloseChat();

        var output = await OpenWithRig.CallAsync(Form(rig, new FakePlanDesk()), OpenWithRig.Session(OpenWithRig.Prod()), new JsonObject { ["form"] = "plan", ["sql"] = Sql });

        Assert.Equal(AgentErrorCodes.ToolFailed, output.ErrorCode);
        Assert.Contains("no open chat", output.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Masked_literals_in_the_sql_are_restored_before_the_tab_gets_the_text()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk();
        var vault = new LiteralVault();
        var placeholder = vault.Add("'SALES'");

        await OpenWithRig.CallAsync(Form(rig, desk), OpenWithRig.Session(OpenWithRig.Dev(), vault, masks: true),
            new JsonObject { ["form"] = "plan", ["sql"] = "SELECT * FROM dept WHERE dname = " + placeholder });

        Assert.Equal("SELECT * FROM dept WHERE dname = 'SALES'", Assert.Single(desk.NewTabs).Sql);
    }

    [Fact]
    public async Task An_unknown_form_or_an_argument_of_another_form_is_refused()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk();
        var session = OpenWithRig.Session(OpenWithRig.Dev());

        var unknown = await OpenWithRig.CallAsync(Form(rig, desk), session, new JsonObject { ["form"] = "spreadsheet" });
        Assert.Equal(AgentErrorCodes.InvalidArguments, unknown.ErrorCode);

        var stray = await OpenWithRig.CallAsync(Form(rig, desk), session, new JsonObject { ["form"] = "plan", ["owners"] = new JsonArray("APP") });
        Assert.Equal(AgentErrorCodes.InvalidArguments, stray.ErrorCode);
        Assert.Contains("owners", stray.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(desk.Explained);
    }

    [Fact]
    public async Task The_gate_lists_open_with_for_the_general_chat_and_routes_the_call_to_the_handler()
    {
        var rig = new OpenWithRig();
        var desk = new FakePlanDesk();
        var gate = AssistantTestGate.Create(new CountingDatabase(), [new OpenWithHandler([Form(rig, desk)])]);
        var profile = OpenWithRig.Dev();
        var session = new AgentSession(new AgentRunScope(OpenWithRig.Run, profile,
            new Oranda.Core.Ai.Contracts.AiContext(profile.Name, profile.Environment, AiAccessLevel.Plan)) { Assistant = true });

        Assert.Contains(AssistantOpenNames.OpenWith, gate.ListTools(session).Select(t => t.Name));
        var response = await gate.CallToolAsync(session, AssistantOpenNames.OpenWith, new JsonObject { ["form"] = "plan", ["sql"] = Sql }, default);

        Assert.False(response.Result.IsError);
        Assert.Single(desk.Explained);
    }

    private static OpenPlanForm Form(OpenWithRig rig, FakePlanDesk desk) => new(rig) { Desk = desk };

    private sealed class FakePlanDesk : IPlanDesk
    {
        public PlanTab? FrontTab { get; set; }

        public string? Why { get; set; }

        public PlanFailure? Failure { get; set; }

        public List<(string Sql, Guid Profile)> NewTabs { get; } = [];

        public List<string> Explained { get; } = [];

        public PlanTab? Front() => FrontTab;

        public string? Recheck(PlanTab tab, Guid profileId) => Why;

        public PlanTab NewTab(string sql, Guid profileId)
        {
            NewTabs.Add((sql, profileId));
            return new PlanTab(new object(), "새 탭", Guid.NewGuid());
        }

        public Task<PlanFailure?> ExplainAsync(PlanTab tab, Guid profileId, CancellationToken ct)
        {
            if (Failure is null)
            {
                Explained.Add(tab.Title);
            }

            return Task.FromResult(Failure);
        }
    }
}
