using System.Text.Json.Nodes;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 기능 9(사용자 결정 2026-12-21): 「주문 테이블 테스트 데이터 100건 INSERT 만들어」 — 모델이 describe_object 로 구조를 보고 쓴 INSERT 를 new_tab 으로 새 탭에만 연다.
/// 개발 접속은 열리되 실행되지 않고 카드도 없다. 운영 접속은 거부하고 탭을 열지 않는다(답에도 쓰지 않는 것은 프롬프트 몫: AssistantGeneralChatTests).
/// </summary>
public sealed partial class AssistantRunToolTests
{
    private const string TestDataScript = """
        INSERT INTO ORDERS (ORDER_ID, CUST_ID, ORDER_DT, STAT_CD, AMOUNT)
        SELECT (SELECT NVL(MAX(ORDER_ID), 0) FROM ORDERS) + LEVEL,
               (SELECT MIN(CUST_ID) FROM CUSTOMERS),
               SYSDATE - MOD(LEVEL, 30),
               CASE MOD(LEVEL, 3) WHEN 0 THEN 'A' WHEN 1 THEN 'B' ELSE 'C' END,
               ROUND(DBMS_RANDOM.VALUE(1000, 100000), 2)
          FROM dual
        CONNECT BY LEVEL <= 100
        """;

    [Fact]
    public Task Test_data_insert_opens_in_a_new_tab_of_a_development_chat_and_is_not_run() => Ui.Run(async () =>
    {
        using var chat = Open();

        var opened = Chat.Result(await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = TestDataScript, ["title"] = "주문 테스트 데이터" }));

        var tab = chat.Env.Rig.Host.Tabs.Single(t => t.TabId.ToString() == (string?)opened["tab_id"]);
        Assert.Equal(TestDataScript, tab.Text);
        Assert.Equal(chat.Env.Rig.Profile.Id, tab.ConnectionProfileId);
        Assert.Empty(chat.Env.Rig.Exec.Statements); // 실행하지 않는다
        Assert.Empty(chat.Cards); // 실행 카드도 만들지 않는다
    });

    [Fact]
    public Task Test_data_insert_is_refused_on_a_production_chat() => Ui.Run(async () =>
    {
        using var chat = Open(environment: ConnectionEnvironment.Production, vault: new LiteralVault(), mask: true);

        var refused = await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = TestDataScript });

        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(refused));
        Assert.Single(chat.Env.Rig.Host.Tabs); // 새 탭이 열리지 않았다
        Assert.Empty(chat.Env.Rig.Exec.Statements);
        Assert.Empty(chat.Cards);
    });
}
