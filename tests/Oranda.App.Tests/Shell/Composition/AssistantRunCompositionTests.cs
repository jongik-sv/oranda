using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Run;
using Oranda.App.Shell.Composition;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Storage;

namespace Oranda.App.Tests.Shell.Composition;

/// <summary>
/// 조립 시험(사용자 결정 2026-12-21): 실제 컨테이너의 게이트가 대화 범위(<see cref="IAssistantRunScopes"/>)를 찾고, 그 범위·카드 처리자가
/// 대화가 붙이는 것과 같은 <see cref="AssistantCardHost"/> 를 쓴다. 등록이 빠지면 범위가 「접속 없음」 으로 닫혀 실행·저장이 모두 거부되는데 단위 시험은 통과하므로 여기서 본다.
/// </summary>
[Collection("GridEditStatics")]
public class AssistantRunCompositionTests
{
    [Fact]
    public Task Real_gate_finds_the_chat_scope_through_the_same_card_host() => Ui.Run(async () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "oranda-run-" + Guid.NewGuid().ToString("N"));
        using var container = AppComposition.Create(new AppCompositionOptions { DataDirectory = dir });
        try
        {
            Assert.NotNull(container.GetService<IAssistantRunScopes>());
            var cards = container.GetService<AssistantCardHost>()!;
            Assert.Same(cards, container.GetService<AssistantCardHost>());
            var handlers = container.GetService<IEnumerable<IAssistantToolHandler>>()!.Select(h => h.GetType()).ToList();
            Assert.Contains(typeof(NewTabAssistantHandler), handlers);
            Assert.Contains(typeof(RunTabCardHandler), handlers);
            Assert.Contains(typeof(ExportResultCardHandler), handlers);

            var store = container.GetService<IConnectionStore>()!;
            await store.SaveAsync(new ConnectionsDocument { Profiles = [new ConnectionProfile("dev", "scott", "h/s", AiAccess: AiAccessLevel.Plan)] }, CancellationToken.None);
            var profile = Assert.Single((await store.LoadAsync(CancellationToken.None)).Value.Profiles); // 저장소가 정한 id 로 찾는다
            var gate = container.GetService<IAgentGate>()!;
            var session = new AgentSession(new AgentRunScope("run-compose", new ConnectionProfile(string.Empty, string.Empty, string.Empty), new AiContext(string.Empty, ConnectionEnvironment.Development, AiAccessLevel.Off)) { Assistant = true });
            var args = new JsonObject { ["tab"] = Guid.NewGuid().ToString(), ["format"] = "xlsx" };

            // 대화가 붙지 않았다: 접속 없는 범위.
            var none = await gate.CallToolAsync(session, AppToolNames.ExportResult, args.DeepClone(), CancellationToken.None);
            Assert.Equal("connection_required", (string?)JsonNode.Parse(none.Result.Text)!["code"]);

            // 대화가 같은 카드 호스트에 붙였다: 저장소의 프로필로 범위를 만들어 탭을 찾는 데까지 간다.
            var shown = new List<object>();
            using (cards.Attach(session.RunId, shown.Add))
            using (cards.Runs.Attach(session.RunId, new AssistantRunInfo(profile.Id, null, MaskLiterals: false, LocalAi: false)))
            {
                var direct = await container.GetService<IAssistantRunScopes>()!.FindAsync(session.RunId, CancellationToken.None);
                Assert.Equal(profile.Id, direct?.Connection?.ProfileId);
                var found = await gate.CallToolAsync(session, AppToolNames.ExportResult, args.DeepClone(), CancellationToken.None);
                Assert.Equal("tab_not_found", (string?)JsonNode.Parse(found.Result.Text)!["code"]);
            }

            Assert.Empty(shown);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    });
}
