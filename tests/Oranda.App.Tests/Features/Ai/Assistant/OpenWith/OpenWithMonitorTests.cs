using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.SqlMonitor;
using Oranda.App.Tests.Features.LockMonitor;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Connection;
using Oranda.Core.Monitoring;
using Oranda.Core.Plans;
using Oranda.Core.Sessions;
using Oranda.Language.Ai.Literals;

namespace Oranda.App.Tests.Features.Ai.Assistant.OpenWith;

/// <summary>
/// 기능 6 「지금 누가 락 잡고 있어 / 느린 SQL 뭐야」: <c>open_with</c> form lock_monitor·sql_monitor(ai-chat-1221 레인 B 2차).
/// 창은 시험용 모니터(결과를 바로 넣는다: <c>PostToUi = a => a()</c>)로 만든다 — 앱에서는 결과가 UI 스레드에 나중에 들어가므로
/// <see cref="AppMonitorDesk"/> 가 낮은 우선순위로 한 바퀴 돌린 뒤 본다(이 시험은 그 기다림을 대신하지 않는다).
/// </summary>
public class OpenWithMonitorTests
{
    // ---- lock_monitor ----

    [Fact]
    public async Task Locks_opens_the_monitor_and_returns_every_chain_with_names_at_query_level_and_never_kills()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Query);
        var (form, desk) = LockRig(profile);

        var output = await Call(form, profile, Locks());

        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.Equal("opened", OpenWithRig.Text(output, "window"));
        Assert.Equal(1, desk.LockStarts);
        Assert.Equal(3, output.Result!["chains"]!.GetValue<int>());
        Assert.Equal(8, output.Result!["sessions"]!.GetValue<int>());
        Assert.Equal(0, output.Result!["omitted_sessions"]!.GetValue<int>());
        Assert.Equal("as_is", OpenWithRig.Text(output, "names"));
        var text = OpenWithRig.Text(output, "chains_text")!;
        foreach (var key in new[] { FakeLockMonitor.H1, FakeLockMonitor.W2, FakeLockMonitor.H2, FakeLockMonitor.W4, FakeLockMonitor.H3, FakeLockMonitor.W5 })
        {
            Assert.Contains("session " + LockText.Key(key), text, StringComparison.Ordinal); // 고른 사슬만이 아니라 전부
        }

        Assert.Contains("MES_APP", text, StringComparison.Ordinal);
        Assert.Contains("MES.LOT_HIST", text, StringComparison.Ordinal);
        Assert.Contains("sql_id: 7h35uxf5uhmm1", text, StringComparison.Ordinal);
        Assert.Contains("Only the user can kill", OpenWithRig.Text(output, "next"), StringComparison.Ordinal);
        var h = desk.Harnesses.Single();
        Assert.Empty(h.Monitor.Killed);
        Assert.Null(h.Asked); // KILL 확인 창도 열지 않는다
    }

    [Fact]
    public async Task Locks_at_metadata_level_send_placeholders_instead_of_names()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Metadata);
        var (form, _) = LockRig(profile);

        var output = await Call(form, profile, Locks());

        Assert.Equal("placeholders", OpenWithRig.Text(output, "names"));
        var text = OpenWithRig.Text(output, "chains_text")!;
        Assert.Contains("USER1", text, StringComparison.Ordinal);
        Assert.DoesNotContain("MES_APP", text, StringComparison.Ordinal);
        Assert.DoesNotContain("MES_RPT", text, StringComparison.Ordinal);
        Assert.Contains("MES.LOT_HIST", text, StringComparison.Ordinal); // 객체 이름은 메타데이터
    }

    [Fact]
    public async Task Locks_use_the_open_window_as_is_and_read_again_only_with_refresh()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Query);
        var (form, desk) = LockRig(profile);
        var h = await desk.OpenLockAsync(profile);

        var first = await Call(form, profile, Locks());
        Assert.Equal("already_open", OpenWithRig.Text(first, "window"));
        Assert.Equal(1, h.Monitor.LockCalls);
        Assert.Equal(0, desk.LockStarts);

        var again = await Call(form, profile, Locks(refresh: true));
        Assert.Equal("refreshed", OpenWithRig.Text(again, "window"));
        Assert.Equal(2, h.Monitor.LockCalls);
    }

    [Fact]
    public async Task Locks_with_no_blocking_say_so_and_a_long_chain_is_cut_at_the_cap()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Query);
        var (form, desk) = LockRig(profile);
        var quiet = await desk.OpenLockAsync(profile, m => m.Quiet = true);

        var none = await Call(form, profile, Locks());
        Assert.Equal(0, none.Result!["chains"]!.GetValue<int>());
        Assert.Contains("No session is blocked", OpenWithRig.Text(none, "chains_text"), StringComparison.Ordinal);

        desk.Harnesses.Clear();
        desk.Locks.Clear();
        var waiters = Enumerable.Range(0, 35).Select(i => new BlockingNode(new SessionKey(1, 2000 + i, i + 1), []) { Username = "W" + i, Status = "ACTIVE" }).ToList();
        await desk.OpenLockAsync(profile, m => m.Custom = new LockSnapshot([], new BlockingTree([new BlockingNode(FakeLockMonitor.H1, waiters) { Username = "HOLDER" }]), FakeLockMonitor.Now));

        var cut = await Call(form, profile, Locks());
        Assert.Equal(36, cut.Result!["sessions"]!.GetValue<int>());
        Assert.Equal(36 - 30, cut.Result!["omitted_sessions"]!.GetValue<int>());
        Assert.NotNull(quiet);
    }

    [Fact]
    public async Task Locks_refuse_below_metadata_another_connection_a_denied_account_and_a_failed_read()
    {
        var off = OpenWithRig.Dev(level: AiAccessLevel.Off);
        var (offForm, offDesk) = LockRig(off);
        var low = await Call(offForm, off, Locks());
        Assert.Equal(AgentErrorCodes.Level, low.ErrorCode);
        Assert.Equal(0, offDesk.LockStarts); // 창도 열지 않는다

        var profile = OpenWithRig.Dev(level: AiAccessLevel.Query);
        var other = OpenWithRig.Dev("other", AiAccessLevel.Query);
        var (form, desk) = LockRig(profile);
        await desk.OpenLockAsync(other);
        var elsewhere = await Call(form, profile, Locks());
        Assert.Equal(AgentErrorCodes.Connection, elsewhere.ErrorCode);
        Assert.Contains("\"other\"", elsewhere.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(0, desk.LockStarts); // 사람이 보던 다른 접속의 창을 바꾸지 않는다

        var (deniedForm, deniedDesk) = LockRig(profile, LockHarness.NoPrivilege);
        var denied = await Call(deniedForm, profile, Locks());
        Assert.Equal(AgentErrorCodes.NotAllowed, denied.ErrorCode);
        Assert.Equal(1, deniedDesk.LockStarts);

        var (failForm, failDesk) = LockRig(profile, configure: m => m.Fail = new InvalidOperationException("ORA-03113: end-of-file on communication channel"));
        var failed = await Call(failForm, profile, Locks());
        Assert.Equal(AgentErrorCodes.ToolFailed, failed.ErrorCode);
        Assert.Contains("ORA-03113", failed.ErrorMessage, StringComparison.Ordinal);
        Assert.Single(failDesk.Harnesses);

        var (nullForm, nullDesk) = LockRig(profile);
        nullDesk.CannotOpen = true;
        var notOpened = await Call(nullForm, profile, Locks());
        Assert.Equal(AgentErrorCodes.ToolFailed, notOpened.ErrorCode);
    }

    [Fact]
    public async Task A_monitor_the_menu_opened_on_the_front_connection_is_refused_when_it_is_not_this_chats()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Query);
        var front = OpenWithRig.Dev("front", AiAccessLevel.Query);
        var desk = new FakeDesk { Profile = profile, FrontProfile = front };
        var locks = new OpenLockMonitorForm(new OpenWithRig()) { Desk = desk };
        var sql = new OpenSqlMonitorForm(new OpenWithRig()) { Desk = desk, Masker = new SqlLiteralMasker() };

        var lockOut = await Call(locks, profile, Locks());
        var sqlOut = await Call(sql, profile, Sql());

        Assert.Equal(AgentErrorCodes.Connection, lockOut.ErrorCode); // 메뉴 명령은 앞 접속으로 연다: 다른 접속의 사슬을 이 대화 규칙으로 보내지 않는다
        Assert.Contains("\"front\"", lockOut.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(AgentErrorCodes.Connection, sqlOut.ErrorCode);
        Assert.Equal((1, 1), (desk.LockStarts, desk.SqlStarts));
    }

    [Fact]
    public async Task Locks_on_production_always_hide_names_and_ask_no_card()
    {
        var rig = new OpenWithRig();
        var profile = OpenWithRig.Prod(level: AiAccessLevel.QueryRows);
        var (form, _) = LockRig(profile, services: rig);

        var output = await Call(form, profile, Locks());

        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.Equal("placeholders", OpenWithRig.Text(output, "names")); // 운영 = 클라우드에 이름을 보내지 않는다
        Assert.DoesNotContain("MES_APP", OpenWithRig.Text(output, "chains_text")!, StringComparison.Ordinal);
        Assert.Empty(rig.Cards); // 서버 뷰를 읽기만 한다

        var local = await Call(form, profile, Locks(refresh: true), localAi: true);
        Assert.Equal("as_is", OpenWithRig.Text(local, "names")); // 로컬 AI 는 이 PC 를 떠나지 않는다
    }

    // ---- sql_monitor ----

    [Fact]
    public async Task Top_sql_opens_the_monitor_and_returns_the_list_with_texts_and_names_at_query_level()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Query);
        var (form, desk) = SqlRig(profile);

        var output = await Call(form, profile, Sql());

        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.Equal("opened", OpenWithRig.Text(output, "window"));
        Assert.Equal("elapsed", OpenWithRig.Text(output, "order_by"));
        var rows = output.Result!["sql"]!.AsArray();
        Assert.Equal(3, rows.Count);
        Assert.Equal("slow1", rows[0]!["sql_id"]!.GetValue<string>());
        Assert.Equal(12.5, rows[0]!["elapsed_s"]!.GetValue<double>());
        Assert.Equal(2.5, rows[0]!["elapsed_per_exec_s"]!.GetValue<double>());
        Assert.Equal("SELECT * FROM EMP WHERE ENAME = 'KING'", rows[0]!["text"]!.GetValue<string>());
        Assert.Equal("BATCH_APP", rows[0]!["module"]!.GetValue<string>());
        Assert.Null(rows[2]!["elapsed_per_exec_s"]); // 실행 0회
        Assert.Contains("Only the user can kill", OpenWithRig.Text(output, "next"), StringComparison.Ordinal);
        Assert.Single(desk.SqlMonitors);
    }

    [Fact]
    public async Task Top_sql_at_plan_level_hides_modules_and_at_metadata_level_sends_numbers_only()
    {
        var plan = OpenWithRig.Dev(level: AiAccessLevel.Plan);
        var (planForm, _) = SqlRig(plan);
        var planned = (await Call(planForm, plan, Sql())).Result!["sql"]!.AsArray();
        Assert.Equal("SELECT * FROM EMP WHERE ENAME = 'KING'", planned[0]!["text"]!.GetValue<string>()); // 개발·가림 꺼짐 = 글 그대로
        Assert.Equal("MODULE1", planned[0]!["module"]!.GetValue<string>()); // 이름은 값 수준 「조회」 부터


        var profile = OpenWithRig.Dev(level: AiAccessLevel.Metadata);
        var (form, _) = SqlRig(profile);

        var output = await Call(form, profile, Sql());

        var rows = output.Result!["sql"]!.AsArray();
        Assert.All(rows, r => Assert.Null(r!["text"]));
        Assert.Equal("MODULE1", rows[0]!["module"]!.GetValue<string>()); // 값 수준 「조회」 미만 = 자리표시
        Assert.Contains("Metadata", OpenWithRig.Text(output, "next"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Top_sql_reuses_the_open_window_reads_again_for_a_new_order_and_cuts_at_top()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Plan);
        var (form, desk) = SqlRig(profile);
        var (vm, monitor) = await desk.OpenSqlAsync(profile);

        var first = await Call(form, profile, Sql(top: 1));
        Assert.Equal("already_open", OpenWithRig.Text(first, "window"));
        Assert.Single(first.Result!["sql"]!.AsArray());
        Assert.Equal(3, first.Result!["listed"]!.GetValue<int>());
        Assert.Equal(1, monitor.SearchCalls);

        var byCpu = await Call(form, profile, Sql(order: "cpu"));
        Assert.Equal("refreshed", OpenWithRig.Text(byCpu, "window"));
        Assert.Equal("cpu", OpenWithRig.Text(byCpu, "order_by"));
        Assert.Equal(TopSqlOrder.CpuTime, monitor.LastCriteria!.OrderBy);
        Assert.Equal(TopSqlOrder.CpuTime, vm.OrderBy);
        Assert.Equal(2, monitor.SearchCalls);

        var all = await Call(form, profile, Sql(top: 50));
        Assert.Equal(3, all.Result!["returned"]!.GetValue<int>()); // 상한 안에서 있는 만큼
        Assert.Equal(AgentErrorCodes.InvalidArguments, (await Call(form, profile, Sql(top: 51))).ErrorCode);
        Assert.Equal(0, desk.SqlStarts);
    }

    [Fact]
    public async Task Top_sql_refuses_a_bad_order_low_level_another_connection_and_a_failed_read()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Plan);
        var (form, desk) = SqlRig(profile);
        var bad = await Call(form, profile, Sql(order: "fastest"));
        Assert.Equal(AgentErrorCodes.InvalidArguments, bad.ErrorCode);
        Assert.Equal(0, desk.SqlStarts);

        var off = OpenWithRig.Dev(level: AiAccessLevel.Off);
        var (offForm, offDesk) = SqlRig(off);
        Assert.Equal(AgentErrorCodes.Level, (await Call(offForm, off, Sql())).ErrorCode);
        Assert.Equal(0, offDesk.SqlStarts);

        var (otherForm, otherDesk) = SqlRig(profile);
        await otherDesk.OpenSqlAsync(OpenWithRig.Dev("other", AiAccessLevel.Plan));
        Assert.Equal(AgentErrorCodes.Connection, (await Call(otherForm, profile, Sql())).ErrorCode);

        var (failForm, failDesk) = SqlRig(profile, fail: new InvalidOperationException("ORA-00942: table or view does not exist"));
        var failed = await Call(failForm, profile, Sql());
        Assert.Equal(AgentErrorCodes.ToolFailed, failed.ErrorCode); // 「읽지 못함」 을 「느린 SQL 없음」 으로 돌려주지 않는다
        Assert.Equal(1, failDesk.SqlStarts);

        var (openFailForm, openFailDesk) = SqlRig(profile);
        var (vm, monitor) = await openFailDesk.OpenSqlAsync(profile);
        monitor.Fail = new InvalidOperationException("ORA-03113");
        var refreshFailed = await Call(openFailForm, profile, Sql(refresh: true));
        Assert.Equal(AgentErrorCodes.ToolFailed, refreshFailed.ErrorCode); // 옛 목록을 새것처럼 돌려주지 않는다
        Assert.Equal(3, vm.Results.Count);
    }

    [Fact]
    public async Task Top_sql_on_production_masks_literals_hides_modules_and_drops_texts_it_cannot_mask()
    {
        var profile = OpenWithRig.Prod(level: AiAccessLevel.QueryRows);
        var (form, _) = SqlRig(profile);
        var vault = new LiteralVault();

        var masked = await Call(form, profile, Sql(), vault: vault);
        var rows = masked.Result!["sql"]!.AsArray();
        var text = rows[0]!["text"]!.GetValue<string>();
        Assert.DoesNotContain("KING", text, StringComparison.Ordinal);
        Assert.Contains(":v", text, StringComparison.Ordinal);
        Assert.Equal("MODULE1", rows[0]!["module"]!.GetValue<string>());

        var (noVaultForm, _) = SqlRig(profile);
        var dropped = await Call(noVaultForm, profile, Sql());
        Assert.All(dropped.Result!["sql"]!.AsArray(), r => Assert.Null(r!["text"]));
        Assert.Contains("could not be hidden", OpenWithRig.Text(dropped, "next"), StringComparison.Ordinal);
    }

    // ---- 바탕 ----

    private static JsonObject Locks(bool refresh = false)
    {
        var args = new JsonObject { ["form"] = "lock_monitor" };
        if (refresh)
        {
            args["refresh"] = true;
        }

        return args;
    }

    private static JsonObject Sql(string? order = null, int? top = null, bool refresh = false)
    {
        var args = new JsonObject { ["form"] = "sql_monitor" };
        if (order is not null)
        {
            args["order_by"] = order;
        }

        if (top is not null)
        {
            args["top"] = top;
        }

        if (refresh)
        {
            args["refresh"] = true;
        }

        return args;
    }

    private static Task<AgentToolOutput> Call(IOpenWithForm form, ConnectionProfile profile, JsonObject args, LiteralVault? vault = null, bool localAi = false) =>
        OpenWithRig.CallAsync(form, OpenWithRig.Session(profile, vault, localAi: localAi), args);

    private static (OpenLockMonitorForm Form, FakeDesk Desk) LockRig(
        ConnectionProfile profile, ServerCapabilities? caps = null, Action<FakeLockMonitor>? configure = null, IServiceProvider? services = null)
    {
        var desk = new FakeDesk { Profile = profile, Caps = caps, Configure = configure };
        return (new OpenLockMonitorForm(services ?? new OpenWithRig()) { Desk = desk }, desk);
    }

    private static (OpenSqlMonitorForm Form, FakeDesk Desk) SqlRig(ConnectionProfile profile, Exception? fail = null)
    {
        var desk = new FakeDesk { Profile = profile, SqlFail = fail };
        return (new OpenSqlMonitorForm(new OpenWithRig()) { Desk = desk, Masker = new SqlLiteralMasker() }, desk);
    }

    /// <summary>모니터 창을 시험용 모니터로 만든다(명령 대신).</summary>
    private sealed class FakeDesk : IMonitorDesk
    {
        public required ConnectionProfile Profile { get; init; }

        /// <summary>메뉴 명령이 여는 접속(앞에 보이는 접속). 없으면 대화의 접속.</summary>
        public ConnectionProfile? FrontProfile { get; init; }

        public ServerCapabilities? Caps { get; init; }

        public Action<FakeLockMonitor>? Configure { get; init; }

        public Exception? SqlFail { get; init; }

        public bool CannotOpen { get; set; }

        public List<LockHarness> Harnesses { get; } = [];

        public List<LockMonitorViewModel> Locks { get; } = [];

        public List<SqlMonitorViewModel> SqlMonitors { get; } = [];

        public int LockStarts { get; private set; }

        public int SqlStarts { get; private set; }

        public IReadOnlyList<LockMonitorViewModel> OpenLocks() => Locks;

        public async Task<LockMonitorViewModel?> StartLocksAsync(CancellationToken ct)
        {
            LockStarts++;
            return CannotOpen ? null : (await OpenLockAsync(FrontProfile ?? Profile, Configure)).Vm;
        }

        public Task RefreshLocksAsync(LockMonitorViewModel vm, CancellationToken ct) => vm.RefreshAsync(ct);

        public IReadOnlyList<SqlMonitorViewModel> OpenSql() => SqlMonitors;

        public async Task<SqlMonitorViewModel?> StartSqlAsync(CancellationToken ct)
        {
            SqlStarts++;
            var (vm, _) = await OpenSqlAsync(FrontProfile ?? Profile, SqlFail);
            return vm;
        }

        public Task SearchSqlAsync(SqlMonitorViewModel vm, CancellationToken ct) => vm.SearchAsync(ct);

        /// <summary>그 접속으로 락 모니터를 열고 한 번 읽는다(사람이 먼저 연 창).</summary>
        public async Task<LockHarness> OpenLockAsync(ConnectionProfile profile, Action<FakeLockMonitor>? configure = null)
        {
            var h = new LockHarness(Caps ?? LockHarness.Dba, profile);
            configure?.Invoke(h.Monitor);
            await h.Vm.StartAsync();
            Harnesses.Add(h);
            Locks.Add(h.Vm);
            return h;
        }

        /// <summary>그 접속으로 SQL 모니터를 열고 한 번 읽는다.</summary>
        public async Task<(SqlMonitorViewModel Vm, TopSqlMonitor Monitor)> OpenSqlAsync(ConnectionProfile profile, Exception? fail = null)
        {
            var monitor = new TopSqlMonitor { Fail = fail };
            var session = new FakeLockSession(LockHarness.Server(LockHarness.Dba), profile);
            var vm = new SqlMonitorViewModel(monitor, null, _ => Task.FromResult<ISession?>(session)) { PostToUi = a => a() };
            await vm.StartAsync();
            SqlMonitors.Add(vm);
            return (vm, monitor);
        }
    }

    /// <summary>Top SQL 세 줄을 돌려주는 모니터.</summary>
    private sealed class TopSqlMonitor : IMonitorService
    {
        public int SearchCalls { get; private set; }

        public TopSqlCriteria? LastCriteria { get; private set; }

        public Exception? Fail { get; set; }

        public Task<IReadOnlyList<TopSqlRow>> GetTopSqlAsync(ISession monitor, TopSqlCriteria c, CancellationToken ct)
        {
            SearchCalls++;
            LastCriteria = c;
            if (Fail is { } ex)
            {
                throw ex;
            }

            IReadOnlyList<TopSqlRow> rows =
            [
                new(new CursorRef("slow1", 0, 1), "SELECT * FROM EMP WHERE ENAME = 'KING'") { Executions = 5, ElapsedSeconds = 12.5, CpuSeconds = 10, BufferGets = 90_000, ParsingSchema = "SCOTT", Module = "BATCH_APP" },
                new(new CursorRef("slow2", 1, 1), "SELECT COUNT(*) FROM DEPT") { Executions = 1, ElapsedSeconds = 3.2, BufferGets = 12_000, DiskReads = 5 },
                new(new CursorRef("slow3", 0, 2), "BEGIN NULL; END;") { Executions = 0, ElapsedSeconds = 0.4 },
            ];
            return Task.FromResult(rows);
        }

        public Task<SqlDetail> GetSqlDetailAsync(ISession monitor, CursorRef cursor, CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<SessionRow>> GetSessionsAsync(ISession monitor, SessionFilter f, CancellationToken ct) => throw new NotSupportedException();

        public Task<BlockingTree> GetBlockingTreeAsync(ISession monitor, CancellationToken ct) => throw new NotSupportedException();

        public Task<SessionDetail> GetSessionDetailAsync(ISession monitor, SessionKey target, CancellationToken ct) => throw new NotSupportedException();

        public Task KillAsync(ISession monitor, SessionKey target, bool immediate, CancellationToken ct) => throw new NotSupportedException();

        public Task<string?> SetTraceAsync(ISession monitor, SessionKey target, bool enable, TraceOptions options, CancellationToken ct) => throw new NotSupportedException();
    }
}
