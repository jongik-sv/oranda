using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.App.Features.TableSpec;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Transfer;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Assistant.OpenWith;

/// <summary>기능 3 「TB_ 테이블 컬럼 주석 전부 엑셀로」: <c>open_with</c> form table_spec(ai-chat-1221 레인 B).</summary>
public class OpenWithTableSpecTests
{
    private static readonly JsonArray Audit = new("CREATION_*", "LAST_UPDATE_*", "DATA_END_*", "ARCHIVE*");

    [Fact]
    public async Task Two_owners_and_tb_pattern_fill_a_column_list_and_return_the_distinct_comments()
    {
        var (form, desk, meta) = Rig();

        var output = await Call(form, OpenWithRig.Dev(), Columns());

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        var vm = desk.Opened!;
        Assert.Equal("APP, APP2", vm.Owner);
        Assert.Equal("TB_*", vm.NameText);
        Assert.True(vm.IsColumnList);
        Assert.Equal(TableSpecFormat.Xlsx, vm.Format.Format);
        Assert.Contains("CREATION_*", vm.ExcludeText, StringComparison.Ordinal);

        // TB_ 가 아닌 표(TBX_OLD)·감사 컬럼은 빠지고, 같은 열·주석은 한 줄이다.
        Assert.Equal(["LOT_NO", "PROC_CD", "PROC_CD"], vm.Results.Select(r => r.Split("  ")[0]));
        Assert.Equal(3, output.Result!["rows"]!.GetValue<int>());
        Assert.Equal(["공정 코드", "공정코드", "로트번호"], output.Result!["comments"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Contains("정의서 만들기", OpenWithRig.Text(output, "next"), StringComparison.Ordinal);
        Assert.All(meta.Patterns, p => Assert.Equal("TB\\_%", p));
        Assert.Equal(3, output.RowCount);
    }

    [Fact]
    public async Task A_second_call_with_spacing_fixes_reuses_the_window_and_takes_only_spacing_changes()
    {
        var (form, desk, _) = Rig();
        var profile = OpenWithRig.Dev();
        await Call(form, profile, Columns());
        var first = desk.Opened;

        var args = Columns();
        args["comment_fixes"] = new JsonArray(
            new JsonObject { ["comment"] = "공정코드", ["fixed"] = "공정 코드" },
            new JsonObject { ["comment"] = "로트번호", ["fixed"] = "LOT 번호" });
        var output = await Call(form, profile, args);

        Assert.Same(first, desk.Opened);
        Assert.True(output.Result!["reused_window"]!.GetValue<bool>());
        Assert.Equal(1, output.Result!["fixes_accepted"]!.GetValue<int>());
        Assert.Equal(["로트번호"], output.Result!["fixes_refused_not_spacing_only"]!.AsArray().Select(c => c!.GetValue<string>()));
        Assert.Equal(new Dictionary<string, string> { ["공정코드"] = "공정 코드" }, desk.Opened!.CommentFixes);
        Assert.NotEmpty(desk.Opened.FixesText);
    }

    [Fact]
    public async Task The_written_file_gets_the_fixed_comment_column_and_the_user_chooses_the_path()
    {
        var (form, desk, _) = Rig();
        var args = Columns();
        args["comment_fixes"] = new JsonArray(new JsonObject { ["comment"] = "공정코드", ["fixed"] = "공정 코드" });
        await Call(form, OpenWithRig.Dev(), args);
        var path = Path.Combine(Path.GetTempPath(), "oranda-colspec-" + Guid.NewGuid().ToString("N") + ".md");
        desk.Opened!.Format = TableSpecViewModel.Formats.First(f => f.Format == TableSpecFormat.Markdown);
        try
        {
            Assert.True(await desk.Opened.GenerateAsync(path)); // 경로는 사람이 저장 대화상자에서 고른 것(시험은 임시 파일)

            var text = await File.ReadAllTextAsync(path);
            Assert.Contains("띄어쓰기 고친 주석(AI)", text, StringComparison.Ordinal);
            Assert.Contains("| PROC\\_CD | 공정코드 | 공정 코드 | 2 | APP.TB\\_LOT, APP.TB\\_ORDER |", text, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Comments_are_paged_with_comment_offset()
    {
        var (form, _, meta) = Rig();
        for (var i = 0; i < OpenTableSpecForm.CommentPage + 5; i++)
        {
            meta.Texts["APP"].Add(new ColumnText("TB_ORDER", "C" + i, "주석" + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)));
        }

        var first = await Call(form, OpenWithRig.Dev(), Columns());
        Assert.Equal(OpenTableSpecForm.CommentPage, first.Result!["comments"]!.AsArray().Count);
        var next = first.Result!["next_comment_offset"]!.GetValue<int>();

        var args = Columns();
        args["comment_offset"] = next;
        var second = await Call(form, OpenWithRig.Dev(), args);

        Assert.Equal(first.Result!["total_comments"]!.GetValue<int>() - next, second.Result!["comments"]!.AsArray().Count);
        Assert.Null(second.Result!["next_comment_offset"]);
    }

    [Fact]
    public async Task Below_the_metadata_level_the_window_is_filled_but_no_comment_goes_to_the_ai()
    {
        var (form, desk, meta) = Rig();

        var output = await Call(form, OpenWithRig.Dev(level: AiAccessLevel.Off), Columns());

        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.NotNull(desk.Opened);
        Assert.Null(output.Result!["comments"]);
        Assert.NotNull(output.Result!["comments_withheld"]);
        Assert.Equal(0, meta.ColumnTextCalls);
    }

    [Fact]
    public async Task A_closed_connection_or_column_options_without_layout_columns_are_refused()
    {
        var (form, desk, _) = Rig();
        desk.Session = null;
        var closed = await Call(form, OpenWithRig.Dev(), Columns());
        Assert.Equal(AgentErrorCodes.Connection, closed.ErrorCode);

        var (form2, desk2, _) = Rig();
        var tables = new JsonObject { ["form"] = "table_spec", ["owners"] = new JsonArray("APP"), ["exclude_columns"] = new JsonArray("CREATION_*") };
        var refused = await Call(form2, OpenWithRig.Dev(), tables);
        Assert.Equal(AgentErrorCodes.InvalidArguments, refused.ErrorCode);
        Assert.Null(desk2.Opened);

        var badFix = Columns();
        badFix["comment_fixes"] = new JsonArray(new JsonObject { ["comment"] = "공정코드", ["to"] = "공정 코드" });
        Assert.Equal(AgentErrorCodes.InvalidArguments, (await Call(form2, OpenWithRig.Dev(), badFix)).ErrorCode);
    }

    [Fact]
    public async Task One_spec_per_table_only_fills_the_window_and_a_production_connection_is_not_asked()
    {
        var (form, desk, meta) = Rig();
        var args = new JsonObject { ["form"] = "table_spec", ["owners"] = new JsonArray("APP"), ["name_pattern"] = "TB\\_%", ["format"] = "html" };

        desk.Session = new FakeSession(OpenWithRig.Prod());
        var output = await Call(form, OpenWithRig.Prod(), args);

        Assert.Equal("done", OpenWithRig.Text(output, "status"));
        Assert.False(desk.Opened!.IsColumnList);
        Assert.Equal("TB_%", desk.Opened.NameText); // SQL 이스케이프로 준 _ 도 글자 그대로
        Assert.Equal(TableSpecFormat.Html, desk.Opened.Format.Format);
        Assert.Equal(0, meta.ColumnTextCalls); // 정의서 형태는 열기만 한다(읽기는 사람이 만들 때)
    }

    private static Task<AgentToolOutput> Call(OpenTableSpecForm form, Oranda.Core.Connection.ConnectionProfile profile, JsonObject args) =>
        OpenWithRig.CallAsync(form, OpenWithRig.Session(profile), args);

    private static JsonObject Columns() => new()
    {
        ["form"] = "table_spec",
        ["owners"] = new JsonArray("app", "APP2"),
        ["name_pattern"] = "TB_*",
        ["layout"] = "columns",
        ["exclude_columns"] = Audit.DeepClone(),
    };

    private static (OpenTableSpecForm Form, FakeDesk Desk, LikeMeta Meta) Rig()
    {
        var meta = new LikeMeta();
        meta.Inner.Objects.AddRange([
            new DbObjectRef("APP", "TB_ORDER", "TABLE"), new DbObjectRef("APP", "TB_LOT", "TABLE"), new DbObjectRef("APP", "TBX_OLD", "TABLE"),
            new DbObjectRef("APP2", "TB_PLAN", "TABLE")]);
        meta.Texts["APP"] =
        [
            new ColumnText("TB_ORDER", "PROC_CD", "공정코드"), new ColumnText("TB_ORDER", "CREATION_DATE", "생성일"),
            new ColumnText("TB_LOT", "PROC_CD", "공정코드"), new ColumnText("TB_LOT", "LOT_NO", "로트번호"), new ColumnText("TB_LOT", "ARCHIVE_YN", "보관"),
            new ColumnText("TBX_OLD", "PROC_CD", "옛 공정"),
        ];
        meta.Texts["APP2"] = [new ColumnText("TB_PLAN", "PROC_CD", "공정 코드"), new ColumnText("TB_PLAN", "LAST_UPDATE_BY", "수정자")];
        var desk = new FakeDesk(meta) { Session = new FakeSession(OpenWithRig.Dev()) };
        return (new OpenTableSpecForm(new OpenWithRig()) { Desk = desk }, desk, meta);
    }

    private sealed class FakeDesk(IMetadataProvider meta) : ITableSpecDesk
    {
        public ISession? Session { get; set; }

        public TableSpecViewModel? Opened { get; private set; }

        private string? _key;

        public ISession? SessionOf(Guid profileId) => Session;

        public (TableSpecViewModel ViewModel, bool Reused) FindOrOpen(string key, ISession session, TableSpecLayout layout)
        {
            if (Opened is not null && _key == key)
            {
                return (Opened, true);
            }

            _key = key;
            Opened = new TableSpecViewModel(meta, new NoSpecWriter());
            Opened.Attach(session);
            return (Opened, false);
        }
    }

    /// <summary>컬럼 주석 목록은 정의서 쓰기 도구를 쓰지 않는다(쓰면 시험이 실패한다).</summary>
    private sealed class NoSpecWriter : ITableSpecWriter
    {
        public string Extension(TableSpecFormat format) => TableSpecViewModel.Extension(format);

        public Task WriteAsync(TableSpecDocument document, TableSpecFormat format, Stream destination, CancellationToken ct) =>
            throw new InvalidOperationException("컬럼 주석 목록이 정의서 쓰기로 갔다");
    }

    /// <summary>이름 패턴(LIKE, 이스케이프 \)을 지키고 소유자별 열 주석을 주는 메타데이터.</summary>
    private sealed class LikeMeta : IMetadataProvider
    {
        public FakeMetadataProvider Inner { get; } = new();

        public Dictionary<string, List<ColumnText>> Texts { get; } = new(StringComparer.Ordinal);

        public List<string?> Patterns { get; } = [];

        public int ColumnTextCalls { get; private set; }

        public Task<IReadOnlyList<string>> ListSchemasAsync(ISession s, CancellationToken ct) => Inner.ListSchemasAsync(s, ct);

        public async Task<IReadOnlyList<DbObjectRef>> ListObjectsAsync(ISession s, ObjectQuery q, CancellationToken ct)
        {
            Patterns.Add(q.NamePattern);
            var all = await Inner.ListObjectsAsync(s, q, ct);
            return [.. all.Where(o => q.NamePattern is null || Like(o.Name, q.NamePattern))];
        }

        public Task<IReadOnlyList<ColumnText>> ListColumnTextsAsync(ISession s, string owner, CancellationToken ct)
        {
            ColumnTextCalls++;
            return Task.FromResult<IReadOnlyList<ColumnText>>(Texts.GetValueOrDefault(owner) ?? []);
        }

        public Task<TableInfo> GetTableAsync(ISession s, DbObjectRef table, CancellationToken ct) => Inner.GetTableAsync(s, table, ct);

        public Task<IReadOnlyList<ProcedureInfo>> GetProceduresAsync(ISession s, DbObjectRef obj, CancellationToken ct) => Inner.GetProceduresAsync(s, obj, ct);

        public Task<string> GetDdlAsync(ISession s, DbObjectRef obj, DdlOptions o, CancellationToken ct) => Inner.GetDdlAsync(s, obj, o, ct);

        public Task<Oranda.Core.Metadata.ObjectDetail> GetObjectDetailAsync(ISession s, DbObjectRef obj, CancellationToken ct) => Inner.GetObjectDetailAsync(s, obj, ct);

        public Task<string> GetSourceAsync(ISession s, DbObjectRef obj, CancellationToken ct) => Inner.GetSourceAsync(s, obj, ct);

        public Task<IReadOnlyList<CompileError>> GetCompileErrorsAsync(ISession s, DbObjectRef obj, CancellationToken ct) => Inner.GetCompileErrorsAsync(s, obj, ct);

        /// <summary>SQL LIKE(이스케이프 \): % 여럿, _ 하나, \x 는 글자 그대로.</summary>
        private static bool Like(string name, string pattern)
        {
            var regex = new System.Text.StringBuilder("^");
            for (var i = 0; i < pattern.Length; i++)
            {
                var c = pattern[i];
                if (c == '\\' && i + 1 < pattern.Length)
                {
                    regex.Append(System.Text.RegularExpressions.Regex.Escape(pattern[++i].ToString()));
                }
                else
                {
                    regex.Append(c switch { '%' => ".*", '_' => ".", _ => System.Text.RegularExpressions.Regex.Escape(c.ToString()) });
                }
            }

            return System.Text.RegularExpressions.Regex.IsMatch(name, regex.Append('$').ToString());
        }
    }
}
