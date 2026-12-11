using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Tests.Features.Execution;
using Oranda.Core.Connection;
using Oranda.Core.Execution;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 위키 답의 SQL 을 새 탭으로 열고 실행하는 앱 구현(<see cref="HostWikiSqlTabs"/>, 사용자 결정 2026-12-11): 실제 편집기 호스트·실행 컨트롤러·탭 바인드 목록,
/// 실행 엔진·세션만 가짜. 값을 다 받은 바인드는 묻지 않고 그 값으로 실행하고, 모자라면 「바인드 변수」 창에서 멈춘다(받은 값은 채워 둔다). SQL 글은 바꾸지 않는다.
/// </summary>
[Collection("GridEditStatics")]
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed class WikiSqlTabsTests
{
    private const string Sql = "/* 출처\n - 원본 쿼리: queries/emp/EMP001.md\n*/\nSELECT ename FROM EMP WHERE hiredate >= TO_DATE(:FR_DD, 'YYYYMMDD') AND deptno = :DEPTNO";

    private sealed class NoServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }

    private static (Rig Rig, HostWikiSqlTabs Tabs) Create()
    {
        var rig = new Rig(new ConnectionProfile("dev", "scott", "localhost:1521/FREEPDB1", Id: Guid.NewGuid()));
        rig.Exec.Handler = (s, _) => Task.FromResult(Rig.Query(s, "SMITH"));
        return (rig, new HostWikiSqlTabs(new NoServices()) { HostSource = () => rig.Host, ControllerSource = () => rig.Controller });
    }

    [Fact]
    public async Task All_binds_given_run_once_with_those_values_and_the_sql_keeps_its_binds()
    {
        var (rig, tabs) = Create();
        using var _ = rig;

        var id = tabs.Open("입사자", Sql, rig.Profile.Id, new Dictionary<string, string> { ["FR_DD"] = "20261201", ["DEPTNO"] = "10" });

        var tab = Assert.Single(rig.Host.Tabs, t => t.TabId == id);
        Assert.Same(tab, rig.Host.Active);
        Assert.Equal(Sql, tab.Text); // 출처 주석·바인드 변수 그대로
        Assert.Equal(rig.Profile.Id, tab.ConnectionProfileId);
        Assert.Equal("입사자", tab.Title);
        Assert.Equal("20261201", tab.Binds.FindSet("FR_DD")!.Text);

        Assert.True(await tabs.RunAsync(id!.Value, CancellationToken.None));

        var statement = Assert.Single(rig.Exec.Statements);
        Assert.StartsWith("SELECT ename FROM EMP", statement.Text, StringComparison.Ordinal);
        Assert.Equal("20261201", rig.Exec.LastBinds!["FR_DD"].Value);
        Assert.Equal("10", rig.Exec.LastBinds!["DEPTNO"].Value);
    }

    [Fact]
    public async Task Missing_binds_stop_at_the_bind_panel_with_the_given_values_filled()
    {
        var (rig, tabs) = Create();
        using var _ = rig;

        var id = tabs.Open("입사자", Sql, rig.Profile.Id, new Dictionary<string, string> { ["FR_DD"] = "20261201" });

        Assert.False(await tabs.RunAsync(id!.Value, CancellationToken.None));

        Assert.Empty(rig.Exec.Statements); // DEPTNO 값이 없다: NULL 로 실행하지 않는다
        var tab = rig.Host.Tabs.Single(t => t.TabId == id);
        Assert.Equal("20261201", tab.Binds.FindSet("FR_DD")!.Text);
        Assert.NotNull(tab.Binds.Find("DEPTNO"));
        Assert.Contains(rig.Panels, p => p.StartsWith("show ", StringComparison.Ordinal)); // 「바인드 변수」 창을 띄운다

        tab.Binds.Find("DEPTNO")!.Text = "20";
        Assert.True(await tabs.RunAsync(id.Value, CancellationToken.None)); // 값을 넣으면 같은 길로 실행된다
        Assert.Equal("20", rig.Exec.LastBinds!["DEPTNO"].Value);
    }

    [Fact]
    public async Task A_closed_tab_is_not_run()
    {
        var (rig, tabs) = Create();
        using var _ = rig;

        Assert.False(await tabs.RunAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.False(tabs.IsOpen(Guid.NewGuid()));
        Assert.Null(tabs.Snapshot(Guid.NewGuid()));
        Assert.Null(tabs.SetBinds(Guid.NewGuid(), new Dictionary<string, string> { ["FR_DD"] = "20260101" }));
        Assert.Empty(rig.Exec.Statements);
    }

    [Fact]
    public async Task The_caret_starts_at_the_statement_after_the_sources_comment_and_the_run_path_still_finds_it()
    {
        var (rig, tabs) = Create();
        using var _ = rig;

        var id = tabs.Open("입사자", Sql, rig.Profile.Id, new Dictionary<string, string> { ["FR_DD"] = "20261201", ["DEPTNO"] = "10" });

        var tab = rig.Host.Tabs.Single(t => t.TabId == id);
        Assert.Equal(Sql.IndexOf("SELECT", StringComparison.Ordinal), tab.CaretOffset); // 출처 주석 안(0)이 아니라 문장 머리
        Assert.StartsWith("SELECT ename", new EditorContext { Host = rig.Host }.GetCurrentStatement()!.Text, StringComparison.Ordinal); // 다음 위키 보내기가 이 문장을 본다
        Assert.True(await tabs.RunAsync(id!.Value, CancellationToken.None));
        Assert.StartsWith("SELECT ename FROM EMP", Assert.Single(rig.Exec.Statements).Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Set_binds_changes_only_the_values_of_an_open_tab_and_the_snapshot_shows_them()
    {
        var (rig, tabs) = Create();
        using var _ = rig;
        var id = tabs.Open("입사자", Sql, rig.Profile.Id, new Dictionary<string, string> { ["FR_DD"] = "20261201" })!.Value;

        var applied = tabs.SetBinds(id, new Dictionary<string, string> { [":fr_dd"] = "20260101", ["DEPTNO"] = "20", ["OTHER"] = "1" });

        Assert.Equal([new("FR_DD", "20260101"), new("DEPTNO", "20")], applied); // 글에 없는 이름은 넣지 않는다
        var tab = rig.Host.Tabs.Single(t => t.TabId == id);
        Assert.Equal(Sql, tab.Text); // SQL 글은 그대로
        Assert.Same(tab, rig.Host.Active);
        var snapshot = tabs.Snapshot(id)!;
        Assert.Equal("입사자", snapshot.Title);
        Assert.Equal(rig.Profile.Id, snapshot.ConnectionProfileId);
        Assert.Contains(new KeyValuePair<string, string>("FR_DD", "20260101"), snapshot.Binds);
        Assert.Contains(new KeyValuePair<string, string>("DEPTNO", "20"), snapshot.Binds);
    }
}
