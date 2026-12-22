using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Run;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.History;
using Oranda.Core.Storage;
using Oranda.Core.Settings;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 기능 12(사용자 결정 2026-12-21): 「아까 실행한 SQL 찾아줘」 — get_history 로 대화의 접속 이력만 찾고, 고른 항목은 open_history 로 원문 그대로 새 탭에 연다(실행 없음).
/// 가리는 대화는 이력 글도 대화 사전으로 가리고, 찾기 말은 가린 글에서만 찾는다(값을 더듬지 못하게).
/// </summary>
public sealed partial class AssistantRunToolTests
{
    private static readonly DateTimeOffset Morning = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    /// <summary>저장소처럼 접속·시각·Id 로 거르고 최근 것부터 준다.</summary>
    internal sealed class HistoryList : IHistoryStore
    {
        public List<HistoryEntry> Entries { get; } = [];

        public Task<long> AddAsync(HistoryEntry entry, CancellationToken ct)
        {
            Entries.Add(entry);
            return Task.FromResult(entry.Id);
        }

        public Task<IReadOnlyList<HistoryEntry>> SearchAsync(HistoryQuery query, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<HistoryEntry>>([.. Entries
                .Where(e => (query.ProfileId is null || e.ProfileId == query.ProfileId) && (query.From is null || e.ExecutedAt >= query.From) && (query.BeforeId is null || e.Id < query.BeforeId))
                .OrderByDescending(e => e.ExecutedAt).ThenByDescending(e => e.Id).Take(query.Limit)]);

        public Task DeleteAsync(IReadOnlyList<long> ids, CancellationToken ct) => Task.CompletedTask;

        public Task ClearAsync(Guid? profileId, CancellationToken ct) => Task.CompletedTask;

        public Task PruneAsync(HistorySettings settings, CancellationToken ct) => Task.CompletedTask;
    }

    private static void Seed(Chat chat)
    {
        var mine = chat.Env.Rig.Profile.Id;
        chat.History.Entries.AddRange(
        [
            new HistoryEntry { Id = 1, ProfileId = mine, ExecutedAt = Morning, SqlText = "SELECT * FROM ORDERS WHERE STAT_CD = 'A'", Source = HistorySource.Editor, Status = HistoryStatus.Succeeded, ElapsedMs = 12 },
            new HistoryEntry { Id = 2, ProfileId = mine, ExecutedAt = Morning.AddMinutes(5), SqlText = "SELECT * FROM ITEMS", Source = HistorySource.Agent, Status = HistoryStatus.Failed, ErrorCode = "ORA-00942" },
            new HistoryEntry { Id = 3, ProfileId = Guid.NewGuid(), ExecutedAt = Morning.AddMinutes(9), SqlText = "SELECT SECRET FROM OTHER_DB", Source = HistorySource.Editor, Status = HistoryStatus.Succeeded },
            new HistoryEntry { Id = 4, ProfileId = mine, ExecutedAt = Morning.AddMinutes(1), SqlText = "UPDATE ORDERS SET STAT_CD = 'B'", Source = HistorySource.Editor, Status = HistoryStatus.Succeeded },
        ]);
    }

    private static long[] Ids(JsonObject result) => [.. result["entries"]!.AsArray().Select(e => (long)e!["id"]!)];

    [Fact]
    public Task History_lists_only_the_chat_connection_newest_first_and_finds_by_text() => Ui.Run(async () =>
    {
        using var chat = Open();
        Seed(chat);

        var all = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, []));
        var orders = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["contains"] = "orders" }));
        var agent = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["source"] = "agent" }));
        var one = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["limit"] = 1 }));

        Assert.Equal([2L, 4L, 1L], Ids(all)); // 다른 접속(3)은 없다
        Assert.DoesNotContain("OTHER_DB", all.ToJsonString(), StringComparison.Ordinal);
        var failed = all["entries"]!.AsArray()[0]!;
        Assert.Equal(("agent", "failed", "ORA-00942"), ((string?)failed["source"], (string?)failed["status"], (string?)failed["error_code"]));
        Assert.Equal([4L, 1L], Ids(orders));
        Assert.Equal([2L], Ids(agent));
        Assert.Equal([2L], Ids(one));
        Assert.Equal(AgentErrorCodes.InvalidArguments, Chat.Code(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["source"] = "nowhere" })));
    });

    [Fact]
    public Task Opening_a_history_entry_puts_its_original_sql_in_a_new_tab_without_running() => Ui.Run(async () =>
    {
        using var chat = Open();
        Seed(chat);

        var opened = Chat.Result(await chat.CallAsync(AssistantRunTools.OpenHistory, new JsonObject { ["id"] = 1, ["title"] = "주문 조회" }));

        var tab = chat.Env.Rig.Host.Tabs.Single(t => t.TabId.ToString() == (string?)opened["tab_id"]);
        Assert.Equal("SELECT * FROM ORDERS WHERE STAT_CD = 'A'", tab.Text);
        Assert.Equal(chat.Env.Rig.Profile.Id, tab.ConnectionProfileId);
        Assert.Empty(chat.Env.Rig.Exec.Statements);
        Assert.Null(opened["text"]);

        Assert.Equal(AgentErrorCodes.InvalidArguments, Chat.Code(await chat.CallAsync(AssistantRunTools.OpenHistory, new JsonObject { ["id"] = 3 }))); // 다른 접속 이력
        Assert.Equal(AgentErrorCodes.InvalidArguments, Chat.Code(await chat.CallAsync(AssistantRunTools.OpenHistory, new JsonObject { ["id"] = 99 })));
    });

    [Fact]
    public Task Masked_chat_sees_history_with_placeholders_cannot_search_the_values_and_opens_the_original() => Ui.Run(async () =>
    {
        using var chat = Open(vault: new LiteralVault(), mask: true);
        Seed(chat);

        var all = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, []));
        var byValue = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["contains"] = "'A'" }));
        var byTable = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["contains"] = "ORDERS" }));

        Assert.DoesNotContain("'A'", all.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("'B'", all.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains(":v", (string?)all["entries"]!.AsArray().Single(e => (long)e!["id"]! == 1)!["sql_text"], StringComparison.Ordinal);
        Assert.Empty(Ids(byValue)); // 가린 값으로는 찾지 못한다
        Assert.Equal([4L, 1L], Ids(byTable));

        var opened = Chat.Result(await chat.CallAsync(AssistantRunTools.OpenHistory, new JsonObject { ["id"] = 1 }));
        Assert.Equal("SELECT * FROM ORDERS WHERE STAT_CD = 'A'", chat.Env.Rig.Host.Tabs.Single(t => t.TabId.ToString() == (string?)opened["tab_id"]).Text);
    });

    /// <summary>
    /// 사용자 결정 2026-12-22 「SQL 은 빼지 말자, 빼면 고쳐 달라는 말을 못 한다」: 운영 접속의 get_history 도 대화 사전으로 가린 SQL 글을 보내고 가린 글에서 찾는다.
    /// 모델이 그 글을 고쳐 같은 자리표시로 new_tab 에 쓰면 관문이 원래 값으로 되돌린다(운영은 SELECT 만). 운영 클라우드 대화는 탭을 직접 고치지(propose_edit) 못한다.
    /// open_history 는 그대로(원문은 앱이 새 탭에 열 뿐 AI 로 가지 않는다, 운영이면 SELECT 만).
    /// </summary>
    [Fact]
    public Task Production_chat_gets_masked_history_and_a_fixed_select_opens_with_the_original_values() => Ui.Run(async () =>
    {
        using var chat = Open(environment: ConnectionEnvironment.Production, vault: new LiteralVault(), mask: true);
        Seed(chat);

        var all = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, []));
        var byTable = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["contains"] = "orders" }));
        var byValue = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["contains"] = "'A'" }));

        Assert.Equal([2L, 4L, 1L], Ids(all));
        Assert.DoesNotContain("'A'", all.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("'B'", all.ToJsonString(), StringComparison.Ordinal);
        Assert.Null(all["sql_text_omitted"]);
        Assert.Null(all["note"]);
        var masked = (string)all["entries"]!.AsArray().Single(e => (long)e!["id"]! == 1)!["sql_text"]!;
        var placeholder = System.Text.RegularExpressions.Regex.Match(masked, @":v\d+").Value;
        Assert.Equal("SELECT * FROM ORDERS WHERE STAT_CD = " + placeholder, masked);
        Assert.Equal([4L, 1L], Ids(byTable)); // 표 이름으로 찾는다
        Assert.Empty(Ids(byValue)); // 가린 값으로는 찾지 못한다

        // 「아까 그 쿼리에서 주문 번호만 보이게 고쳐 줘」: 모델은 가린 글을 고쳐 같은 자리표시로 새 탭에 쓴다.
        var fixedSql = "SELECT ORDER_ID FROM ORDERS WHERE STAT_CD = " + placeholder;
        var opened = Chat.Result(await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = fixedSql, ["title"] = "주문 번호" }));
        var tab = chat.Env.Rig.Host.Tabs.Single(t => t.TabId.ToString() == (string?)opened["tab_id"]);
        Assert.Equal("SELECT ORDER_ID FROM ORDERS WHERE STAT_CD = 'A'", tab.Text); // 사람에게는 원래 값
        Assert.Equal(chat.Env.Rig.Profile.Id, tab.ConnectionProfileId);
        Assert.DoesNotContain("'A'", opened.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(chat.Env.Rig.Exec.Statements);
        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = "UPDATE ORDERS SET STAT_CD = " + placeholder })));
        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(await chat.CallAsync(AppToolNames.ProposeEdit, new JsonObject { ["tab"] = tab.TabId.ToString(), ["base_version"] = tab.Version, ["new_text"] = fixedSql })));

        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(await chat.CallAsync(AssistantRunTools.OpenHistory, new JsonObject { ["id"] = 4 }))); // UPDATE
        var original = Chat.Result(await chat.CallAsync(AssistantRunTools.OpenHistory, new JsonObject { ["id"] = 1 }));
        Assert.Equal("SELECT * FROM ORDERS WHERE STAT_CD = 'A'", chat.Env.Rig.Host.Tabs.Single(t => t.TabId.ToString() == (string?)original["tab_id"]).Text); // 원문은 앱이 연다
    });

    /// <summary>
    /// 가려야 하는데 가리개가 없으면(<see cref="AssistantRunPolicy.SendsRunSqlText"/> 거짓) SQL 글을 빼고 찾기 말을 무시한다: 앱 쪽 원문에서 찾아 맞은 것만 주면 글 없이도 값을 더듬을 수 있다.
    /// id·시각·출처·상태·오류 코드는 그대로이고 뺀 사실을 결과에 적는다. 사전이 없는 경우는 관문이 먼저 거부한다(닫힌 쪽).
    /// </summary>
    [Fact]
    public Task Masked_chat_without_a_masker_gets_history_without_sql_text_and_ignores_contains() => Ui.Run(async () =>
    {
        using var chat = Open(environment: ConnectionEnvironment.Production, vault: new LiteralVault(), mask: true);
        Seed(chat);
        chat.HistoryReader.Masker = null;

        var all = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, []));
        var byValue = Chat.Result(await chat.CallAsync(AppToolNames.GetHistory, new JsonObject { ["contains"] = "'A'" }));

        Assert.Equal([2L, 4L, 1L], Ids(all));
        Assert.All(all["entries"]!.AsArray(), e => Assert.False(e!.AsObject().ContainsKey("sql_text")));
        Assert.DoesNotContain("ORDERS", all.ToJsonString(), StringComparison.Ordinal);
        var failed = all["entries"]!.AsArray()[0]!;
        Assert.Equal(("agent", "failed", "ORA-00942"), ((string?)failed["source"], (string?)failed["status"], (string?)failed["error_code"]));
        Assert.True((bool?)all["sql_text_omitted"]);
        Assert.Null(all["contains_ignored"]);
        Assert.Equal(AssistantRunMessages.HistoryUnmaskedNoText, (string?)all["note"]);
        Assert.Equal([2L, 4L, 1L], Ids(byValue)); // 맞은 것만이 아니라 최근 항목 그대로
        Assert.True((bool?)byValue["contains_ignored"]);
        Assert.Equal(AssistantRunMessages.HistoryUnmaskedContainsIgnored, (string?)byValue["note"]);

        using var noVault = Open(environment: ConnectionEnvironment.Production, mask: true);
        Seed(noVault);
        Assert.Equal(AgentErrorCodes.LiteralMaskUnavailable, Chat.Code(await noVault.CallAsync(AppToolNames.GetHistory, []))); // 관문이 먼저 거부
    });

    [Fact]
    public Task History_needs_the_chat_connection_and_access_on() => Ui.Run(async () =>
    {
        var env = new Oranda.App.Tests.Features.Ai.External.RunTabHandlerTests.Env(profileId: Guid.NewGuid());
        using (var lost = new Chat(env, _folder, chatProfile: new ConnectionProfile("gone", "scott", "h/s") { Id = Guid.NewGuid() }))
        {
            // 접속을 찾지 못한 대화: 관문이 수준(Metadata 이상)에서 먼저 거부한다.
            Assert.Equal(AgentErrorCodes.Level, Chat.Code(await lost.CallAsync(AppToolNames.GetHistory, [])));
            Assert.Equal(AgentErrorCodes.Level, Chat.Code(await lost.CallAsync(AssistantRunTools.OpenHistory, new JsonObject { ["id"] = 1 })));
        }

        using var chat = Open();
        Seed(chat);
        SetLevel(chat, AiAccessLevel.Off);
        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.GetHistory, [])));
        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AssistantRunTools.OpenHistory, new JsonObject { ["id"] = 1 })));
    });
}
