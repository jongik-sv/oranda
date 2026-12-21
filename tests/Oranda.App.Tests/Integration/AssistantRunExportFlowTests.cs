using System.IO.Compression;
using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Run;
using Oranda.App.Features.Ai.External.Editor;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.Execution;
using Oranda.App.Tests.Features.Ai.Assistant;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;

namespace Oranda.App.Tests.Integration;

/// <summary>
/// 앱 안 대화의 「돌려서 엑셀로」(사용자 결정 2026-12-21)를 실제 Oracle 로: 사전 뷰(ALL_TAB_COLUMNS·ALL_TAB_COMMENTS·ALL_COL_COMMENTS)를 읽는
/// 보고된 모양의 쿼리를 new_tab 으로 쓰고, 실행 카드·저장 카드를 눌러 xlsx 를 만든다. 실제 관문·실제 가드(사전 뷰를 받아들이는지)·실제 실행·실제 내보내기.
/// 시험 객체는 <see cref="ItDb"/> 의 임시 계정 안(<c>ORT_AR_</c> 이름). 맥에서는 돌리지 않는다(공유 DB) — win144 가 돌린다.
/// </summary>
[Trait("Category", "Integration")]
[Collection("GridEditStatics")]
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed class AssistantRunExportFlowTests(ItDb db) : IClassFixture<ItDb>, IDisposable
{
    private const string RunId = "run-it-chat";

    private static readonly object SeedLock = new();
    private static bool _seeded;

    private readonly string _folder = Directory.CreateTempSubdirectory("oranda-it-chat-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>보고된 예의 모양: TB_ 대신 ORT_AR_ 테이블의 컬럼·주석·테이블명, 감사 컬럼 제외, LIKE … ESCAPE.</summary>
    private const string ReportQuery =
        "SELECT c.table_name, tc.comments AS table_comment, c.column_name, cc.comments AS column_comment\n"
        + "FROM all_tab_columns c\n"
        + "LEFT JOIN all_tab_comments tc ON tc.owner = c.owner AND tc.table_name = c.table_name\n"
        + "LEFT JOIN all_col_comments cc ON cc.owner = c.owner AND cc.table_name = c.table_name AND cc.column_name = c.column_name\n"
        + "WHERE c.owner = USER AND c.table_name LIKE 'ORT\\_AR\\_%' ESCAPE '\\'\n"
        + "  AND c.column_name NOT IN ('REG_ID', 'REG_DT', 'UPD_ID', 'UPD_DT')\n"
        + "ORDER BY c.table_name, c.column_id";

    private void Seed()
    {
        lock (SeedLock)
        {
            if (_seeded)
            {
                return;
            }

            db.Exec("create table ORT_AR_ORDER (ord_id number primary key, ord_nm varchar2(30), reg_id varchar2(20), reg_dt date)");
            db.Exec("comment on table ORT_AR_ORDER is '주문'");
            db.Exec("comment on column ORT_AR_ORDER.ord_nm is '주문명'");
            db.Exec("create table ORT_AR_ITEM (item_id number, item_nm varchar2(30), upd_dt date)");
            _seeded = true;
        }
    }

    private sealed class Picker(string? path) : IAssistantSavePicker
    {
        public Task<string?> PickFileAsync(string suggestedName, string format, CancellationToken ct) => Task.FromResult(path);

        public Task<string?> PickFolderAsync(CancellationToken ct) => Task.FromResult<string?>(null);
    }

    private sealed class Chat : IDisposable
    {
        private readonly IDisposable _cards;
        private readonly IDisposable _scope;

        public Chat(FlowRig rig, ConnectionProfile profile, string path, LiteralVault? vault)
        {
            var c = rig.Container;
            _cards = CardHost.Attach(RunId, Cards.Add);
            _scope = CardHost.Runs.Attach(RunId, new AssistantRunInfo(profile.Id, vault, vault is not null, LocalAi: false));
            Func<Guid, CancellationToken, Task<ConnectionProfile?>> profiles = (id, _) => Task.FromResult<ConnectionProfile?>(id == profile.Id ? profile : null);
            var newTab = new NewTabAssistantHandler(new ExternalEditorService { HostSource = () => rig.Host }, CardHost, c) { Profiles = profiles };
            var run = new RunTabCardHandler(CardHost, c) { Host = rig.Host, Profiles = profiles };
            var save = new ExportResultCardHandler(CardHost, c) { Host = rig.Host, Profiles = profiles, Picker = new Picker(path) };
            Gate = AssistantTestGate.Create(Database, [newTab, run, save], c.GetService<ISqlLiteralMasker>(), new Scopes(CardHost, profiles));
            Session = new AgentSession(new AgentRunScope(RunId, new ConnectionProfile(string.Empty, string.Empty, string.Empty), new AiContext(string.Empty, ConnectionEnvironment.Development, AiAccessLevel.Off)) { Assistant = true });
        }

        public AssistantCardHost CardHost { get; } = new();

        public List<object> Cards { get; } = [];

        public CountingDatabase Database { get; } = new();

        public AgentGate Gate { get; }

        public AgentSession Session { get; }

        public async Task<JsonObject> OkAsync(string tool, JsonObject args)
        {
            var response = await Gate.CallToolAsync(Session, tool, args, CancellationToken.None);
            Assert.False(response.Result.IsError, response.Result.Text);
            return JsonNode.Parse(response.Result.Text)!.AsObject();
        }

        public void Dispose()
        {
            _scope.Dispose();
            _cards.Dispose();
        }
    }

    /// <summary>접속 저장소 대신 시험 프로필로 범위를 만든다.</summary>
    private sealed class Scopes(AssistantCardHost cards, Func<Guid, CancellationToken, Task<ConnectionProfile?>> profiles) : IAssistantRunScopes
    {
        public async ValueTask<AssistantRunScope?> FindAsync(string runId, CancellationToken ct) =>
            cards.Runs.Find(runId) is { } info ? await AssistantRunTargets.ReloadAsync(runId, info, profiles, ct) : null;
    }

    private static string SheetText(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return string.Concat(zip.Entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.Ordinal)).Select(e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        }));
    }

    /// <summary>기능 5: 「:tname 에 ORT_AR_ORDER 넣고 돌려」 — 바인드 값은 카드에 보이고, 누를 때 바인드 목록에 들어간 뒤 실제 DB 에서 실행된다.</summary>
    private async Task BindFlowAsync(ConnectionEnvironment environment, LiteralVault? vault)
    {
        Seed();
        using var rig = new FlowRig(db);
        var profile = rig.Profile(environment);
        await rig.ConnectAsync(profile);
        using var chat = new Chat(rig, profile, Path.Combine(_folder, "unused.xlsx"), vault);

        var opened = await chat.OkAsync(AppToolNames.NewTab, new JsonObject { ["text"] = "SELECT column_name FROM all_tab_columns WHERE owner = USER AND table_name = :TNAME ORDER BY column_id" });
        var tabId = (string)opened["tab_id"]!;
        Assert.Equal("needs_user", (string?)(await chat.OkAsync(AppToolNames.RunTab, new JsonObject { ["tab"] = tabId, ["binds"] = new JsonObject { ["tname"] = "ORT_AR_ORDER" } }))["status"]);
        var card = Assert.IsType<AssistantActionCard>(Assert.Single(chat.Cards));
        Assert.Contains(":TNAME = ORT_AR_ORDER", card.Detail, StringComparison.Ordinal);

        await card.ActCommand.ExecuteAsync(null);

        Assert.True(card.IsFinished, card.Status);
        Assert.Equal("실행했습니다 · 4행", card.Status);
        var tab = Assert.Single(rig.Host.Tabs, t => t.TabId.ToString() == tabId);
        Assert.Equal("ORT_AR_ORDER", tab.Binds.Find("TNAME")!.Text);
    }

    [ItDbFact]
    public Task Bind_values_from_the_chat_run_after_the_card_on_a_development_connection() => Ui.Run(async () =>
    {
        if (!db.Enabled)
        {
            return;
        }

        await BindFlowAsync(ConnectionEnvironment.Development, vault: null);
    });

    [ItDbFact]
    public Task Bind_values_from_the_chat_run_after_the_card_on_a_production_connection() => Ui.Run(async () =>
    {
        if (!db.Enabled)
        {
            return;
        }

        await BindFlowAsync(ConnectionEnvironment.Production, vault: new LiteralVault());
    });

    private async Task FlowAsync(ConnectionEnvironment environment, LiteralVault? vault)
    {
        Seed();
        using var rig = new FlowRig(db);
        var profile = rig.Profile(environment);
        await rig.ConnectAsync(profile);
        var path = Path.Combine(_folder, "컬럼 목록.xlsx");
        using var chat = new Chat(rig, profile, path, vault);

        var opened = await chat.OkAsync(AppToolNames.NewTab, new JsonObject { ["text"] = ReportQuery, ["title"] = "컬럼 목록" });
        var tabId = (string)opened["tab_id"]!;
        Assert.Equal("needs_user", (string?)(await chat.OkAsync(AppToolNames.RunTab, new JsonObject { ["tab"] = tabId }))["status"]);
        Assert.Equal("needs_user", (string?)(await chat.OkAsync(AppToolNames.ExportResult, new JsonObject { ["tab"] = tabId, ["format"] = "xlsx" }))["status"]);
        var runCard = Assert.IsType<AssistantActionCard>(chat.Cards[0]);
        var saveCard = Assert.IsType<AssistantActionCard>(chat.Cards[1]);

        await runCard.ActCommand.ExecuteAsync(null);
        Assert.True(runCard.IsFinished, runCard.Status);
        Assert.StartsWith("실행했습니다", runCard.Status, StringComparison.Ordinal); // 실제 가드가 사전 뷰·ESCAPE 를 받아들였다
        var tab = Assert.Single(rig.Host.Tabs, t => t.TabId.ToString() == tabId);
        Assert.NotNull(((ResultTabsViewModel)tab.ResultPane!).Tabs[0].Pane?.Model);

        await saveCard.ActCommand.ExecuteAsync(null);
        Assert.True(saveCard.IsFinished, saveCard.Status);
        var text = SheetText(path);
        Assert.Contains("ORD_NM", text, StringComparison.Ordinal);
        Assert.Contains("주문명", text, StringComparison.Ordinal);
        Assert.Contains("ITEM_NM", text, StringComparison.Ordinal);
        Assert.DoesNotContain("REG_ID", text, StringComparison.Ordinal);
        Assert.DoesNotContain("UPD_DT", text, StringComparison.Ordinal);
        Assert.Equal(0, chat.Database.Acquired); // 모델 쪽 관문은 DB 세션을 잡지 않는다(실행은 그 탭 세션)
    }

    [ItDbFact]
    public Task Report_query_runs_after_the_card_and_saves_xlsx_on_a_development_connection() => Ui.Run(async () =>
    {
        if (!db.Enabled)
        {
            return;
        }

        await FlowAsync(ConnectionEnvironment.Development, vault: null);
    });

    [ItDbFact]
    public Task Report_query_runs_only_through_the_cards_on_a_production_connection_with_literals_masked() => Ui.Run(async () =>
    {
        if (!db.Enabled)
        {
            return;
        }

        await FlowAsync(ConnectionEnvironment.Production, vault: new LiteralVault());
    });
}
