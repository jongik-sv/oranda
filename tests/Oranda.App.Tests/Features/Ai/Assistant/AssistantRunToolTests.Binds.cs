using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Run;
using Oranda.Core.Execution;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 기능 5(사용자 결정 2026-12-21): 「:id 에 100 넣고 돌려」 — run_tab 의 binds 는 카드에 보이고 누를 때만 바인드 목록에 넣고 실행한다.
/// set_binds 는 목록에 넣기만 하고(실행·카드 없음), get_binds 는 이름·형식을 읽는다. 운영 + 클라우드 모델이면 바인드 이름을 더듬을 수 없다.
/// </summary>
public sealed partial class AssistantRunToolTests
{
    private const string BindSql = "SELECT n FROM sample_orders WHERE n = :ID";

    // ---------------------------------------------------------------- run_tab binds

    [Fact]
    public Task Run_card_shows_the_bind_values_and_fills_them_only_when_pressed() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql);

        var made = Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["id"] = 100 } }));

        Assert.Equal("needs_user", (string?)made["status"]);
        var card = chat.Card(0);
        Assert.Contains(":ID = 100", card.Detail, StringComparison.Ordinal);
        Assert.Contains(AssistantRunText.BindsHeader, card.Detail, StringComparison.Ordinal);
        Assert.True(chat.Env.Tab.Binds.Find("ID") is null or { Text.Length: 0 }); // 누르기 전에는 넣지 않는다
        Assert.Empty(chat.Env.Rig.Exec.Statements);

        await card.ActCommand.ExecuteAsync(null);

        Assert.Equal("100", chat.Env.Tab.Binds.Find("ID")!.Text);
        Assert.Equal(BindDataType.Number, chat.Env.Tab.Binds.Find("ID")!.Type);
        Assert.Single(chat.Env.Rig.Exec.Statements);
        Assert.Equal(BindDataType.Number, chat.Env.Rig.Exec.LastBinds!["ID"].Type);
        Assert.StartsWith("실행했습니다", card.Status, StringComparison.Ordinal);
    });

    [Fact]
    public Task Typed_date_bind_is_shown_with_its_type_on_the_card() => Ui.Run(async () =>
    {
        using var chat = Open("SELECT n FROM sample_orders WHERE order_dt = :FROM_DT");

        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["FROM_DT"] = new JsonObject { ["value"] = "20261101", ["type"] = "date" } } }));
        var card = chat.Card(0);
        await card.ActCommand.ExecuteAsync(null);

        Assert.Contains(":FROM_DT = 20261101 (date)", card.Detail, StringComparison.Ordinal);
        Assert.Equal((BindDataType.Date, "2026-11-01 00:00:00"), (chat.Env.Tab.Binds.Find("FROM_DT")!.Type, chat.Env.Tab.Binds.Find("FROM_DT")!.Text));
    });

    [Fact]
    public Task Wrong_bind_name_on_a_readable_connection_goes_back_to_the_model_without_a_card() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql);

        var unknown = await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["CUST_ID"] = 1 } });
        var shape = await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["ID"] = new JsonArray(1) } });

        Assert.Equal(AgentErrorCodes.BindInvalid, Chat.Code(unknown));
        Assert.Equal(AgentErrorCodes.InvalidArguments, Chat.Code(shape));
        Assert.Empty(chat.Cards);
    });

    [Fact]
    public Task Production_cloud_chat_gets_no_bind_check_and_the_press_refuses_values_that_do_not_fit() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql, ConnectionEnvironment.Production, new LiteralVault(), mask: true);

        // 운영 + 클라우드 모델: 이름을 더듬지 못하게 모르는 이름도 카드를 만든다(결과는 카드에만).
        var made = Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["CUST_ID"] = 1 } }));
        Assert.Equal("needs_user", (string?)made["status"]);

        var card = chat.Card(0);
        await card.ActCommand.ExecuteAsync(null);

        Assert.Equal(AssistantRunText.BindsInvalid, card.Status);
        Assert.Null(chat.Env.Tab.Binds.Find("CUST_ID"));
        Assert.Empty(chat.Env.Rig.Exec.Statements);
    });

    [Fact]
    public Task Production_cloud_run_with_good_binds_runs_after_the_press() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql, ConnectionEnvironment.Production, new LiteralVault(), mask: true);

        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["ID"] = 7 } }));
        var card = chat.Card(0);
        await card.ActCommand.ExecuteAsync(null);

        Assert.Equal("7", chat.Env.Tab.Binds.Find("ID")!.Text);
        Assert.Single(chat.Env.Rig.Exec.Statements);
    });

    [Fact]
    public Task Tab_changed_after_the_card_fills_nothing_and_runs_nothing() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql);
        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["ID"] = 100 } }));
        chat.Env.Tab.Document.Insert(0, " ");

        var card = chat.Card(0);
        await card.ActCommand.ExecuteAsync(null);

        Assert.Equal(AssistantRunText.Stale, card.Status);
        Assert.True(chat.Env.Tab.Binds.Find("ID") is null or { Text.Length: 0 });
        Assert.Empty(chat.Env.Rig.Exec.Statements);
    });

    [Fact]
    public Task Masked_chat_bind_placeholder_is_shown_and_filled_as_the_real_value() => Ui.Run(async () =>
    {
        var vault = new LiteralVault();
        var placeholder = vault.Add("100");
        using var chat = Open(BindSql, vault: vault, mask: true);

        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["ID"] = placeholder } }));
        var card = chat.Card(0);
        await card.ActCommand.ExecuteAsync(null);

        Assert.Contains(":ID = 100", card.Detail, StringComparison.Ordinal);
        Assert.Equal("100", chat.Env.Tab.Binds.Find("ID")!.Text);
    });

    [Fact]
    public Task Same_run_with_other_bind_values_is_a_new_card() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql);

        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["ID"] = 1 } }));
        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["ID"] = 1 } }));
        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["binds"] = new JsonObject { ["ID"] = 2 } }));

        Assert.Equal(2, chat.Cards.Count);
    });

    // ---------------------------------------------------------------- set_binds · get_binds

    [Fact]
    public Task Set_binds_fills_the_list_without_running_and_shows_values_only_at_query_rows() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql);

        var plan = Chat.Result(await chat.CallAsync(AppToolNames.SetBinds, new JsonObject { ["binds"] = new JsonObject { ["ID"] = 100 } }));

        Assert.Equal("set", (string?)plan["status"]);
        Assert.Equal("100", chat.Env.Tab.Binds.Find("ID")!.Text);
        var bind = plan["binds"]!.AsArray().Single()!;
        Assert.Equal(("ID", true), ((string?)bind["name"], (bool)bind["has_value"]!));
        Assert.Null(bind["value"]); // 대화 접속 수준 Plan: 값은 보이지 않는다
        Assert.Empty(chat.Env.Rig.Exec.Statements);
        Assert.Empty(chat.Cards);

        SetLevel(chat, AiAccessLevel.QueryRows);
        var rows = Chat.Result(await chat.CallAsync(AppToolNames.GetBinds, []));
        Assert.Equal("100", (string?)rows["binds"]!.AsArray().Single()!["value"]);
    });

    [Fact]
    public Task Set_binds_refuses_a_wrong_name_a_stale_version_another_connection_and_access_off() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql);
        var other = chat.Env.Rig.Host.NewDocument(BindSql);
        other.ConnectionProfileId = Guid.NewGuid();
        var old = chat.Env.Tab.Version;

        Assert.Equal(AgentErrorCodes.BindInvalid, Chat.Code(await chat.CallAsync(AppToolNames.SetBinds, new JsonObject { ["tab"] = chat.Env.Tab.TabId.ToString(), ["binds"] = new JsonObject { ["NOPE"] = 1 } })));
        Assert.Equal(AgentErrorCodes.Locked, Chat.Code(await chat.CallAsync(AppToolNames.SetBinds, new JsonObject { ["tab"] = other.TabId.ToString(), ["binds"] = new JsonObject { ["ID"] = 1 } })));

        chat.Env.Tab.Document.Insert(0, " ");
        var stale = Chat.Result(await chat.CallAsync(AppToolNames.SetBinds, new JsonObject { ["tab"] = chat.Env.Tab.TabId.ToString(), ["binds"] = new JsonObject { ["ID"] = 1 }, ["base_version"] = old }));
        Assert.Equal("stale", (string?)stale["status"]);

        SetLevel(chat, AiAccessLevel.Off);
        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.SetBinds, new JsonObject { ["tab"] = chat.Env.Tab.TabId.ToString(), ["binds"] = new JsonObject { ["ID"] = 1 } })));

        Assert.True(chat.Env.Tab.Binds.Find("ID") is null or { Text.Length: 0 });
        Assert.True(other.Binds.Find("ID") is null or { Text.Length: 0 });
    });

    [Fact]
    public Task Production_cloud_chat_cannot_read_or_set_bind_names() => Ui.Run(async () =>
    {
        using var chat = Open(BindSql, ConnectionEnvironment.Production, new LiteralVault(), mask: true);

        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(await chat.CallAsync(AppToolNames.GetBinds, [])));
        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(await chat.CallAsync(AppToolNames.SetBinds, new JsonObject { ["binds"] = new JsonObject { ["ID"] = 1 } })));
        Assert.True(chat.Env.Tab.Binds.Find("ID") is null or { Text.Length: 0 });
    });

    [Fact]
    public Task Get_binds_lists_names_and_types_of_the_front_tab_and_refuses_other_tabs() => Ui.Run(async () =>
    {
        using var chat = Open("SELECT n FROM sample_orders WHERE n = :ID AND d = :FROM_DT");
        var other = chat.Env.Rig.Host.NewDocument(BindSql);
        other.ConnectionProfileId = Guid.NewGuid();
        chat.Env.Rig.Host.Active = chat.Env.Tab;

        var binds = Chat.Result(await chat.CallAsync(AppToolNames.GetBinds, []))["binds"]!.AsArray();

        Assert.Equal(["ID", "FROM_DT"], binds.Select(b => (string?)b!["name"]));
        Assert.All(binds, b => Assert.False((bool)b!["has_value"]!));
        Assert.Equal(AgentErrorCodes.Locked, Chat.Code(await chat.CallAsync(AppToolNames.GetBinds, new JsonObject { ["tab"] = other.TabId.ToString() })));
        Assert.Equal(AgentErrorCodes.TabNotFound, Chat.Code(await chat.CallAsync(AppToolNames.GetBinds, new JsonObject { ["tab"] = Guid.NewGuid().ToString() })));
    });
}
