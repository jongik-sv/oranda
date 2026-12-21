using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Language.Ai.Literals;
using Avalonia.VisualTree;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Assistant.OpenWith;

/// <summary>기능 7 「개발이랑 운영 EMP DDL 비교해줘」: <c>open_with</c> form ddl_compare(ai-chat-1221 레인 B).</summary>
public class OpenWithDdlCompareTests
{
    private static readonly ConnectionProfile DevProfile = OpenWithRig.Dev();
    private static readonly ConnectionProfile ProdProfile = OpenWithRig.Prod();

    [Fact]
    public async Task An_open_production_connection_is_compared_at_once_and_the_ai_gets_the_structure_without_defaults()
    {
        var (form, desk, _, _) = Rig();

        var output = await Call(form, Session(DevProfile), Emp());

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        var shown = Assert.Single(desk.Shown);
        Assert.Equal("dev", shown.Left.Connection);
        Assert.Equal("prod", shown.Right.Connection);
        Assert.Equal(new DbObjectRef("SCOTT", "EMP", "TABLE"), shown.Left.Object);

        var structure = output.Result!["structure"]!.AsObject();
        Assert.False(structure["same"]!.GetValue<bool>());
        Assert.Equal(["COMM NUMBER(7,2)"], structure["columns"]!["only_right"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("ENAME VARCHAR2(20)", structure["columns"]!["changed"]![0]!["right"]!.GetValue<string>());
        Assert.Equal(["(ENAME)"], structure["indexes"]!["only_left"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Null(structure["constraints"]); // 시스템이 지은 PK 이름이 달라도 같은 키

        // 운영이 끼어 기본값·CHECK 는 견주지 않고, 줄 diff 의 리터럴은 가린다.
        Assert.NotNull(structure["not_compared"]);
        Assert.DoesNotContain("SECRET", output.Result!.ToJsonString(), StringComparison.Ordinal);
        Assert.Empty(desk.Connected);
    }

    [Fact]
    public async Task The_same_tables_report_no_differences()
    {
        var (form, desk, meta, _) = Rig();
        meta.Tables[new DbObjectRef("SCOTT", "DEPT", "TABLE")] = Dept();
        var args = new JsonObject { ["form"] = "ddl_compare", ["object"] = "dept", ["other_connection"] = "PROD" };

        var output = await Call(form, Session(DevProfile), args);

        Assert.True(output.Result!["structure"]!["same"]!.GetValue<bool>());
        Assert.True(output.Result!["text_same"]!.GetValue<bool>());
        Assert.Null(output.Result!["diff"]);
        Assert.Single(desk.Shown);
    }

    [Fact]
    public async Task Two_development_connections_send_defaults_and_the_text_diff()
    {
        var other = OpenWithRig.Dev("dev2");
        var (form, desk, _, _) = Rig(other);

        var output = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "ddl_compare", ["object"] = "SCOTT.EMP", ["other_connection"] = "dev2" });

        Assert.Null(output.Result!["structure"]!["not_compared"]);
        Assert.Contains("'SECRET'", OpenWithRig.Text(output, "diff"), StringComparison.Ordinal);
        Assert.Single(desk.Shown);
    }

    [Fact]
    public async Task A_closed_other_connection_asks_with_a_card_and_the_next_call_returns_the_pressed_comparison()
    {
        var (form, desk, _, rig) = Rig();
        desk.Open.Remove(ProdProfile.Id);
        var session = Session(DevProfile);

        var asked = await Call(form, session, Emp());

        Assert.Equal("needs_user", OpenWithRig.Text(asked, "status"));
        Assert.Empty(desk.Shown);
        Assert.Empty(desk.Connected); // 묻기 전에는 연결하지 않는다

        await rig.Card().RunCommand.ExecuteAsync(null);

        Assert.Equal([ProdProfile.Id], desk.Connected);
        Assert.Single(desk.Closed); // 연 연결은 닫는다
        Assert.Single(desk.Shown);

        var again = await Call(form, session, Emp());
        Assert.Equal("done", OpenWithRig.Text(again, "status"));
        Assert.Contains("card", OpenWithRig.Text(again, "window"), StringComparison.Ordinal);
        Assert.Single(desk.Shown); // DB 를 다시 읽지 않는다
    }

    [Fact]
    public async Task A_refused_password_leaves_the_card_usable_and_no_chat_means_no_card()
    {
        var (form, desk, _, rig) = Rig();
        desk.Open.Remove(ProdProfile.Id);
        desk.RefuseConnect = true;

        await Call(form, Session(DevProfile), Emp());
        await rig.Card().RunCommand.ExecuteAsync(null);

        Assert.False(rig.Card().IsFinished);
        Assert.Empty(desk.Shown);

        var (form2, desk2, _, rig2) = Rig();
        desk2.Open.Remove(ProdProfile.Id);
        rig2.CloseChat();
        var refused = await Call(form2, Session(DevProfile), Emp());
        Assert.Equal(AgentErrorCodes.ToolFailed, refused.ErrorCode);
    }

    [Fact]
    public async Task A_level_below_metadata_on_either_side_is_refused_before_anything_opens()
    {
        var lowProd = OpenWithRig.Prod(level: AiAccessLevel.Off);
        var (form, desk, _, _) = Rig(lowProd);

        var output = await Call(form, Session(DevProfile), Emp());

        Assert.Equal(AgentErrorCodes.Level, output.ErrorCode);
        Assert.Contains("\"prod\"", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(desk.Shown);
        Assert.Equal(0, desk.Reads);

        var (form2, desk2, _, _) = Rig();
        var low = await Call(form2, Session(OpenWithRig.Dev(level: AiAccessLevel.Off)), Emp());
        Assert.Equal(AgentErrorCodes.Level, low.ErrorCode);
        Assert.Equal(0, desk2.Reads);
    }

    [Fact]
    public async Task Unknown_or_ambiguous_connections_and_the_same_object_twice_are_refused()
    {
        var (form, _, _, _) = Rig();

        var unknown = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "ddl_compare", ["object"] = "EMP", ["other_connection"] = "nope" });
        Assert.Equal(AgentErrorCodes.Connection, unknown.ErrorCode);
        Assert.Contains("prod", unknown.ErrorMessage, StringComparison.Ordinal);

        var (twice, _, _, _) = Rig(OpenWithRig.Prod(), OpenWithRig.Prod());
        var ambiguous = await Call(twice, Session(DevProfile), Emp());
        Assert.Equal(AgentErrorCodes.Connection, ambiguous.ErrorCode);

        var same = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "ddl_compare", ["object"] = "EMP" });
        Assert.Equal(AgentErrorCodes.InvalidArguments, same.ErrorCode);

        var badType = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "ddl_compare", ["object"] = "EMP", ["object_type"] = "CLUSTER", ["other_connection"] = "prod" });
        Assert.Equal(AgentErrorCodes.InvalidArguments, badType.ErrorCode);
    }

    [Fact]
    public async Task A_missing_object_is_a_failure_and_another_object_on_the_same_connection_works()
    {
        var (form, desk, meta, _) = Rig();
        var missing = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "ddl_compare", ["object"] = "NOPE", ["other_connection"] = "prod" });
        Assert.Equal(AgentErrorCodes.ToolFailed, missing.ErrorCode);
        Assert.Empty(desk.Shown);

        meta.Tables[new DbObjectRef("HR", "EMP", "TABLE")] = meta.Tables[new DbObjectRef("SCOTT", "EMP", "TABLE")];
        var output = await Call(form, Session(DevProfile), new JsonObject { ["form"] = "ddl_compare", ["object"] = "EMP", ["other_object"] = "hr.emp" });
        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.Equal("HR", desk.Shown.Single().Right.Object.Owner);
    }

    [Theory]
    [InlineData("emp", "SCOTT", "EMP")]
    [InlineData("hr.emp", "HR", "EMP")]
    [InlineData("\"Hr\".\"Emp\"", "Hr", "Emp")]
    public void Object_names_take_the_connection_user_and_keep_quoted_case(string text, string owner, string name)
    {
        var target = OpenDdlCompareForm.Ref(text, DevProfile, "TABLE");

        Assert.Equal((owner, name), (target.Owner, target.Name));
    }

    [Fact]
    public void The_text_diff_aligns_owner_names()
    {
        var left = new DdlSide("a", new DbObjectRef("APP", "T", "TABLE"), "CREATE TABLE \"APP\".\"T\" (\"A\" NUMBER);", null);
        var right = new DdlSide("b", new DbObjectRef("APP_PRD", "T", "TABLE"), "CREATE TABLE \"APP_PRD\".\"T\" (\"A\" NUMBER);", null);

        Assert.Empty(DdlCompareDiff.Lines(left, right));
    }

    private static Task<AgentToolOutput> Call(OpenDdlCompareForm form, AgentSession session, JsonObject args) =>
        OpenWithRig.CallAsync(form, session, args);

    private static AgentSession Session(ConnectionProfile profile) => OpenWithRig.Session(profile, new LiteralVault());

    private static JsonObject Emp() => new() { ["form"] = "ddl_compare", ["object"] = "EMP", ["other_connection"] = "prod" };

    private static TableInfo Dept() =>
        new(new DbObjectRef("SCOTT", "DEPT", "TABLE"), [new ColumnInfo("DEPTNO", 1, "NUMBER") { Precision = 2, IsNullable = false }]);

    /// <summary>dev 의 EMP 와 운영의 EMP(이름 길이·열 하나·인덱스·PK 이름이 다름). 기본값에 리터럴 'SECRET'.</summary>
    private static (OpenDdlCompareForm Form, FakeDesk Desk, Meta Meta, OpenWithRig Rig) Rig(params ConnectionProfile[] others)
    {
        var other = others.Length > 0 ? others[0] : ProdProfile;
        var profiles = new List<ConnectionProfile> { DevProfile };
        profiles.AddRange(others.Length > 0 ? others : [ProdProfile]);
        var meta = new Meta();
        var emp = new DbObjectRef("SCOTT", "EMP", "TABLE");
        meta.Tables[emp] = new TableInfo(emp,
        [
            new ColumnInfo("EMPNO", 1, "NUMBER") { Precision = 4, IsNullable = false },
            new ColumnInfo("ENAME", 2, "VARCHAR2") { Length = 10, DefaultValue = "'SECRET'" },
        ])
        {
            Constraints = [new ConstraintInfo("PK_EMP", ConstraintKind.PrimaryKey, ["EMPNO"])],
            Indexes = [new IndexInfo("EMP_ENAME_IX", false, ["ENAME"])],
        };
        meta.OtherTables[emp] = new TableInfo(emp,
        [
            new ColumnInfo("EMPNO", 1, "NUMBER") { Precision = 4, IsNullable = false },
            new ColumnInfo("ENAME", 2, "VARCHAR2") { Length = 20, DefaultValue = "'SECRET'" },
            new ColumnInfo("COMM", 3, "NUMBER") { Precision = 7, Scale = 2 },
        ])
        {
            Constraints = [new ConstraintInfo("SYS_C001234", ConstraintKind.PrimaryKey, ["EMPNO"])],
        };
        var desk = new FakeDesk(meta, profiles);
        desk.Open[DevProfile.Id] = new FakeSession(DevProfile);
        desk.Open[other.Id] = new FakeSession(other);
        var rig = new OpenWithRig();
        return (new OpenDdlCompareForm(rig) { Desk = desk }, desk, meta, rig);
    }

    private sealed class FakeDesk(Meta meta, List<ConnectionProfile> profiles) : IDdlCompareDesk
    {
        public Dictionary<Guid, ISession> Open { get; } = [];

        public List<Guid> Connected { get; } = [];

        public List<ISession> Closed { get; } = [];

        public List<DdlCompareOutcome> Shown { get; } = [];

        public bool RefuseConnect { get; set; }

        public int Reads => meta.Reads;

        public IMetadataProvider? Metadata => meta;

        public ISqlLiteralMasker? Masker { get; } = new SqlLiteralMasker();

        public Task<IReadOnlyList<ConnectionProfile>> ProfilesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<ConnectionProfile>>(profiles);

        public ISession? OpenSessionOf(Guid profileId) => Open.GetValueOrDefault(profileId);

        public Task<ISession?> ConnectAsync(ConnectionProfile profile, CancellationToken ct)
        {
            if (RefuseConnect)
            {
                return Task.FromResult<ISession?>(null);
            }

            Connected.Add(profile.Id);
            return Task.FromResult<ISession?>(new FakeSession(profile));
        }

        public Task CloseAsync(ISession session)
        {
            Closed.Add(session);
            return Task.CompletedTask;
        }

        public void Show(DdlCompareOutcome outcome) => Shown.Add(outcome);
    }

    /// <summary>운영(dev 가 아닌) 세션이면 <see cref="OtherTables"/> 를 답한다. DDL 은 표에서 만든다.</summary>
    private sealed class Meta : IMetadataProvider
    {
        private readonly FakeMetadataProvider _inner = new();

        public Dictionary<DbObjectRef, TableInfo> Tables { get; } = [];

        public Dictionary<DbObjectRef, TableInfo> OtherTables { get; } = [];

        public int Reads { get; private set; }

        /// <summary>dev 접속은 <see cref="Tables"/>, 다른 접속은 <see cref="Tables"/> 위에 <see cref="OtherTables"/> 를 덮은 것.</summary>
        private Dictionary<DbObjectRef, TableInfo> Of(ISession s)
        {
            if (s.Profile.Id == DevProfile.Id)
            {
                return Tables;
            }

            var all = new Dictionary<DbObjectRef, TableInfo>(Tables);
            foreach (var (k, v) in OtherTables)
            {
                all[k] = v;
            }

            return all;
        }

        public Task<TableInfo> GetTableAsync(ISession s, DbObjectRef table, CancellationToken ct)
        {
            Reads++;
            return Of(s).TryGetValue(table, out var t) ? Task.FromResult(t) : throw new KeyNotFoundException($"{table.Owner}.{table.Name} does not exist");
        }

        public async Task<string> GetDdlAsync(ISession s, DbObjectRef obj, DdlOptions o, CancellationToken ct)
        {
            var t = await GetTableAsync(s, obj, ct);
            return $"CREATE TABLE \"{obj.Owner}\".\"{obj.Name}\" (\n"
                + string.Join(",\n", t.Columns.Select(c => $"  \"{c.Name}\" {c.DataType}" + (c.DefaultValue is { } d ? " DEFAULT " + d : string.Empty)))
                + "\n);";
        }

        public Task<IReadOnlyList<string>> ListSchemasAsync(ISession s, CancellationToken ct) => _inner.ListSchemasAsync(s, ct);

        public Task<IReadOnlyList<DbObjectRef>> ListObjectsAsync(ISession s, ObjectQuery q, CancellationToken ct) => _inner.ListObjectsAsync(s, q, ct);

        public Task<IReadOnlyList<ProcedureInfo>> GetProceduresAsync(ISession s, DbObjectRef obj, CancellationToken ct) => _inner.GetProceduresAsync(s, obj, ct);

        public Task<Oranda.Core.Metadata.ObjectDetail> GetObjectDetailAsync(ISession s, DbObjectRef obj, CancellationToken ct) => _inner.GetObjectDetailAsync(s, obj, ct);

        public Task<string> GetSourceAsync(ISession s, DbObjectRef obj, CancellationToken ct) => _inner.GetSourceAsync(s, obj, ct);

        public Task<IReadOnlyList<CompileError>> GetCompileErrorsAsync(ISession s, DbObjectRef obj, CancellationToken ct) => _inner.GetCompileErrorsAsync(s, obj, ct);
    }
}

/// <summary>DDL 비교 창(헤드리스): 다른 줄이 나란히 그려지고, 한 줄 보기로 바꿀 수 있다.</summary>
public class DdlCompareWindowTests
{
    [Fact]
    public Task The_window_draws_the_line_diff_side_by_side_and_one_line() => Oranda.App.Tests.Shell.Headless.HeadlessHost.Run(() =>
    {
        var left = new DdlSide("dev", new DbObjectRef("APP", "T", "TABLE"), "CREATE TABLE \"APP\".\"T\" (\n  \"A\" NUMBER,\n  \"B\" VARCHAR2(10)\n);", null);
        var right = new DdlSide("prod", new DbObjectRef("APP", "T", "TABLE"), "CREATE TABLE \"APP\".\"T\" (\n  \"A\" NUMBER,\n  \"B\" VARCHAR2(20)\n);", null);
        var lines = DdlCompareDiff.Lines(left, right);
        var window = new DdlCompareWindow(left, right, lines);
        window.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();

        var sideBySide = window.RowCount;
        var toggle = window.GetVisualDescendants().OfType<Avalonia.Controls.CheckBox>().Single();
        toggle.IsChecked = false;

        Assert.True(sideBySide > 0);
        Assert.True(window.RowCount > sideBySide); // 한 줄 보기는 빠진 줄·더한 줄이 따로
        Assert.Contains("APP.T", window.Title, StringComparison.Ordinal);
        window.Close();
    });
}
