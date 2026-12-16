using System.Globalization;
using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.Tuning;
using Oranda.App.Features.Tuning.Stats;
using Oranda.App.Shell.Docking;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 앱 도구의 결과에는 열어 둔 탭·문서·결과·작업 공간의 이름이 없다. 허용 수준과 상관없이 AI 로 나가는 글이고, 이름은 파일 이름이거나
/// 사용자·객체 이름일 수 있다. 사람만 보는 카드는 이름을 그대로 쓴다.
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public sealed class AssistantNamesStayHereTests
{
    /// <summary>앱의 어느 글에도 없는 표시. 열어 둔 것의 이름마다 넣는다.</summary>
    private const string Marker = "ZQXNAME";

    /// <summary>실제로 실행해 보는 「바로」 명령. 나머지 쓸 수 있는 「바로」 명령은 창을 띄우거나 탭을 바꿔 다음 줄의 준비를 깨므로 부르지 않는다.</summary>
    private static readonly string[] RunForReal = ["oranda.view.history", "oranda.panel.binds"];

    [Fact]
    public Task No_result_names_a_tab_a_result_or_a_workspace() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var withResult = desk.OpenTab(Marker + " 조회");
        await ResultDesk.AddResultAsync(withResult, Marker + " 결과 1");
        var bare = desk.OpenTab(Marker + " 빈 탭");
        ResultDesk.Host.ActiveWorkspace!.Name = Marker + " 공간";
        var sql = desk.DocumentOf(bare);

        var plsql = desk.OpenPlsql();
        plsql.Title = Marker + " 패키지";
        Assert.IsType<PlsqlWorkspaceViewModel>(plsql.Panel).ActiveTab!.Title = Marker + ".PKG";

        var monitor = desk.Docking.OpenDocument(SessionMonitorCommands.PanelId)!;
        HeadlessHost.Pump(4);
        Assert.All(new[] { sql, plsql }, d => Assert.Contains(Marker, d.Title, StringComparison.Ordinal));

        var ids = desk.Shell.Get<ICommandRegistry>().Commands.Where(c => c.Enablement != "devBuild").Select(c => c.Id)
            .Concat(AssistantToolWindows.All(desk.Shell.Services).Select(p => p.Id)).ToList();
        Assert.True(ids.Count > 300, "명령이 이만큼은 있어야 한다: " + ids.Count);
        var leaks = new List<string>();
        var found = new HashSet<string>(StringComparer.Ordinal);
        var called = new HashSet<string>(StringComparer.Ordinal);

        await LookAsync("결과 없는 SQL 탭", () => ResultDesk.Host.Active = bare, sql);
        await LookAsync("결과 있는 SQL 탭", () => ResultDesk.Host.Active = withResult, sql);
        await LookAsync("PL/SQL 탭", () => { }, plsql);
        await LookAsync("모니터", () => { }, monitor);

        // 떼어 낸 창은 앞에 있는 것을 계속 쥐므로 마지막에 연다.
        var floating = desk.Docking.OpenDocument(TuningCommands.StatsPanelId, new TableStatsViewModel(), Marker + ".EMP")!;
        desk.Docking.Factory.FloatDockable(floating);
        HeadlessHost.Pump(6);
        Assert.Contains(Marker, floating.Title, StringComparison.Ordinal);
        Assert.NotEmpty(desk.Docking.Layout!.Windows!); // 정말 따로 떠 있다
        Assert.NotSame(sql.Owner, floating.Owner);
        await LookAsync("떼어 낸 창", () => { }, floating);

        Assert.True(leaks.Count == 0, leaks.Count + "개: " + string.Join(Environment.NewLine, leaks.Take(12)));
        Assert.Empty(ids.Except(found)); // 모든 명령의 줄을 보았다
        Assert.True(called.Count > ids.Count / 2, $"불러 본 명령이 {called.Count}/{ids.Count} 뿐이다.");
        Assert.Contains(desk.Cards.OfType<AssistantCommandCard>(), c => c.TargetText?.Contains(Marker, StringComparison.Ordinal) == true); // 사람이 보는 카드는 이름을 쓴다

        async Task LookAsync(string front, Action choose, PanelDocument document)
        {
            choose();
            desk.Docking.Activate(document);
            HeadlessHost.Pump(4);
            Assert.Same(document, desk.Docking.ActiveDocument);
            var menu = AssistantMenuCommands.From(desk.Shell.Services)!;
            var forPerson = AssistantMenuCommands.From(desk.Shell.Services, named: true)!;

            // 시험의 전제: 이 화면에서 이름을 부를 만한 까닭이 실제로 있다.
            Assert.Contains(ids, id => forPerson.WhyNotUsable(forPerson.Find(id)!)?.Contains(Marker, StringComparison.Ordinal) == true);

            foreach (var id in ids)
            {
                var item = menu.Find(id)!;
                var result = await Ask(AssistantToolNames.SearchOranda, (AssistantFields.Query, item.Title), (AssistantFields.Limit, 10));
                found.UnionWith(result.Result!["commands"]!.AsArray().Select(l => (string)l!["id"]!));
                Look(front, "찾기 " + id, result);
                if (item.Grade != AssistantCommandGrade.Now || menu.WhyNotUsable(item) is not null || RunForReal.Contains(id))
                {
                    called.Add(id);
                    var ran = await desk.Call(id);
                    Look(front, "실행 " + id, ran);
                    if (ran.Result is { } done)
                    {
                        // 실행한 결과에는 이 칸뿐이다. 부르지 않은 「바로」 명령도 같은 곳에서 같은 칸으로 답한다.
                        Assert.Empty(done.AsObject().Select(f => f.Key).Except(["status", "title", "menu_path", "state", "running"]));
                    }

                    if (menu.WhyNotOnFrontDocument(item) is { } reason)
                    {
                        Assert.Contains("탭", reason, StringComparison.Ordinal); // 이름 대신 어떤 탭이 필요한지 말한다
                    }
                }
            }

            foreach (var entry in SettingCatalog.All)
            {
                var now = Convert.ToString(entry.Get(desk.Shell.Get<SettingsService>().Current), CultureInfo.InvariantCulture);
                Look(front, "설정 " + entry.Key, await Ask(AssistantToolNames.ChangeSetting, (AssistantFields.Key, entry.Key), (AssistantFields.Value, now ?? "default")));
                Look(front, "설정(틀린 값) " + entry.Key, await Ask(AssistantToolNames.ChangeSetting, (AssistantFields.Key, entry.Key), (AssistantFields.Value, "?")));
            }

            Assert.Same(document, desk.Docking.ActiveDocument); // 보는 동안 앞에 있는 것이 바뀌지 않았다
        }

        void Look(string front, string what, AgentToolOutput output)
        {
            var sent = output.ErrorMessage + output.Result?.ToJsonString();
            Assert.NotEmpty(sent);
            if (sent.Contains(Marker, StringComparison.Ordinal))
            {
                leaks.Add($"[{front}] {what}: {output.ErrorMessage ?? "결과"}");
            }
        }

        async Task<AgentToolOutput> Ask(string tool, params (string Name, JsonNode Value)[] arguments)
        {
            var scope = new AgentRunScope("run-names", new ConnectionProfile("dev", "scott", "h/s"), new AiContext("dev", ConnectionEnvironment.Development, AiAccessLevel.Off)) { Assistant = true };
            var handler = desk.Shell.Get<IEnumerable<IAssistantToolHandler>>().Single(h => h.ToolName == tool);
            return await handler.ExecuteAsync(new AssistantToolInvocation(new AgentSession(scope), new JsonObject(arguments.Select(a => KeyValuePair.Create<string, JsonNode?>(a.Name, a.Value)))), default);
        }
    });
}
