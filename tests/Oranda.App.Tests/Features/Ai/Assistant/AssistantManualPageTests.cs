using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.External.Commands;
using Oranda.App.Features.Help;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.SqlMonitor;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>대화에서 부른 사용자 문서(F1)는 첫 쪽이 아니라 앞에 있는 화면의 쪽을 연다.</summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantManualPageTests
{
    private const string Browser = "oranda.panel.schemaBrowser";

    [Fact]
    public Task The_manual_opens_at_the_screen_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        var sql = desk.Docking.ActiveDocument!;
        var plsql = desk.OpenPlsql();
        desk.Docking.HideTool(Browser);

        // 실제 명령은 브라우저를 연다. 같은 처리기를 다른 id 로 넣어 대화와 같은 길(대화용 문맥 키 → 실행기 → 레지스트리)로 부른다.
        const string docs = "test.help.docs";
        var opened = new List<string>();
        var registry = desk.Shell.Get<ICommandRegistry>();
        using var added = registry.Register(
            new CommandDefinition { Id = docs, Title = docs, Category = CommandCategory.Help },
            new UserDocsCommandHandler { OpenUrl = url => { opened.Add(url); return true; } });
        async Task<string> Page(string? focus)
        {
            desk.Keys.SetFocusSlot(focus);
            opened.Clear();
            var runner = new AgentCommandRunner(registry, AssistantVisibleDocument.Keys(desk.Keys, desk.Docking), _ => CommandGrade.Now);
            var run = await runner.RunAsync(docs, (_, _) => Task.FromResult(CommandConfirmAnswer.Rejected), default);
            Assert.Equal(CommandRunStatus.Done, run.Status);
            return Assert.Single(opened);
        }

        static string Url(string slot) => ManualCatalog.UrlFor(ManualCatalog.ScreenPaths[slot]);

        Assert.Equal(Url("plsql"), await Page("sqlText")); // 앞서 쓰던 SQL 탭은 뒤에 있다
        desk.Show(sql);
        Assert.Equal(Url("sqlText"), await Page("plsql"));
        Assert.Equal(Url("sqlText"), await Page(null));
        Assert.Equal(Url("sqlGrid"), await Page("sqlGrid"));
        Assert.Equal(Url("sqlText"), await Page("schema")); // 닫힌 도구 창
        desk.Docking.ShowTool(Browser);
        HeadlessHost.Settle(desk.Shell.Window);
        Assert.Equal(Url("schema"), await Page("schema"));
        foreach (var (panel, slot) in new[] { (SessionMonitorCommands.PanelId, "monitor"), (SqlMonitorCommands.PanelId, "monitor"), (LockMonitorCommands.PanelId, "lockMonitor") })
        {
            desk.Show(desk.Docking.OpenDocument(panel)!);
            Assert.Equal(Url(slot), await Page("sqlText"));
        }
    });
}
