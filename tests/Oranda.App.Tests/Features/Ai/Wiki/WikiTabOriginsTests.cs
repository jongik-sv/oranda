using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Tests.Features.Ai.Wiki.Register;
using Oranda.App.Tests.Features.Execution;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Connection;
using Oranda.Core.Execution;

namespace Oranda.App.Tests.Features.Ai.Wiki;

/// <summary>
/// 위키 답이 연 탭의 기억(<see cref="WikiTabOrigins"/>, 2c 작업 6): 질문·처음 SQL 을 탭마다 메모리에만 두고 탭이 닫히면 잊는다.
/// 「실행」 카드의 「위키에 등록」 단추, 고쳐 실행한 뒤 한 번만 하는 등록 제안. 실제 편집기 호스트·실행 컨트롤러, 실행 엔진·세션만 가짜.
/// </summary>
[Collection("GridEditStatics")]
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed class WikiTabOriginsTests
{
    private const string Sql = "SELECT ename FROM EMP WHERE deptno = 10";

    private const string Question = "10번 부서 사원";

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private sealed class Fixture(Rig rig, HostWikiSqlTabs tabs, WikiTabOrigins origins, WikiRegisterCommandTests.FakeDialogs dialogs) : IDisposable
    {
        public Rig Rig { get; } = rig;

        public HostWikiSqlTabs Tabs { get; } = tabs;

        public WikiTabOrigins Origins { get; } = origins;

        public WikiRegisterCommandTests.FakeDialogs Dialogs { get; } = dialogs;

        /// <summary>「위키에 등록」 이 불린 탭과 그때의 활성 탭.</summary>
        public List<(SqlEditorViewModel Editor, SqlEditorViewModel? Active)> Registered { get; } = [];

        public IEnumerable<string> Suggestions => Dialogs.Notices.Select(n => n.Text).Where(t => t == WikiText.L(RegisterText.EditedRunSuggestion));

        public SqlEditorViewModel Tab(Guid? id) => Rig.Host.Tabs.Single(t => t.TabId == id);

        public void Dispose() => Rig.Dispose();
    }

    private static Fixture Create()
    {
        var rig = new Rig(new ConnectionProfile("dev", "scott", "localhost:1521/FREEPDB1", Id: Guid.NewGuid()));
        rig.Exec.Handler = (s, _) => Task.FromResult(Rig.Query(s, "SMITH"));
        var dialogs = new WikiRegisterCommandTests.FakeDialogs();
        var origins = new WikiTabOrigins(dialogs);
        Fixture? fixture = null;
        var tabs = new HostWikiSqlTabs(new NoServices())
        {
            HostSource = () => rig.Host,
            ControllerSource = () => rig.Controller,
            Origins = origins,
            RegisterSource = (editor, _) =>
            {
                fixture!.Registered.Add((editor, rig.Host.Active));
                return Task.FromResult(true);
            },
        };
        fixture = new Fixture(rig, tabs, origins, dialogs);
        return fixture;
    }

    /// <summary>사용자가 탭 글을 고친 것처럼 문서 글을 바꾸고 캐럿을 문장 머리에 둔다.</summary>
    private static void SetText(SqlEditorViewModel tab, string text)
    {
        tab.Document.Replace(0, tab.Document.TextLength, text);
        tab.Select(HostWikiSqlTabs.StatementStart(text), 0);
    }

    [Fact]
    public void Origins_remember_and_forget_on_close()
    {
        var origins = new WikiTabOrigins();
        var id = Guid.NewGuid();
        origins.Remember(id, new WikiTabOrigin("q", "SELECT 1 FROM DUAL"));
        Assert.Equal(new WikiTabOrigin("q", "SELECT 1 FROM DUAL"), origins.For(id));
        origins.Forget(id);
        Assert.Null(origins.For(id));

        using var f = Create();
        var wiki = f.Tabs.Open("사원", Sql, f.Rig.Profile.Id, new Dictionary<string, string>(), Question);
        var plain = f.Tabs.Open("그냥", Sql, f.Rig.Profile.Id, new Dictionary<string, string>());

        Assert.Equal(new WikiTabOrigin(Question, Sql), f.Origins.For(wiki!.Value));
        Assert.Null(f.Origins.For(plain!.Value)); // 질문 없이 연 탭은 기억하지 않는다

        f.Rig.Host.Close(f.Tab(wiki));
        Assert.Null(f.Origins.For(wiki.Value)); // 탭이 닫히면 잊는다
    }

    [Fact]
    public async Task Run_card_offers_register_and_disables_after_tab_closed()
    {
        using var f = Create();
        var id = f.Tabs.Open("사원", Sql, f.Rig.Profile.Id, new Dictionary<string, string>(), Question)!.Value;
        _ = f.Tabs.Open("다른 탭", "SELECT 1 FROM DUAL", f.Rig.Profile.Id, new Dictionary<string, string>()); // 이 탭이 활성이 된다

        var card = AiTuningFlow.RunCard(f.Tabs, id, "사원");
        Assert.True(card.HasRegister);
        Assert.True(card.RegisterCommand.CanExecute(null));

        await card.RegisterCommand.ExecuteAsync(null);

        var (editor, active) = Assert.Single(f.Registered);
        Assert.Same(f.Tab(id), editor);
        Assert.Same(editor, active); // 그 탭을 활성으로 만든 뒤 등록한다

        var changed = 0;
        card.RegisterCommand.CanExecuteChanged += (_, _) => changed++;
        f.Rig.Host.Close(f.Tab(id));

        Assert.True(changed > 0, "단추가 다시 읽도록 CanExecuteChanged 를 알린다");
        Assert.False(card.RegisterCommand.CanExecute(null));
    }

    [Fact]
    public async Task Register_failure_from_the_card_is_not_thrown()
    {
        using var f = Create();
        var tabs = new HostWikiSqlTabs(new NoServices())
        {
            HostSource = () => f.Rig.Host,
            RegisterSource = (_, _) => throw new InvalidOperationException("WikiRegisterService 가 없습니다."),
        };
        var id = tabs.Open("사원", Sql, f.Rig.Profile.Id, new Dictionary<string, string>(), Question)!.Value;

        Assert.False(await tabs.RegisterAsync(id, CancellationToken.None)); // 메뉴 명령처럼 기록만 남기고 UI 스레드로 던지지 않는다
    }

    [Fact]
    public async Task Card_says_so_when_the_register_window_cannot_open()
    {
        using var f = Create();
        var tabs = new HostWikiSqlTabs(new NoServices()) { HostSource = () => f.Rig.Host }; // 등록 흐름이 없다: 등록이 false
        var id = tabs.Open("사원", Sql, f.Rig.Profile.Id, new Dictionary<string, string>(), Question)!.Value;
        var card = AiTuningFlow.RunCard(tabs, id, "사원");

        await card.RegisterCommand.ExecuteAsync(null);

        Assert.Equal(WikiChatText.L(WikiChatText.CardRegisterFailed), card.Status);
        Assert.True(card.HasStatus);
        Assert.True(card.TabOpen); // 탭은 열려 있다: 다시 누를 수 있다
        Assert.True(card.RegisterCommand.CanExecute(null));

        // 열었으면 앞의 실패 알림을 지운다.
        var opened = new WikiSqlRunCard("사원", _ => Task.FromResult<bool?>(true), _ => Task.FromResult<bool?>(true)) { Status = "이전 알림" };
        await opened.RegisterCommand.ExecuteAsync(null);
        Assert.Equal("", opened.Status);
    }

    [Fact]
    public Task Edited_wiki_tab_run_suggests_register_once() => HeadlessHost.Run(async () => // 실행 뒤 이어지는 일(탭 글 읽기)이 앱처럼 UI 스레드에서 돈다
    {
        using var f = Create();
        var id = f.Tabs.Open("사원", Sql, f.Rig.Profile.Id, new Dictionary<string, string>(), Question)!.Value;
        var tab = f.Tab(id);
        SetText(tab, "SELECT ename, sal FROM EMP WHERE deptno = 10");

        f.Rig.Exec.Handler = (s, _) => Task.FromResult(new ExecutionResult(s, ExecutionStatus.Failed) { Error = new DbError("ORA-00904", "invalid identifier") });
        await f.Tabs.RunAsync(id, CancellationToken.None);
        Assert.Empty(f.Suggestions); // 실패한 실행은 제안하지 않는다

        f.Rig.Exec.Handler = (s, _) => Task.FromResult(Rig.Query(s, "SMITH"));
        Assert.True(await f.Tabs.RunAsync(id, CancellationToken.None));
        Assert.True(await f.Tabs.RunAsync(id, CancellationToken.None));

        Assert.Single(f.Suggestions); // 탭마다 한 번만
        Assert.Same(tab, Assert.Single(f.Dialogs.Notices).Tab);
        Assert.False(Assert.Single(f.Dialogs.Notices).Failure);
    });

    [Fact]
    public Task Unedited_wiki_tab_run_does_not_suggest() => HeadlessHost.Run(async () => // 실행 뒤 이어지는 일(탭 글 읽기)이 앱처럼 UI 스레드에서 돈다
    {
        using var f = Create();
        var id = f.Tabs.Open("사원", Sql, f.Rig.Profile.Id, new Dictionary<string, string>(), Question)!.Value;

        Assert.True(await f.Tabs.RunAsync(id, CancellationToken.None));
        SetText(f.Tab(id), "  SELECT ename\n  FROM   EMP\n WHERE deptno = 10\n"); // 공백만 바꿨다
        Assert.True(await f.Tabs.RunAsync(id, CancellationToken.None));

        var plain = f.Tabs.Open("그냥", Sql, f.Rig.Profile.Id, new Dictionary<string, string>())!.Value;
        SetText(f.Tab(plain), "SELECT ename, sal FROM EMP WHERE deptno = 10"); // 위키가 연 탭이 아니다
        Assert.True(await f.Tabs.RunAsync(plain, CancellationToken.None));

        Assert.Empty(f.Suggestions);
    });
}
