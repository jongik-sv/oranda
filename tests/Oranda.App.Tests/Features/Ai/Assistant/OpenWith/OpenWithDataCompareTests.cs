using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.App.Features.DataCompare;
using Oranda.App.Features.DataCopy;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Testing;
using Oranda.Testing.Rollback;

namespace Oranda.App.Tests.Features.Ai.Assistant.OpenWith;

/// <summary>기능 8 「개발과 운영 EMP 데이터 비교」: <c>open_with</c> form data_compare(ai-chat-1221 레인 B). DB 링크 없이 앱이 두 접속을 읽는다.</summary>
public class OpenWithDataCompareTests
{
    private static readonly ConnectionProfile DevProfile = OpenWithRig.Dev();
    private static readonly ConnectionProfile ProdProfile = OpenWithRig.Prod();

    [Fact]
    public async Task Even_a_development_pair_asks_first_and_the_next_call_returns_counts_only()
    {
        var (form, desk, rig) = Rig();
        var session = Session(DevProfile);

        var asked = await Call(form, session, Emp());

        Assert.Equal("needs_user", OpenWithRig.Text(asked, "status"));
        Assert.Empty(desk.Runs);

        await rig.Card().RunCommand.ExecuteAsync(null);

        var run = Assert.Single(desk.Runs);
        Assert.Equal((DevProfile.Id, ProdProfile.Id), (run.SourceProfile.Id, run.TargetProfile.Id)); // 기본: 다른 접속을 이 접속에 맞춘다
        Assert.Equal(new DbObjectRef("SCOTT", "EMP", "TABLE"), run.TargetTable);
        Assert.False(run.DeleteExtra);

        var counts = await Call(form, session, Emp());
        Assert.Equal("done", OpenWithRig.Text(counts, "status"));
        Assert.Equal(2, counts.Result!["changed"]!.GetValue<int>());
        Assert.True(counts.Result!["script_opened"]!.GetValue<bool>());
        Assert.NotNull(counts.Result!["delete_extra_off"]);
        Assert.Contains("not run", OpenWithRig.Text(counts, "next"), StringComparison.Ordinal);
        Assert.Single(desk.Runs); // 다시 읽지 않는다
    }

    [Fact]
    public async Task Script_for_this_swaps_the_sides_and_where_keys_and_delete_are_passed_with_literals_restored()
    {
        var (form, desk, rig) = Rig();
        var vault = new LiteralVault();
        var session = OpenWithRig.Session(ProdProfile, vault);
        var placeholder = vault.Add("'10'");
        var args = new JsonObject
        {
            ["form"] = "data_compare", ["object"] = "app.emp", ["other_connection"] = "dev", ["other_object"] = "EMP",
            ["script_for"] = "this", ["where"] = "DEPTNO = " + placeholder, ["key_columns"] = new JsonArray("empno", "\"Ename\""), ["delete_extra"] = true,
        };

        var asked = await Call(form, session, args);
        Assert.Equal("needs_user", OpenWithRig.Text(asked, "status"));
        Assert.Contains("'10'", rig.Card().Note, StringComparison.Ordinal); // 사람은 실제 조건을 보고 누른다
        await rig.Card().RunCommand.ExecuteAsync(null);

        var run = Assert.Single(desk.Runs);
        Assert.Equal((DevProfile.Id, ProdProfile.Id), (run.SourceProfile.Id, run.TargetProfile.Id));
        Assert.Equal(new DbObjectRef("APP", "EMP", "TABLE"), run.TargetTable);
        Assert.Equal("DEPTNO = '10'", run.Where);
        Assert.Equal(["EMPNO", "ENAME"], run.Keys);
        Assert.True(run.DeleteExtra);
    }

    [Fact]
    public async Task A_level_below_metadata_or_unknown_connections_are_refused_before_any_card()
    {
        var (form, _, rig) = Rig(OpenWithRig.Prod(level: AiAccessLevel.Off));
        var low = await Call(form, Session(DevProfile), Emp());
        Assert.Equal(AgentErrorCodes.Level, low.ErrorCode);

        var unknown = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "data_compare", ["object"] = "EMP", ["other_connection"] = "none" });
        Assert.Equal(AgentErrorCodes.Connection, unknown.ErrorCode);

        var same = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "data_compare", ["object"] = "EMP" });
        Assert.Equal(AgentErrorCodes.InvalidArguments, same.ErrorCode);

        var bad = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "data_compare", ["object"] = "EMP", ["other_connection"] = "prod", ["script_for"] = "both" });
        Assert.Equal(AgentErrorCodes.InvalidArguments, bad.ErrorCode);
        Assert.Empty(rig.Cards);
    }

    [Fact]
    public async Task A_failed_comparison_leaves_the_card_usable_and_no_chat_means_no_card()
    {
        var (form, desk, rig) = Rig();
        desk.Failure = "테이블을 찾지 못했습니다: SCOTT.EMP";

        await Call(form, Session(DevProfile), Emp());
        await rig.Card().RunCommand.ExecuteAsync(null);

        Assert.False(rig.Card().IsFinished);
        Assert.Contains("SCOTT.EMP", rig.Card().Status, StringComparison.Ordinal);
        Assert.Equal("needs_user", OpenWithRig.Text(await Call(form, Session(DevProfile), Emp()), "status")); // 결과가 없으면 다시 묻는다

        var (form2, _, rig2) = Rig();
        rig2.CloseChat();
        Assert.Equal(AgentErrorCodes.ToolFailed, (await Call(form2, Session(DevProfile), Emp())).ErrorCode);
    }

    [Fact]
    public Task The_window_model_is_filled_compared_and_the_script_goes_to_a_new_tab_of_the_target() => HeadlessHost.Run(async () =>
    {
        var h = new Window();
        var vm = h.Create(DevProfile, ProdProfile);
        await vm.InitializeAsync();
        var request = new DataCompareRequest(DevProfile, new DbObjectRef("SCOTT", "EMP", "TABLE"), ProdProfile, new DbObjectRef("SCOTT", "EMP", "TABLE"));

        var outcome = await AppDataCompareDesk.RunAsync(vm, request);

        Assert.Null(outcome.Failure);
        Assert.Equal((3, 3, 1), (outcome.SourceRows, outcome.TargetRows, outcome.Same));
        Assert.Equal((1, 1, 1), (outcome.OnlyInSource, outcome.OnlyInTarget, outcome.Changed));
        Assert.True(outcome.ScriptOpened);
        var (text, target) = Assert.Single(h.Editors);
        Assert.Equal(ProdProfile.Id, target);
        Assert.DoesNotContain("DELETE", text, StringComparison.OrdinalIgnoreCase); // delete_extra 를 주지 않았다
        Assert.All(h.Opened, p => Assert.True(p.ReadOnly));
    });

    [Fact]
    public Task Equal_tables_open_no_script_and_a_missing_connection_is_a_failure() => HeadlessHost.Run(async () =>
    {
        var h = new Window();
        h.Rows["produser"] = h.Rows["scott"];
        var vm = h.Create(DevProfile, ProdProfile with { User = "produser" });
        await vm.InitializeAsync();
        var emp = new DbObjectRef("SCOTT", "EMP", "TABLE");
        h.Metadata.Tables[new DbObjectRef("PRODUSER", "EMP", "TABLE")] = h.Metadata.Tables[emp];

        var same = await AppDataCompareDesk.RunAsync(vm, new DataCompareRequest(DevProfile, emp, ProdProfile, new DbObjectRef("PRODUSER", "EMP", "TABLE")));
        Assert.Null(same.Failure);
        Assert.False(same.ScriptOpened);
        Assert.Empty(h.Editors);

        var missing = await AppDataCompareDesk.RunAsync(vm, new DataCompareRequest(OpenWithRig.Dev("gone"), emp, ProdProfile, emp));
        Assert.NotNull(missing.Failure);
    });

    private static Task<AgentToolOutput> Call(OpenDataCompareForm form, AgentSession session, JsonObject args) => OpenWithRig.CallAsync(form, session, args);

    private static AgentSession Session(ConnectionProfile profile) => OpenWithRig.Session(profile, new LiteralVault());

    private static JsonObject Emp() => new() { ["form"] = "data_compare", ["object"] = "EMP", ["other_connection"] = "prod" };

    private static (OpenDataCompareForm Form, FakeDesk Desk, OpenWithRig Rig) Rig(ConnectionProfile? other = null)
    {
        var rig = new OpenWithRig();
        var desk = new FakeDesk([DevProfile, other ?? ProdProfile]);
        return (new OpenDataCompareForm(rig) { Desk = desk }, desk, rig);
    }

    private sealed class FakeDesk(List<ConnectionProfile> profiles) : IDataCompareDesk
    {
        public List<DataCompareRequest> Runs { get; } = [];

        public string? Failure { get; set; }

        public Task<IReadOnlyList<ConnectionProfile>> ProfilesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ConnectionProfile>>(profiles);

        public Task<DataCompareOutcome> RunAsync(DataCompareRequest request, CancellationToken ct)
        {
            Runs.Add(request);
            return Task.FromResult(new DataCompareOutcome(10, 11, 7, 1, 2, 2, ScriptOpened: true, Failure));
        }
    }

    /// <summary>데이터 비교 창 모델의 가짜 한 벌(접속 목록·읽기 전용 세션·행 흐름·편집기 탭).</summary>
    private sealed class Window
    {
        public Window()
        {
            var emp = Emp(new DbObjectRef("SCOTT", "EMP", "TABLE"));
            Metadata.Tables[emp.Table] = emp;
            Rows["scott"] = [["7698", "BLAKE", "2850"], ["7839", "KING", "5000"], ["7900", "JAMES", "950"]];
        }

        public List<ConnectionProfile> Opened { get; } = [];

        public List<(string Text, Guid? Profile)> Editors { get; } = [];

        public FakeMetadataProvider Metadata { get; } = new();

        /// <summary>접속 사용자 → 행. dev 와 prod 의 사용자가 같으면(scott) 접속 Id 로 가른다.</summary>
        public Dictionary<string, object?[][]> Rows { get; } = new(StringComparer.Ordinal);

        public DataCompareViewModel Create(params ConnectionProfile[] profiles) => new(new DataCompareServices
        {
            Copy = new DataCopyServices
            {
                ProfileLoader = _ => Task.FromResult<IReadOnlyList<ConnectionProfile>>(profiles),
                SessionOpener = (p, _) =>
                {
                    Opened.Add(p);
                    return Task.FromResult<ISession?>(new FakeSession(p, purpose: SessionPurpose.Dedicated));
                },
            },
            Metadata = Metadata,
            DialectOf = _ => new FakeRollbackDialect(),
            TextOf = _ => null,
            RowStreamer = Stream,
            EditorOpener = (text, id) =>
            {
                Editors.Add((text, id));
                return true;
            },
            SessionCloser = _ => Task.CompletedTask,
        });

        private async IAsyncEnumerable<object?[]> Stream(ISession s, string sql, [EnumeratorCancellation] CancellationToken ct)
        {
            object?[][] rows = s.Profile.Id == ProdProfile.Id && s.Profile.User == "scott"
                ? [["7698", "BLAKE", "2900"], ["7839", "KING", "5000"], ["8000", "TEMP", null]]
                : Rows[s.Profile.User];
            foreach (var row in rows)
            {
                await Task.Yield();
                ct.ThrowIfCancellationRequested();
                yield return row;
            }
        }

        private static TableInfo Emp(DbObjectRef table) => new(table,
            [new ColumnInfo("EMPNO", 1, "NUMBER"), new ColumnInfo("ENAME", 2, "VARCHAR2"), new ColumnInfo("SAL", 3, "NUMBER")])
        {
            Constraints = [new ConstraintInfo("PK_EMP", ConstraintKind.PrimaryKey, ["EMPNO"])],
        };
    }
}

/// <summary>카드를 누른 뒤 「같은 값으로 다시 부르기」 는 처리기가 앱 내내 하나(싱글턴)라서 된다: 게이트가 실행마다 처리기를 다시 꺼내도 같은 것이 온다.</summary>
public class OpenWithHandlerLifetimeTests
{
    [Fact]
    public void The_handler_is_a_singleton_so_pressed_results_survive_between_calls()
    {
        var registration = (Oranda.Core.Composition.OrandaServiceAttribute)Attribute.GetCustomAttribute(
            typeof(OpenWithHandler), typeof(Oranda.Core.Composition.OrandaServiceAttribute))!;

        Assert.Equal(Oranda.Core.Composition.ServiceLifetimeKind.Singleton, registration.Lifetime);
    }
}
