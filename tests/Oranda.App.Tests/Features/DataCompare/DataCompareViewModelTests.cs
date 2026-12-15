using Avalonia.Controls;
using System.Runtime.CompilerServices;
using Oranda.App.Features.DataCompare;
using Oranda.App.Features.DataCopy;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer.Compare;
using Oranda.Testing;
using Oranda.Testing.Rollback;

namespace Oranda.App.Tests.Features.DataCompare;

/// <summary>도구 「데이터 비교…」 화면 모델: 두 쪽을 읽기 전용 세션으로 읽어 견주고, 스크립트는 대상 접속의 새 편집기 탭에만 연다.</summary>
public sealed class DataCompareViewModelTests
{
    private static readonly ConnectionProfile Prod = new("운영", "scott", "db.example.com:1521/PROD", Id: Guid.NewGuid(), Environment: ConnectionEnvironment.Production);
    private static readonly ConnectionProfile Dev = new("개발", "dev", "192.0.2.10:1521/DEV", Id: Guid.NewGuid());

    private static readonly DbObjectRef SourceEmp = new("SCOTT", "EMP", "TABLE");
    private static readonly DbObjectRef TargetEmp = new("DEV", "EMP", "TABLE");

    private static TableInfo Emp(DbObjectRef table, bool pk = true) => new(table,
        [new ColumnInfo("EMPNO", 1, "NUMBER"), new ColumnInfo("ENAME", 2, "VARCHAR2"), new ColumnInfo("SAL", 3, "NUMBER")])
    {
        Constraints = pk ? [new ConstraintInfo("PK_EMP", ConstraintKind.PrimaryKey, ["EMPNO"])] : [],
    };

    /// <summary>가짜 한 벌: 연 세션(받은 프로필)·닫은 세션·보낸 SELECT·연 편집기 글.</summary>
    private sealed class Harness
    {
        public List<ConnectionProfile> Opened { get; } = [];
        public List<(ConnectionProfile Profile, int Count)> Batches { get; } = [];
        public List<ISession> Closed { get; } = [];
        public List<string> Queries { get; } = [];
        public List<(string Text, Guid? Profile)> Editors { get; } = [];
        public FakeMetadataProvider Metadata { get; } = new();
        public Dictionary<string, object?[][]> RowsByUser { get; } = new(StringComparer.Ordinal);

        public DataCompareViewModel Create(params ConnectionProfile[] profiles)
        {
            var copy = new DataCopyServices
            {
                ProfileLoader = _ => Task.FromResult<IReadOnlyList<ConnectionProfile>>(profiles),
                SessionOpener = (p, _) =>
                {
                    Opened.Add(p);
                    return Task.FromResult<ISession?>(new FakeSession(p, purpose: SessionPurpose.Dedicated));
                },
                SessionsOpener = (p, count, _) =>
                {
                    Batches.Add((p, count));
                    var sessions = Enumerable.Range(0, count).Select(_ => (ISession)new FakeSession(p, purpose: SessionPurpose.Dedicated)).ToList();
                    return Task.FromResult(new Oranda.App.Features.DedicatedSession.DedicatedSessionBatch(sessions, null));
                },
            };
            return new DataCompareViewModel(new DataCompareServices
            {
                Copy = copy,
                Metadata = Metadata,
                DialectOf = _ => new FakeRollbackDialect(),
                TextOf = _ => null,
                RowStreamer = Stream,
                EditorOpener = (text, id) =>
                {
                    Editors.Add((text, id));
                    return true;
                },
                SessionCloser = s =>
                {
                    Closed.Add(s);
                    return Task.CompletedTask;
                },
            });
        }

        private async IAsyncEnumerable<object?[]> Stream(ISession s, string sql, [EnumeratorCancellation] CancellationToken ct)
        {
            Queries.Add(sql);
            foreach (var row in RowsByUser[s.Profile.User])
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                yield return row;
            }
        }
    }

    private static Harness Standard()
    {
        var h = new Harness();
        h.Metadata.Tables[SourceEmp] = Emp(SourceEmp);
        h.Metadata.Tables[TargetEmp] = Emp(TargetEmp);
        h.RowsByUser["scott"] = [["7839", "KING", "5000"], ["7698", "BLAKE", "2850"]];
        h.RowsByUser["scott"] = [["7698", "BLAKE", "2850"], ["7839", "KING", "5000"], ["7900", "JAMES", "950"]];
        h.RowsByUser["dev"] = [["7698", "BLAKE", "2900"], ["7839", "KING", "5000"], ["8000", "TEMP", null]];
        return h;
    }

    private static async Task<(Harness H, DataCompareViewModel Vm)> ComparedAsync()
    {
        var h = Standard();
        var vm = h.Create(Prod, Dev);
        await vm.InitializeAsync();
        vm.SourceConnection = vm.Connections[0];
        vm.TargetConnection = vm.Connections[1];
        vm.SourceTable = "emp";
        await vm.CompareAsync();
        return (h, vm);
    }

    [Fact]
    public Task Compare_reads_both_sides_read_only_and_shows_each_category() => HeadlessHost.Run(async () =>
    {
        var (h, vm) = await ComparedAsync();

        Assert.False(vm.StatusIsError, vm.StatusText);
        Assert.All(h.Opened, p => Assert.True(p.ReadOnly)); // 운영 원본도, 대상도 읽기 전용 세션
        Assert.Equal([Prod.Id, Dev.Id], h.Opened.Select(p => p.Id));
        Assert.Equal(2, h.Closed.Count);
        Assert.All(h.Queries, q => Assert.StartsWith("SELECT ", q, StringComparison.Ordinal));
        Assert.Contains("FROM \"SCOTT\".\"EMP\" t", h.Queries[0], StringComparison.Ordinal);
        Assert.Contains("FROM \"DEV\".\"EMP\" t", h.Queries[1], StringComparison.Ordinal); // 대상 계정 = 대상 접속 계정, 테이블 = 원본과 같은 이름
        Assert.Contains("같음 1", vm.CountsText, StringComparison.Ordinal);

        Assert.True(vm.HasResult);
        Assert.Equal(DiffKind.Changed, vm.SelectedCategory!.Kind);
        Assert.Equal(["EMPNO", "ENAME", "SAL"], vm.ColumnNames);
        var changed = Assert.Single(vm.Rows);
        Assert.Equal("2850 → 2900", changed.Cells[2]);
        Assert.Equal([false, false, true], changed.Changed);

        vm.SelectedCategory = vm.Categories.Single(c => c.Kind == DiffKind.OnlyInTarget);
        Assert.Equal(["8000", "TEMP", "(NULL)"], Assert.Single(vm.Rows).Cells);
        vm.SelectedCategory = vm.Categories.Single(c => c.Kind == DiffKind.OnlyInSource);
        Assert.Equal("JAMES", Assert.Single(vm.Rows).Cells[1]);
    });

    [Fact]
    public Task Script_opens_in_a_new_editor_on_the_target_and_is_never_executed() => HeadlessHost.Run(async () =>
    {
        var (h, vm) = await ComparedAsync();
        var queriesBefore = h.Queries.Count;
        vm.IncludeDelete = true;

        Assert.True(vm.OpenScript());

        var (text, profile) = Assert.Single(h.Editors);
        Assert.Equal(Dev.Id, profile);
        Assert.Contains("DELETE FROM \"DEV\".\"EMP\" WHERE \"EMPNO\" = 8000;", text, StringComparison.Ordinal);
        Assert.Contains("MERGE INTO \"DEV\".\"EMP\" t USING (SELECT 7698 AS \"EMPNO\"", text, StringComparison.Ordinal);
        Assert.Contains("MERGE INTO \"DEV\".\"EMP\" t USING (SELECT 7900 AS \"EMPNO\"", text, StringComparison.Ordinal);
        Assert.Contains("-- 대상: DEV.EMP @ 개발", text, StringComparison.Ordinal);
        Assert.Equal(queriesBefore, h.Queries.Count); // 스크립트를 만들며 아무것도 보내지 않는다
        Assert.Contains("실행하지 않았습니다", vm.StatusText, StringComparison.Ordinal);

        vm.UsePlainDml = true;
        vm.IncludeInsert = false;
        vm.IncludeDelete = false;
        Assert.True(vm.OpenScript());
        Assert.Contains("UPDATE \"DEV\".\"EMP\" SET \"SAL\" = 2850 WHERE \"EMPNO\" = 7698;", h.Editors[1].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("INSERT INTO", h.Editors[1].Text, StringComparison.Ordinal);
    });

    [Fact]
    public Task Window_grid_shows_compared_columns_and_follows_the_category() => HeadlessHost.Run(async () =>
    {
        var (_, vm) = await ComparedAsync();
        var window = new DataCompareWindow { DataContext = vm };
        window.Show();
        HeadlessHost.Settle(window);
        var grid = window.FindControl<Oranda.App.Features.SessionMonitor.MonitorGrid>("RowGrid")!;

        await HeadlessHost.WaitUntil(() => grid.Model?.RowCount == 1);
        Assert.Equal(["EMPNO", "ENAME", "SAL"], grid.Model!.Columns.Select(c => c.Name));
        Assert.Equal("2850 → 2900", grid.Model.GetCellText(0, 2));
        Assert.True(window.FindControl<Avalonia.Controls.Button>("ScriptButton")!.IsEnabled);

        vm.SelectedCategory = vm.Categories.Single(c => c.Kind == DiffKind.OnlyInSource);
        await HeadlessHost.WaitUntil(() => grid.Model?.GetCellText(0, 1) == "JAMES");
        window.Close();
    });

    [Fact]
    public Task Production_target_is_allowed_with_a_note() => HeadlessHost.Run(async () =>
    {
        var h = Standard();
        var vm = h.Create(Dev, Prod);
        await vm.InitializeAsync();
        Assert.Empty(vm.TargetNote);
        vm.TargetConnection = vm.Connections[1];
        Assert.Contains("운영", vm.TargetNote, StringComparison.Ordinal);
        Assert.All(vm.Connections, c => Assert.True(c.IsEnabled));
    });

    [Fact]
    public Task Missing_key_shows_an_error_and_closes_sessions() => HeadlessHost.Run(async () =>
    {
        var h = Standard();
        h.Metadata.Tables[SourceEmp] = Emp(SourceEmp, pk: false);
        h.Metadata.Tables[TargetEmp] = Emp(TargetEmp, pk: false);
        var vm = h.Create(Prod, Dev);
        await vm.InitializeAsync();
        vm.TargetConnection = vm.Connections[1];
        vm.SourceTable = "EMP";

        await vm.CompareAsync();

        Assert.True(vm.StatusIsError);
        Assert.Contains("기본 키", vm.StatusText, StringComparison.Ordinal);
        Assert.Equal(2, h.Closed.Count);
        Assert.False(vm.HasResult);
        Assert.Empty(h.Queries);

        // 고른 키로 정렬해 읽는다. 가짜 행은 EMPNO 순이라 ENAME 순서가 아니다: 틀린 결과 대신 정렬 순서 오류로 멈춘다.
        vm.KeyColumns = "ename";
        await vm.CompareAsync();
        Assert.Contains("ORDER BY NLSSORT(t.\"ENAME\", 'NLS_SORT=BINARY')", h.Queries[^1], StringComparison.Ordinal);
        Assert.True(vm.StatusIsError);
        Assert.Contains("정렬 순서", vm.StatusText, StringComparison.Ordinal);
        Assert.Equal(4, h.Closed.Count);
    });

    [Fact]
    public Task Row_cap_and_filters_reach_the_engine_and_queries() => HeadlessHost.Run(async () =>
    {
        var h = Standard();
        var vm = h.Create(Prod, Dev);
        await vm.InitializeAsync();
        vm.TargetConnection = vm.Connections[1];
        vm.SourceTable = "EMP";
        vm.SourceWhere = "WHERE sal > 1000;";
        vm.RowCap = 2;

        await vm.CompareAsync();

        Assert.True(vm.StatusIsError);
        Assert.Contains("한도", vm.StatusText, StringComparison.Ordinal);
        Assert.Contains("WHERE (sal > 1000) AND", h.Queries[0], StringComparison.Ordinal);
        Assert.Equal(2, h.Closed.Count);
    });

    [Fact]
    public Task Same_table_on_the_same_connection_is_refused() => HeadlessHost.Run(async () =>
    {
        var h = Standard();
        var vm = h.Create(Prod);
        await vm.InitializeAsync();
        vm.SourceTable = "EMP";

        await vm.CompareAsync();

        Assert.True(vm.StatusIsError);
        Assert.Empty(h.Opened);
    });

    [Fact]
    public Task Same_connection_opens_both_sessions_with_one_password_prompt() => HeadlessHost.Run(async () =>
    {
        var h = Standard();
        var copyRef = new DbObjectRef("SCOTT", "EMP_COPY", "TABLE");
        h.Metadata.Tables[copyRef] = Emp(copyRef);
        var vm = h.Create(Prod);
        await vm.InitializeAsync();
        vm.SourceTable = "EMP";
        vm.TargetTable = "EMP_COPY";

        await vm.CompareAsync();

        Assert.False(vm.StatusIsError, vm.StatusText);
        Assert.Empty(h.Opened); // 하나씩 여는 경로(접속마다 비밀번호)를 타지 않는다
        var batch = Assert.Single(h.Batches);
        Assert.Equal(Prod.Id, batch.Profile.Id);
        Assert.True(batch.Profile.ReadOnly);
        Assert.Equal(2, batch.Count);
        Assert.Equal(2, h.Closed.Count);
        Assert.Contains("FROM \"SCOTT\".\"EMP_COPY\" t", h.Queries[1], StringComparison.Ordinal);
    });

    [Fact]
    public void Core_messages_have_english_templates()
    {
        var templates = typeof(DataCompareText).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();
        Assert.True(templates.Count >= 20);
        Assert.All(templates, t => Assert.True(Oranda.App.Features.Localization.LiteralTranslator.Table.ContainsKey(t), t));

        // 쪽 이름 값까지 번역해 채운다(영어 화면이 아니면 한국어 그대로).
        var korean = DataCompareViewModel.Text(DataCompareText.DuplicateKey(DataCompareText.TargetSide, "EMPNO=1"));
        Assert.StartsWith("대상에서 키가 겹칩니다(EMPNO=1)", korean, StringComparison.Ordinal);
    }

    [Fact]
    public Task Prefill_from_the_schema_browser_sets_the_source() => HeadlessHost.Run(async () =>
    {
        var h = Standard();
        var vm = h.Create(Prod, Dev);
        await vm.InitializeAsync();
        vm.Prefill(new DbObjectRef("HR", "EMPLOYEES", "TABLE"), Dev);
        Assert.Equal(Dev.Id, vm.SourceConnection!.Profile.Id);
        Assert.Equal("HR", vm.SourceOwner);
        Assert.Equal("EMPLOYEES", vm.SourceTable);
        Assert.Empty(vm.TargetTable);
    });

    [Fact]
    public void Commands_are_registered_next_to_data_copy()
    {
        var doc = File.ReadAllText(Path.Combine(Repo(), "docs", "design", "commands.md"));
        Assert.Contains("`oranda.tools.dataCompare`", doc, StringComparison.Ordinal);

        var registered = Oranda.App.Tests.Shell.ShellTestHelpers.AppContributions.Commands.ToDictionary(c => c.Definition.Id);
        Assert.Equal(typeof(DataCompareCommandHandler), registered[DataCompareCommands.OpenCommandId].HandlerType);
        Assert.Equal(["menu:tools/dataCopy@42"], registered[DataCompareCommands.OpenCommandId].Definition.Placements); // 도구 ▸ 데이터 복사… 바로 아래
        Assert.Equal("!noImplDataCopy", registered[DataCompareCommands.OpenCommandId].Definition.Enablement);
        Assert.DoesNotContain(registered.Values, c => c.Definition.Placements.Any(p => p.StartsWith("context:schema/dataCopy@47", StringComparison.Ordinal)));
    }

    private static string Repo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docs", "design", "commands.md")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("저장소 뿌리를 찾지 못했다.");
    }
}
