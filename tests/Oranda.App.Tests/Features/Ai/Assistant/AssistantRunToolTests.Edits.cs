using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Run;
using Oranda.App.Shell.Composition;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 기능 10(사용자 결정 2026-12-21): 「이 쿼리 정리하고 문법 봐줘」 — check_sql·format_sql 로 앞 탭을 검사·정리하고 propose_edit 로 제안한다.
/// 제안은 탭 위 알림에서 사람이 받아들여야 들어간다. 리터럴을 가리는 대화는 가린 글로 검사·정리하고, 제안의 자리표시는 원래 값으로 들어간다.
/// </summary>
public sealed partial class AssistantRunToolTests
{
    /// <summary>실제 언어 도구(check_sql·format_sql 처리자)를 꺼낼 셸 컨테이너.</summary>
    private static readonly Lazy<ServiceContainer> LanguageServices = new(() =>
    {
        var container = AppComposition.Create(new AppCompositionOptions { DataDirectory = Path.Combine(Path.GetTempPath(), "oranda-chat-edit-" + Guid.NewGuid().ToString("N")) });
        _ = container.GetService<AssistantRunToolTests>(); // 등록되지 않은 형식을 물어 지연 어셈블리(언어 도구)를 훑게 한다(앱은 편집기를 열 때 훑는다)
        return container;
    });

    private static IAppToolHandler? LanguageTool(string name) => AssistantSqlInput.Tool(LanguageServices.Value, name);

    private const string Messy = "select n from sample_orders where stat_cd = 'A'";

    /// <summary>비교 창에서 「받아들이기」 를 누르는 사람.</summary>
    private sealed class AcceptingDialogs : Oranda.App.Features.SqlEditor.IEditorDialogs
    {
        public Task<string?> PickOpenFileAsync(CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> PickSaveFileAsync(string suggestedName, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> PromptAsync(string title, string initial, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<string?> ChooseAsync(string title, IReadOnlyList<string> items, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<bool> ConfirmAsync(string message, CancellationToken ct) => Task.FromResult(false);

        public Task<bool> PreviewEditAsync(string title, string before, string after, CancellationToken ct) => Task.FromResult(true);
    }

    [Fact]
    public Task Format_check_and_propose_change_the_front_tab_only_after_the_person_accepts() => Ui.Run(async () =>
    {
        using var chat = Open(Messy);

        var formatted = Chat.Result(await chat.CallAsync(AppToolNames.FormatSql, []));
        var checkedSql = Chat.Result(await chat.CallAsync(AppToolNames.CheckSql, []));

        var text = (string)formatted["text"]!;
        Assert.True((bool)formatted["changed"]!);
        Assert.Contains("'A'", text, StringComparison.Ordinal); // 가리지 않는 대화
        Assert.Equal(chat.Env.Tab.TabId.ToString(), (string?)formatted["tab_id"]);
        Assert.Equal(chat.Env.Tab.Version, (long)formatted["version"]!);
        Assert.Single(checkedSql["statements"]!.AsArray());
        Assert.Equal(chat.Env.Tab.Version, (long)checkedSql["version"]!);

        var proposed = Chat.Result(await chat.CallAsync(AppToolNames.ProposeEdit, new JsonObject
        {
            ["base_version"] = (long)formatted["version"]!,
            ["new_text"] = text,
            ["reason"] = "키워드를 대문자로 맞췄습니다.",
        }));

        Assert.Equal("pending", (string?)proposed["status"]);
        Assert.Null(proposed["final_text"]);
        Assert.Equal(Messy, chat.Env.Tab.Text); // 받아들이기 전에는 그대로
        var bar = chat.Env.Tab.AgentBar!;
        chat.Env.Rig.Host.Dialogs = new AcceptingDialogs();
        Assert.Contains("Oranda AI", bar.Headline, StringComparison.Ordinal);
        Assert.Equal("키워드를 대문자로 맞췄습니다.", bar.Detail);

        await bar.AcceptCommand.ExecuteAsync(null);

        Assert.Equal(text, chat.Env.Tab.Text);
    });

    [Fact]
    public Task Check_reports_syntax_errors_of_the_given_sql_without_a_tab() => Ui.Run(async () =>
    {
        using var chat = Open();

        var result = Chat.Result(await chat.CallAsync(AppToolNames.CheckSql, new JsonObject { ["sql"] = "SELECT n FROM WHERE n = :ID" }));

        Assert.NotEmpty(result["diagnostics"]!.AsArray());
        Assert.Contains(result["binds"]!.AsArray(), b => string.Equals((string?)b, "ID", StringComparison.OrdinalIgnoreCase));
        Assert.Null(result["tab_id"]);
    });

    [Fact]
    public Task Stale_proposal_puts_up_no_notice_and_changes_nothing() => Ui.Run(async () =>
    {
        using var chat = Open(Messy);
        var old = chat.Env.Tab.Version;
        chat.Env.Tab.Document.Insert(0, " ");

        var proposed = Chat.Result(await chat.CallAsync(AppToolNames.ProposeEdit, new JsonObject { ["base_version"] = old, ["new_text"] = "SELECT 1 FROM dual" }));

        Assert.Equal("stale", (string?)proposed["status"]);
        Assert.Equal(chat.Env.Tab.Version, (long)proposed["version"]!);
        Assert.True(chat.Env.Tab.AgentBar is null || chat.Env.Tab.AgentBar.Items.Count == 0);
        Assert.Equal(" " + Messy, chat.Env.Tab.Text);
    });

    [Fact]
    public Task Masked_chat_formats_with_placeholders_and_the_accepted_proposal_has_the_real_values() => Ui.Run(async () =>
    {
        var vault = new LiteralVault();
        using var chat = Open(Messy, vault: vault, mask: true);

        var formatted = Chat.Result(await chat.CallAsync(AppToolNames.FormatSql, []));
        var checkedSql = Chat.Result(await chat.CallAsync(AppToolNames.CheckSql, []));

        var text = (string)formatted["text"]!;
        Assert.DoesNotContain("'A'", text, StringComparison.Ordinal);
        Assert.Contains(":v1", text, StringComparison.Ordinal);
        Assert.DoesNotContain(checkedSql["binds"]!.AsArray(), b => ((string?)b)!.Contains("v1", StringComparison.OrdinalIgnoreCase)); // 자리표시는 바인드가 아니다
        Assert.DoesNotContain("'A'", checkedSql.ToJsonString(), StringComparison.Ordinal);

        Chat.Result(await chat.CallAsync(AppToolNames.ProposeEdit, new JsonObject
        {
            ["base_version"] = (long)formatted["version"]!,
            ["new_text"] = text,
            ["reason"] = "STAT_CD = :v1 조건은 그대로 둡니다.",
        }));
        var bar = chat.Env.Tab.AgentBar!;
        chat.Env.Rig.Host.Dialogs = new AcceptingDialogs();
        Assert.Contains("'A'", bar.Detail, StringComparison.Ordinal); // 사람에게는 원래 값
        await bar.AcceptCommand.ExecuteAsync(null);

        Assert.Contains("'A'", chat.Env.Tab.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(":v1", chat.Env.Tab.Text, StringComparison.Ordinal);
        Assert.NotEqual(Messy, chat.Env.Tab.Text); // 정리한 글이 들어갔다
    });

    [Fact]
    public Task Masked_chat_masks_sql_given_by_the_model_too() => Ui.Run(async () =>
    {
        var vault = new LiteralVault();
        var placeholder = vault.Add("'SECRET'");
        using var chat = Open(vault: vault, mask: true);

        var result = Chat.Result(await chat.CallAsync(AppToolNames.FormatSql, new JsonObject { ["sql"] = $"select a from t where b = {placeholder}" }));

        Assert.DoesNotContain("SECRET", result.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(placeholder, (string)result["text"]!, StringComparison.Ordinal);
    });

    [Fact]
    public Task Production_cloud_chat_cannot_read_check_or_change_the_tab() => Ui.Run(async () =>
    {
        using var chat = Open(Messy, ConnectionEnvironment.Production, new LiteralVault(), mask: true);

        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(await chat.CallAsync(AppToolNames.FormatSql, [])));
        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(await chat.CallAsync(AppToolNames.CheckSql, [])));
        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(await chat.CallAsync(AppToolNames.ProposeEdit, new JsonObject { ["base_version"] = chat.Env.Tab.Version, ["new_text"] = "SELECT 1 FROM dual" })));
        Assert.Equal(Messy, chat.Env.Tab.Text);
        Assert.True(chat.Env.Tab.AgentBar is null || chat.Env.Tab.AgentBar.Items.Count == 0);
    });

    [Fact]
    public Task Edit_tools_refuse_tabs_of_another_connection_read_only_tabs_and_access_off() => Ui.Run(async () =>
    {
        using var chat = Open(Messy);
        var other = chat.Env.Rig.Host.NewDocument(Messy);
        other.ConnectionProfileId = Guid.NewGuid();
        chat.Env.Rig.Host.Active = chat.Env.Tab;

        Assert.Equal(AgentErrorCodes.Locked, Chat.Code(await chat.CallAsync(AppToolNames.FormatSql, new JsonObject { ["tab"] = other.TabId.ToString() })));
        Assert.Equal(AgentErrorCodes.Locked, Chat.Code(await chat.CallAsync(AppToolNames.ProposeEdit, new JsonObject { ["tab"] = other.TabId.ToString(), ["base_version"] = other.Version, ["new_text"] = "x" })));
        Assert.Equal(AgentErrorCodes.TabNotFound, Chat.Code(await chat.CallAsync(AppToolNames.CheckSql, new JsonObject { ["tab"] = Guid.NewGuid().ToString() })));

        chat.Env.Tab.IsReadOnly = true;
        Assert.Equal(AgentErrorCodes.ReadOnly, Chat.Code(await chat.CallAsync(AppToolNames.ProposeEdit, new JsonObject { ["base_version"] = chat.Env.Tab.Version, ["new_text"] = "x" })));

        SetLevel(chat, AiAccessLevel.Off);
        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.FormatSql, [])));
        Assert.Equal(Messy, chat.Env.Tab.Text);
    });
}
