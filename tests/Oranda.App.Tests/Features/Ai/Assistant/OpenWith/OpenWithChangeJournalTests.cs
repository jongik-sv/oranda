using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.App.Features.ChangeJournal;
using Oranda.App.Features.Rollback;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Connection;
using Oranda.Core.Journal;
using Oranda.Core.Metadata;
using Oranda.Core.Rollback;
using Oranda.Language.Ai.Literals;
using Oranda.Testing.Rollback;

namespace Oranda.App.Tests.Features.Ai.Assistant.OpenWith;

/// <summary>
/// 기능 11 「어제 뭐 바꿨지 / 롤백해줘」: <c>open_with</c> form change_journal(ai-chat-1221 레인 B 2차).
/// 기간 요약은 이 대화 접속의 변경만, 원복은 그 묶음의 원복 스크립트 탭을 열 뿐 실행하지 않는다.
/// </summary>
public class OpenWithChangeJournalTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 10, 0, 0, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 21)));
    private static readonly DbObjectRef Emp = new("SCOTT", "EMP", "TABLE");

    [Fact]
    public async Task Summary_lists_this_connections_ddl_and_dml_of_the_period_with_texts_at_query_rows()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.QueryRows);
        var other = OpenWithRig.Dev("other");
        var desk = new FakeDesk
        {
            Entries = [Ddl(profile, Now.AddHours(-3)), Ddl(other, Now.AddHours(-2)), Ddl(profile, Now.AddDays(-3))],
            Groups = [Group(1, profile, Now.AddHours(-1)), Group(2, other, Now.AddHours(-1)), Group(3, profile, Now.AddDays(-2))],
        };

        var output = await Call(Form(desk), profile, Journal());

        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.Equal(1, output.Result!["ddl_changes"]!.GetValue<int>());
        Assert.Equal(1, output.Result!["dml_groups"]!.GetValue<int>());
        Assert.False(output.Result!["truncated"]!.GetValue<bool>());
        var changes = output.Result!["changes"]!.AsArray();
        Assert.Equal(2, changes.Count);
        Assert.Equal("DDL", changes[0]!["kind"]!.GetValue<string>()); // 시간 차례
        Assert.Equal("ALTER TABLE EMP ADD BONUS NUMBER", changes[0]!["text"]!.GetValue<string>());
        var group = changes[1]!;
        Assert.Equal(1, group["group_id"]!.GetValue<long>());
        Assert.True(group["can_rollback"]!.GetValue<bool>());
        Assert.Equal("committed", group["outcome"]!.GetValue<string>());
        Assert.Equal("UPDATE SCOTT.EMP SET SAL = 5000 WHERE EMPNO = 7839", group["statements"]![0]!["text"]!.GetValue<string>());
        Assert.Contains("group_id", OpenWithRig.Text(output, "next"), StringComparison.Ordinal);
        Assert.Empty(desk.Opened);
    }

    /// <summary>
    /// 문장 글은 행 값이 아니라 실행한 SQL 이므로 허용 수준 Metadata 면 보낸다(get_history 와 같은 규칙, 사용자 결정 2026-12-22). 가리지 않는 대화는 원문이다.
    /// </summary>
    [Fact]
    public async Task Summary_at_metadata_sends_the_statement_texts_too()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Metadata);
        var desk = new FakeDesk { Entries = [Ddl(profile, Now.AddHours(-3))], Groups = [Group(1, profile, Now.AddHours(-1))] };

        var output = await Call(Form(desk), profile, Journal());

        var changes = output.Result!["changes"]!.AsArray();
        Assert.Equal("ALTER TABLE EMP ADD BONUS NUMBER", changes[0]!["text"]!.GetValue<string>());
        Assert.Equal("UPDATE SCOTT.EMP SET SAL = 5000 WHERE EMPNO = 7839", changes[1]!["statements"]![0]!["text"]!.GetValue<string>());
        Assert.Equal("SCOTT.EMP", changes[1]!["statements"]![0]!["table"]!.GetValue<string>());
        Assert.DoesNotContain("not included", OpenWithRig.Text(output, "next"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_date_alone_means_the_whole_day_and_a_full_page_that_misses_the_start_is_marked_truncated()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.QueryRows);
        var yesterday = Now.AddDays(-1);
        var desk = new FakeDesk
        {
            Entries = [Ddl(profile, new DateTimeOffset(yesterday.Date.AddMinutes(1), yesterday.Offset)), Ddl(profile, new DateTimeOffset(yesterday.Date.AddHours(23).AddMinutes(59), yesterday.Offset)), Ddl(profile, Now.AddHours(-1))],
        };
        var day = yesterday.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        var output = await Call(Form(desk), profile, Journal(day, day));

        Assert.Equal(2, output.Result!["ddl_changes"]!.GetValue<int>()); // 그날 0시 1분과 23시 59분, 오늘 것은 빼고
        Assert.False(output.Result!["truncated"]!.GetValue<bool>());

        var full = new FakeDesk { Groups = [.. Enumerable.Range(1, OpenChangeJournalForm.ReadLimit).Select(i => Group(i, profile, Now.AddMinutes(-i)))] };
        var cut = await Call(Form(full), profile, Journal(from: "2026-12-01"));
        Assert.True(cut.Result!["truncated"]!.GetValue<bool>()); // 1000개가 하루도 안 되어 12월 1일까지 닿지 못했다
        Assert.Equal(OpenChangeJournalForm.MaxChanges, cut.Result!["returned"]!.GetValue<int>());
        Assert.Contains("newest changes", OpenWithRig.Text(cut, "next"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Summary_refuses_below_metadata_bad_dates_a_reversed_period_and_a_failed_read()
    {
        var off = OpenWithRig.Dev(level: AiAccessLevel.Off);
        Assert.Equal(AgentErrorCodes.Level, (await Call(Form(new FakeDesk()), off, Journal())).ErrorCode);

        var profile = OpenWithRig.Dev(level: AiAccessLevel.Metadata);
        Assert.Equal(AgentErrorCodes.InvalidArguments, (await Call(Form(new FakeDesk()), profile, Journal("yesterday"))).ErrorCode);
        Assert.Equal(AgentErrorCodes.InvalidArguments, (await Call(Form(new FakeDesk()), profile, Journal("2026-12-21", "2026-12-20"))).ErrorCode);

        var broken = new FakeDesk { Errors = ["database is locked"] };
        var failed = await Call(Form(broken), profile, Journal());
        Assert.Equal(AgentErrorCodes.ToolFailed, failed.ErrorCode);
        Assert.Contains("database is locked", failed.ErrorMessage, StringComparison.Ordinal);

        var empty = await Call(Form(new FakeDesk()), profile, Journal());
        Assert.Equal("done", OpenWithRig.Text(empty, "status")); // 읽었는데 없으면 빈 목록(실패가 아니다)
        Assert.Empty(empty.Result!["changes"]!.AsArray());
    }

    /// <summary>
    /// 사용자 결정 2026-12-22 「SQL 은 빼지 말자」(get_history 와 같은 규칙 AssistantRunPolicy.SendsRunSqlText): 운영 접속도 문장 글을 보내되 이 실행의 사전으로 리터럴을 가린다.
    /// 운영 + 클라우드는 수준이 Query 로 줄어도 글은 간다(행 값이 아니라 가린 문장). 사전이 없어 가리지 못하면 빼고, 로컬 AI 는 가리지 않는다.
    /// </summary>
    [Fact]
    public async Task On_production_statement_texts_are_sent_with_masked_literals_and_left_out_when_they_cannot_be_masked()
    {
        var profile = OpenWithRig.Prod(level: AiAccessLevel.QueryRows);
        var desk = new FakeDesk { Entries = [Ddl(profile, Now.AddHours(-3))], Groups = [Group(1, profile, Now.AddHours(-1))] };
        var vault = new LiteralVault();

        var masked = await Call(Form(desk), profile, Journal(), vault);

        var changes = masked.Result!["changes"]!.AsArray();
        Assert.Equal("ALTER TABLE EMP ADD BONUS NUMBER", changes[0]!["text"]!.GetValue<string>()); // 가릴 값이 없는 DDL
        var update = changes[1]!["statements"]![0]!["text"]!.GetValue<string>();
        Assert.StartsWith("UPDATE SCOTT.EMP SET SAL = :v", update, StringComparison.Ordinal);
        Assert.DoesNotContain("5000", masked.Result!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("7839", masked.Result!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("UPDATE SCOTT.EMP SET SAL = 5000 WHERE EMPNO = 7839", vault.RestoreForDisplay(update)); // 같은 대화 사전이라 되돌아온다
        Assert.DoesNotContain("not included", OpenWithRig.Text(masked, "next"), StringComparison.Ordinal);

        var noVault = await Call(Form(desk), profile, Journal());
        Assert.Null(noVault.Result!["changes"]!.AsArray()[0]!["text"]);
        Assert.Null(noVault.Result!["changes"]!.AsArray()[1]!["statements"]![0]!["text"]);
        Assert.DoesNotContain("7839", noVault.Result!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("masking is not available", OpenWithRig.Text(noVault, "next"), StringComparison.Ordinal);

        var local = await OpenWithRig.CallAsync(Form(desk), OpenWithRig.Session(profile, localAi: true), Journal());
        Assert.Equal("UPDATE SCOTT.EMP SET SAL = 5000 WHERE EMPNO = 7839", local.Result!["changes"]!.AsArray()[1]!["statements"]![0]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task Group_id_opens_the_rollback_script_of_this_connections_group_and_runs_nothing()
    {
        var rig = new OpenWithRig();
        var profile = OpenWithRig.Prod(level: AiAccessLevel.Metadata);
        var desk = new FakeDesk { Groups = [Group(7, profile, Now.AddHours(-1))] };

        var output = await Call(Form(desk, rig), profile, Rollback(7));

        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.Equal([7L], desk.Opened);
        Assert.True(output.Result!["listed"]!.GetValue<bool>());
        Assert.Contains("Nothing was run", OpenWithRig.Text(output, "next"), StringComparison.Ordinal);
        Assert.Empty(rig.Cards); // 여는 일만: 실행은 그 탭에서 사람이
    }

    [Fact]
    public async Task Group_id_refuses_unknown_other_connection_scriptless_groups_mixed_arguments_and_a_failed_open()
    {
        var profile = OpenWithRig.Dev(level: AiAccessLevel.Metadata);
        var other = OpenWithRig.Dev("other");
        var desk = new FakeDesk
        {
            Groups =
            [
                Group(1, other, Now.AddHours(-1)),
                Group(2, profile, Now.AddHours(-1)) with { State = RollbackScriptState.NotCreated, HasScriptFile = false, Reason = NotCreatedReason.NotProduction },
                Group(3, profile, Now.AddHours(-1)),
            ],
        };
        var form = Form(desk);

        Assert.Equal(AgentErrorCodes.InvalidArguments, (await Call(form, profile, Rollback(99))).ErrorCode);
        var elsewhere = await Call(form, profile, Rollback(1));
        Assert.Equal(AgentErrorCodes.Connection, elsewhere.ErrorCode);
        Assert.Contains("\"other\"", elsewhere.ErrorMessage, StringComparison.Ordinal);
        var scriptless = await Call(form, profile, Rollback(2));
        Assert.Equal(AgentErrorCodes.ToolFailed, scriptless.ErrorCode);
        Assert.Contains("not made", scriptless.ErrorMessage, StringComparison.Ordinal);
        var mixed = new JsonObject { ["form"] = "change_journal", ["group_id"] = 3, ["from"] = "2026-12-20" };
        Assert.Equal(AgentErrorCodes.InvalidArguments, (await Call(form, profile, mixed)).ErrorCode);
        Assert.Empty(desk.Opened);

        desk.OpenFails = true;
        var failed = await Call(form, profile, Rollback(3));
        Assert.Equal(AgentErrorCodes.ToolFailed, failed.ErrorCode);
        Assert.Contains("did not open", failed.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_journal_selects_the_group_fills_the_preview_and_only_opens_the_script()
    {
        var store = new InMemoryRollbackStore();
        var profile = OpenWithRig.Dev();
        var id = await store.SaveAsync(Group(0, profile, Now.AddHours(-1)), new RollbackScriptDocument(RollbackScriptDocument.CurrentSchemaVersion, 0, []), default);
        var vm = ChangeJournalViewModel.ForTests(null, store);
        var runs = new List<(string Id, object Arg)>();
        vm.CommandRunner = (command, arg) =>
        {
            runs.Add((command, arg));
            return Task.FromResult(true);
        };
        IJournalRow? revealed = null;
        vm.RevealRequested += (_, row) => revealed = row;

        var (listed, opened, error) = await vm.OpenRollbackForAsync(id);

        Assert.True(listed);
        Assert.True(opened);
        Assert.Null(error);
        Assert.Equal(id, vm.SelectedGroup!.Id);
        Assert.Same(vm.SelectedGroup, revealed);
        Assert.Contains("#" + id, vm.DetailTitle, StringComparison.Ordinal);
        var run = Assert.Single(runs);
        Assert.Equal(RollbackCommandIds.OpenScript, run.Id); // 원복 실행(runScript)은 부르지 않는다
        Assert.Equal(new RollbackScriptArgs(id), run.Arg);

        runs.Clear();
        var missing = await vm.OpenRollbackForAsync(id + 100);
        Assert.False(missing.Listed); // 목록에 없으면 스크립트 탭만(그 묶음을 명령 처리기가 찾는다)
        Assert.Equal(RollbackCommandIds.OpenScript, Assert.Single(runs).Id);
    }

    [Fact]
    public async Task The_journal_view_selects_the_row_the_chat_opened()
    {
        var store = new InMemoryRollbackStore();
        var profile = OpenWithRig.Dev();
        var first = await store.SaveAsync(Group(0, profile, Now.AddHours(-2)), new RollbackScriptDocument(RollbackScriptDocument.CurrentSchemaVersion, 0, []), default);
        var id = await store.SaveAsync(Group(0, profile, Now.AddHours(-1)), new RollbackScriptDocument(RollbackScriptDocument.CurrentSchemaVersion, 0, []), default);
        var vm = ChangeJournalViewModel.ForTests(null, store);
        vm.CommandRunner = (_, _) => Task.FromResult(true);

        await HeadlessHost.Run(async () =>
        {
            var view = new ChangeJournalView { DataContext = vm };
            var window = new Window { Content = view, Width = 800, Height = 640 };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                var list = view.FindControl<ListBox>("List")!;
                Assert.Null(list.SelectedItem);

                var (listed, _, _) = await vm.OpenRollbackForAsync(id);
                Dispatcher.UIThread.RunJobs();

                Assert.True(listed);
                Assert.Equal(id, Assert.IsType<RollbackGroupItem>(list.SelectedItem).Id);
                Assert.NotEqual(first, id);
            }
            finally
            {
                window.Close();
            }
        });
    }

    // ---- 바탕 ----

    private static JsonObject Journal(string? from = null, string? to = null)
    {
        var args = new JsonObject { ["form"] = "change_journal" };
        if (from is not null)
        {
            args["from"] = from;
        }

        if (to is not null)
        {
            args["to"] = to;
        }

        return args;
    }

    private static JsonObject Rollback(long id) => new() { ["form"] = "change_journal", ["group_id"] = id };

    private static OpenChangeJournalForm Form(FakeDesk desk, IServiceProvider? services = null) =>
        new(services ?? new OpenWithRig()) { Desk = desk, Now = () => Now, Masker = new SqlLiteralMasker() };

    private static Task<AgentToolOutput> Call(OpenChangeJournalForm form, ConnectionProfile profile, JsonObject args, LiteralVault? vault = null) =>
        OpenWithRig.CallAsync(form, OpenWithRig.Session(profile, vault), args);

    private static JournalEntry Ddl(ConnectionProfile profile, DateTimeOffset at) => new()
    {
        CapturedAt = at,
        ProfileId = profile.Id,
        ProfileName = profile.Name,
        DbKey = profile.Name,
        Owner = "SCOTT",
        Name = "EMP",
        ObjectType = "TABLE",
        Cause = JournalCause.Ddl,
        StatementSummary = "ALTER TABLE EMP ADD BONUS NUMBER",
        PreviousDdl = "CREATE TABLE EMP (EMPNO NUMBER)",
    };

    private static RollbackGroup Group(long id, ConnectionProfile profile, DateTimeOffset ended) => new()
    {
        Id = id,
        ProfileId = profile.Id,
        ProfileName = profile.Name,
        DbKey = profile.Name,
        Environment = profile.Environment,
        StartedAt = ended.AddMinutes(-1),
        EndedAt = ended,
        EndKind = TransactionEndKind.Commit,
        State = RollbackScriptState.Confirmed,
        StepCount = 1,
        RowsTotal = 1,
        HasScriptFile = true,
        Tables = [Emp],
        Statements =
        [
            new(1, ended.AddSeconds(-30), DmlVerb.Update, Emp, "UPDATE SCOTT.EMP SET SAL = 5000 WHERE EMPNO = 7839", 1, null, RollbackScriptState.Confirmed, null, 1, false),
        ],
    };

    private sealed class FakeDesk : IJournalDesk
    {
        public IReadOnlyList<JournalEntry> Entries { get; init; } = [];

        public IReadOnlyList<RollbackGroup> Groups { get; init; } = [];

        public IReadOnlyList<string> Errors { get; init; } = [];

        public bool OpenFails { get; set; }

        public List<long> Opened { get; } = [];

        public Task<JournalRead> ReadAsync(int limit, CancellationToken ct) =>
            Task.FromResult(new JournalRead(Errors.Count > 0 ? [] : Entries.Take(limit).ToList(), Errors.Count > 0 ? [] : Groups.Take(limit).ToList(), Errors));

        public Task<RollbackGroup?> GroupAsync(long id, CancellationToken ct) => Task.FromResult(Groups.FirstOrDefault(g => g.Id == id));

        public Task<JournalOpened> OpenRollbackAsync(long groupId, CancellationToken ct)
        {
            if (OpenFails)
            {
                return Task.FromResult(new JournalOpened(false, false, "the key is missing"));
            }

            Opened.Add(groupId);
            return Task.FromResult(new JournalOpened(true, true, null));
        }
    }
}
