using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Navigation;
using Oranda.App.Features.ObjectDetail;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Tests.Features.Navigation;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Metadata;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 커서 자리의 이름으로 하는 명령(정의로 이동·객체 정보·참조 찾기·스키마 브라우저에서 찾기)은 이름이 없거나 객체를 찾지 못하면 앱이 조용히 끝낸다.
/// 대화는 그것을 「했다」 고 답하지 않고 까닭을 말한다(설계 2026-12-16 ai-menu-help §3.2).
/// </summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public class AssistantNavigationResultTests
{
    private const string GoToDefinition = "oranda.nav.goToDefinition";
    private const string Describe = "oranda.nav.describeObject";
    private const string FindReferences = "oranda.nav.findReferences";
    private const string Reveal = "oranda.schema.reveal";

    /// <summary>접속 a 의 SQL 탭 「SELECT * FROM EMP」. 메타데이터는 가짜이고, 연 DDL 을 적는다.</summary>
    private sealed class Names : IDisposable
    {
        private readonly NavigationService _before = NavigationService.Current;

        private Names(ResultDesk desk, SqlEditorViewModel tab, NavFakeMeta meta)
        {
            (Desk, Tab, Meta) = (desk, tab, meta);
            NavigationService.Current = new NavigationService(desk.Shell.Services)
            {
                Metadata = Meta,
                OpenDdl = (obj, _, _) =>
                {
                    Opened.Add(obj);
                    return Task.CompletedTask;
                },
            };
        }

        public static async Task<Names> OpenAsync()
        {
            var desk = await ResultDesk.OpenAsync();
            var meta = new NavFakeMeta();
            desk.Shell.Services.AddInstance<IMetadataProvider>(meta); // 스키마 브라우저는 접속할 때 꺼내 쥔다
            await desk.ConnectAsync("a");
            return new Names(desk, desk.OpenTab("A"), meta);
        }

        public ResultDesk Desk { get; }

        public SqlEditorViewModel Tab { get; }

        public NavFakeMeta Meta { get; }

        public List<DbObjectRef> Opened { get; } = [];

        public void CaretOnEmp() => Tab.Select(Tab.Text.IndexOf("EMP", StringComparison.Ordinal) + 1, 0);

        public void CaretOnStar() => Tab.Select(Tab.Text.IndexOf('*', StringComparison.Ordinal), 0);

        public async Task RefusedAsync(string id, string reason)
        {
            var output = await Desk.Call(id);
            HeadlessHost.Pump(4);
            AssertRefused(output, AgentErrorCodes.CommandDisabled);
            Assert.Contains(reason, output.ErrorMessage, StringComparison.Ordinal);
        }

        public async Task DoneAsync(string id)
        {
            var output = await Desk.Call(id);
            HeadlessHost.Pump(4);
            Assert.False(output.IsError, output.ErrorMessage);
            Assert.Equal("done", Text(output, "status"));
        }

        public void Dispose()
        {
            ObjectInfoPopup.Close();
            foreach (var window in Desk.Shell.Window.OwnedWindows.ToList())
            {
                window.Close();
            }

            NavigationService.Current = _before;
            Desk.Dispose();
        }
    }

    [Theory]
    [InlineData(GoToDefinition)]
    [InlineData(Describe)]
    [InlineData(FindReferences)]
    public Task Nothing_at_the_caret_is_not_done(string id) => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.Meta.Objects.Add(new DbObjectRef("SCOTT", "EMP", "TABLE"));
        names.CaretOnStar();
        await names.RefusedAsync(id, NavigationCommandHandler.NoName);
        Assert.Empty(names.Opened);

        names.CaretOnEmp();
        await names.DoneAsync(id);
    });

    /// <summary>이름은 있지만 DB 에 그 객체가 없다.</summary>
    [Theory]
    [InlineData(GoToDefinition)]
    [InlineData(Describe)]
    public Task A_name_that_is_no_object_is_not_done(string id) => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.CaretOnEmp();
        await names.RefusedAsync(id, NavigationCommandHandler.NoObject);
        Assert.Empty(names.Opened);
    });

    /// <summary>탭의 접속이 닫혀 있으면 다른 접속이 있어도 찾지 않는다.</summary>
    [Theory]
    [InlineData(GoToDefinition)]
    [InlineData(Describe)]
    public Task A_tab_whose_connection_is_closed_is_not_done(string id) => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.Meta.Objects.Add(new DbObjectRef("SCOTT", "EMP", "TABLE"));
        names.CaretOnEmp();
        var a = names.Desk.Router.SessionFor(names.Tab)!;
        names.Tab.ConnectionProfileId = a.Profile.Id;
        await names.Desk.Connections.DisconnectAsync(a, default);
        HeadlessHost.Pump(6);
        Assert.Null(names.Desk.Router.SessionFor(names.Tab));
        names.Desk.Keys.Set("hasSession", true);

        await names.RefusedAsync(id, ConnectionManagerCommands.TabNotConnected);
    });

    /// <summary>DB 를 읽다 실패했으면 DB 의 글(객체·호스트 이름이 들 수 있다)을 옮기지 않고 실패했다고만 한다.</summary>
    [Theory]
    [InlineData(GoToDefinition)]
    [InlineData(Describe)]
    public Task A_failed_lookup_is_not_done(string id) => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.Meta.Fail = new InvalidOperationException("ORA-12541 example.com");
        names.CaretOnEmp();
        await names.RefusedAsync(id, NavigationCommandHandler.LookupFailed);
        Assert.DoesNotContain("example.com", (await names.Desk.Call(id)).ErrorMessage, StringComparison.Ordinal);
    });

    /// <summary>늦게 끝난 찾기도 같다: 「시작했다」 로 남은 실행이 나중에 그 까닭으로 끝난다.</summary>
    [Fact]
    public Task A_slow_lookup_ends_with_the_reason() => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.Meta.Gate = new TaskCompletionSource();
        names.CaretOnEmp();
        var menu = AssistantMenuCommands.From(names.Desk.Shell.Services)!;
        menu.LookupWait = TimeSpan.FromMilliseconds(50); // 찾기를 기다리는 시간을 넘긴 실행
        var run = await menu.RunAsync(menu.Find(GoToDefinition)!, null, confirmed: false, default);
        Assert.Equal((AssistantRunStatus.Done, true), (run.Status, run.Running));

        names.Meta.Gate.SetResult();
        var reason = await Assert.ThrowsAsync<AssistantNotDoneException>(() => run.Pending!);
        Assert.Equal(NavigationCommandHandler.NoObject, reason.Message);
    });

    /// <summary>
    /// 2초 넘게 걸린 찾기가 실패해도 대화에 나온다: 객체를 찾는 명령은 찾기를 기다리는 시간(<see cref="AssistantMenuCommands.LookupWait"/>)까지 기다린다.
    /// 다른 명령은 2초 뒤 「시작했다」 고 답한다.
    /// </summary>
    [Theory]
    [InlineData(GoToDefinition)]
    [InlineData(Describe)]
    public Task A_lookup_that_fails_after_two_seconds_is_still_reported(string id) => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        var gate = names.Meta.Gate = new TaskCompletionSource();
        names.CaretOnEmp();

        var call = names.Desk.Call(id);
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        Assert.False(call.IsCompleted);
        gate.SetResult(); // 객체가 없다

        var output = await call;
        AssertRefused(output, AgentErrorCodes.CommandDisabled);
        Assert.Contains(NavigationCommandHandler.NoObject, output.ErrorMessage, StringComparison.Ordinal);
    });

    // ---- 스키마 브라우저에서 찾기 ----

    [Fact]
    public Task Revealing_without_an_object_is_not_done() => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.CaretOnStar();
        await names.RefusedAsync(Reveal, ObjectNavigationCommandHandler.NothingToReveal);
    });

    /// <summary>앞에 있는 객체 상세의 객체를 트리에서 찾으면 했다고, 트리에 없으면 없다고 답한다.</summary>
    [Fact]
    public Task Revealing_an_object_that_is_not_in_the_tree_is_not_done() => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        var dept = new DbObjectRef("SCOTT", "DEPT", "TABLE");
        names.Meta.Schemas.Add("SCOTT");
        names.Meta.Objects.Add(dept);
        var detail = new ObjectDetailViewModel(names.Desk.Shell.Services);
        var session = names.Desk.Router.SessionFor(names.Tab)!;
        await detail.OpenAsync(session, dept, showDdl: false);
        names.Desk.Show(names.Desk.Docking.OpenDocument(ObjectDetailCommandHandler.PanelId, viewModel: detail)!);
        names.Desk.Keys.Set("hasSession", true);
        await names.DoneAsync(Reveal);

        await detail.OpenAsync(session, new DbObjectRef("SCOTT", "EMP", "TABLE"), showDdl: false);
        await names.RefusedAsync(Reveal, ObjectNavigationCommandHandler.NotInTree);
    });

    /// <summary>SQL 탭의 커서 이름으로 부르면 트리에서 그 객체를 고르고 했다고 답한다. 그 이름의 객체가 없으면 했다고 하지 않는다.</summary>
    [Fact]
    public Task Revealing_from_a_sql_tab_is_done_only_when_the_tree_shows_it() => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.Meta.Schemas.Add("SCOTT");
        names.Meta.Objects.Add(new DbObjectRef("SCOTT", "EMP", "TABLE"));
        names.CaretOnEmp();
        await names.DoneAsync(Reveal);
        var browser = Assert.IsType<SchemaBrowserViewModel>(names.Desk.Docking.CreatedToolPanel("oranda.panel.schemaBrowser"));
        Assert.Equal("EMP", browser.SelectedNode?.Ref?.Name);

        names.Meta.Objects.Clear();
        await names.RefusedAsync(Reveal, ObjectNavigationCommandHandler.NothingToReveal);
    });

    /// <summary>탭의 접속이 닫혀 있으면 열려 있는 다른 접속에서 같은 이름을 골라 놓고 했다고 하지 않는다.</summary>
    [Fact]
    public Task Revealing_from_a_tab_whose_connection_is_closed_never_uses_another_connection() => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.Meta.Schemas.Add("SCOTT");
        names.Meta.Objects.Add(new DbObjectRef("SCOTT", "EMP", "TABLE"));
        names.CaretOnEmp();
        var a = names.Desk.Router.SessionFor(names.Tab)!;
        names.Tab.ConnectionProfileId = a.Profile.Id;
        await names.Desk.ConnectAsync("b");
        names.Tab.ConnectionProfileId = a.Profile.Id;
        await names.Desk.Connections.DisconnectAsync(a, default);
        HeadlessHost.Pump(6);
        Assert.Single(names.Desk.Connections.Sessions);
        names.Desk.Keys.Set("hasSession", true);

        await names.RefusedAsync(Reveal, ConnectionManagerCommands.TabNotConnected);
        Assert.NotEqual("EMP", (names.Desk.Docking.CreatedToolPanel("oranda.panel.schemaBrowser") as SchemaBrowserViewModel)?.SelectedNode?.Ref?.Name);
    });

    /// <summary>메뉴·바깥 연결에서는 지금처럼 조용히 끝난다: 까닭은 듣는 키에만 간다.</summary>
    [Fact]
    public Task The_menu_still_ends_quietly() => HeadlessHost.Run(async () =>
    {
        using var names = await Names.OpenAsync();
        names.CaretOnStar();
        var registry = names.Desk.Shell.Get<Oranda.Core.Shell.ICommandRegistry>();
        foreach (var id in new[] { GoToDefinition, Describe, FindReferences, Reveal })
        {
            await registry.ExecuteAsync(id, names.Desk.Keys);
        }
    });
}
