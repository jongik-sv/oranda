using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.App.Features.TableSpec;
using Oranda.App.Tests.Features.Ai.Assistant.OpenWith;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer;

namespace Oranda.App.Tests.Integration;

/// <summary>
/// ai-chat-1221 레인 B 실제 서버: 정의서 「컬럼 주석 목록」(기능 3)과 DDL 비교(기능 7)를 사전으로 읽는다.
/// 시험 표는 시험 사용자(<see cref="ItDb"/>, 끝나면 사용자째 지운다) 스키마에 만든다. ORANDA_IT_ADMIN_PASSWORD 가 없으면 아무것도 하지 않는다(맥에서는 돌리지 않는다, win144 몫).
/// </summary>
[Trait("Category", "Integration")]
[Collection("GridEditStatics")]
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed class AssistantOpenWithIntegrationTests(ItDb db) : IClassFixture<ItDb>
{
    [ItDbFact]
    public Task Column_comment_list_reads_the_live_dictionary_leaves_out_audit_columns_and_merges() => Ui.Run(async () =>
    {
        if (!db.Enabled)
        {
            return;
        }

        var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var a = $"TB_{suffix}_A";
        var b = $"TB_{suffix}_B";
        var other = $"TBX{suffix}"; // TB_ 로 시작하지 않는다(_ 는 글자 그대로)
        db.Exec($"create table {a} (proc_cd varchar2(10), lot_no varchar2(20), creation_date date)");
        db.Exec($"create table {b} (proc_cd varchar2(10), archive_yn char(1))");
        db.Exec($"create table {other} (proc_cd varchar2(10))");
        db.Exec($"comment on column {a}.proc_cd is '공정코드'");
        db.Exec($"comment on column {a}.lot_no is '로트번호'");
        db.Exec($"comment on column {a}.creation_date is '생성일'");
        db.Exec($"comment on column {b}.proc_cd is '공정코드'");
        db.Exec($"comment on column {other}.proc_cd is '옛 공정'");
        var path = Path.Combine(Path.GetTempPath(), $"oranda-it-colspec-{suffix}.xlsx");
        try
        {
            using var rig = new FlowRig(db);
            await rig.ConnectAsync();
            var vm = new TableSpecViewModel(rig.Container);
            vm.Attach(rig.Session);
            vm.Owner = db.User;
            vm.NameText = $"TB_{suffix}_*";
            vm.Layout = TableSpecViewModel.Layouts.Single(l => l.Layout == TableSpecLayout.Columns);
            vm.ExcludeText = "CREATION_*, LAST_UPDATE_*, DATA_END_*, ARCHIVE*";
            vm.MergeSame = true;

            var rows = await vm.BuildColumnRowsAsync();

            Assert.Equal(["LOT_NO", "PROC_CD"], rows.Select(r => r.Column));
            Assert.Equal([a, b], rows.Single(r => r.Column == "PROC_CD").Tables);
            Assert.Equal("공정코드", rows.Single(r => r.Column == "PROC_CD").Comment);

            vm.AddCommentFixes(new Dictionary<string, string> { ["공정코드"] = "공정 코드" });
            Assert.True(await vm.GenerateAsync(path)); // 경로는 사람이 저장 대화상자에서 고른 것(시험은 임시 파일)
            Assert.True(new FileInfo(path).Length > 0);
        }
        finally
        {
            File.Delete(path);
            db.Exec($"drop table {a} purge");
            db.Exec($"drop table {b} purge");
            db.Exec($"drop table {other} purge");
        }
    });

    [ItDbFact]
    public Task Ddl_compare_reads_two_live_tables_and_reports_the_structural_differences() => Ui.Run(async () =>
    {
        if (!db.Enabled)
        {
            return;
        }

        var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var left = $"DCL_{suffix}";
        var right = $"DCR_{suffix}";
        db.Exec($"create table {left} (empno number(4) primary key, ename varchar2(10) default 'X', deptno number(2))");
        db.Exec($"create table {right} (empno number(4) primary key, ename varchar2(20) default 'X', deptno number(2), comm number(7,2))");
        db.Exec($"create index {left}_IX on {left} (ename)");
        try
        {
            using var rig = new FlowRig(db);
            await rig.ConnectAsync();
            var desk = new LiveDesk(rig);
            var form = new OpenDdlCompareForm(new OpenWithRig()) { Desk = desk };
            var session = OpenWithRig.Session(rig.Session.Profile, new LiteralVault());

            var output = await OpenWithRig.CallAsync(form, session,
                new JsonObject { ["form"] = "ddl_compare", ["object"] = left, ["other_object"] = right });

            Assert.False(output.IsError, output.ErrorMessage);
            var structure = output.Result!["structure"]!.AsObject();
            Assert.Equal(["COMM NUMBER(7,2)"], structure["columns"]!["only_right"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.Contains("VARCHAR2(20", structure["columns"]!["changed"]![0]!["right"]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Null(structure["constraints"]); // 두 PK 의 시스템 이름(SYS_C…)은 달라도 같은 키
            Assert.NotNull(structure["indexes"]);
            Assert.NotEmpty(Assert.Single(desk.Shown).Lines);
        }
        finally
        {
            db.Exec($"drop table {left} purge");
            db.Exec($"drop table {right} purge");
        }
    });

    /// <summary>시험 접속 하나로 두 쪽을 읽는 길. 창은 띄우지 않고 기록만 한다.</summary>
    private sealed class LiveDesk(FlowRig rig) : IDdlCompareDesk
    {
        public List<DdlCompareOutcome> Shown { get; } = [];

        public IMetadataProvider? Metadata => rig.Container.GetService<IMetadataProvider>();

        public ISqlLiteralMasker? Masker => rig.Container.GetService<ISqlLiteralMasker>();

        public Task<IReadOnlyList<ConnectionProfile>> ProfilesAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ConnectionProfile>>([rig.Session.Profile]);

        public ISession? OpenSessionOf(Guid profileId) => rig.Session.Profile.Id == profileId ? rig.Session : null;

        public Task<ISession?> ConnectAsync(ConnectionProfile profile, CancellationToken ct) => Task.FromResult<ISession?>(null);

        public Task CloseAsync(ISession session) => Task.CompletedTask;

        public void Show(DdlCompareOutcome outcome) => Shown.Add(outcome);
    }
}
