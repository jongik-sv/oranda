using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Metadata;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>DB 사전에서 읽은 테이블의 레이아웃 쪽(<c>schema/</c>).</summary>
public sealed class TableLayoutPagesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "oranda-layout-" + Guid.NewGuid().ToString("N"));

    public TableLayoutPagesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static TableInfo Emp(string owner = "SCOTT", string? comment = "사원") => new(
        new DbObjectRef(owner, "EMP", "TABLE"),
        [
            new ColumnInfo("DEPTNO", 2, "NUMBER") { Precision = 2, Scale = 0, Comment = "부서|번호\n(내부)" },
            new ColumnInfo("EMPNO", 1, "NUMBER") { Precision = 4, IsNullable = false },
            new ColumnInfo("USE_YN", 3, "VARCHAR2") { Length = 1, DefaultValue = "'SECRET'" },
        ])
    {
        Comment = comment,
        Constraints =
        [
            new ConstraintInfo("FK_DEPT", ConstraintKind.ForeignKey, ["DEPTNO"]) { ReferencedTable = new DbObjectRef("SCOTT", "DEPT", "TABLE"), ReferencedColumns = ["DEPTNO"] },
            new ConstraintInfo("PK_EMP", ConstraintKind.PrimaryKey, ["EMPNO"]),
            new ConstraintInfo("CK_USE", ConstraintKind.Check, ["USE_YN"]) { Condition = "USE_YN IN ('HIDDEN')" },
        ],
        Indexes =
        [
            new IndexInfo("PK_EMP", true, ["EMPNO"]),
            new IndexInfo("IX_FN", false, ["SYS_NC01$", "DEPTNO"]) { Expressions = ["DECODE(\"USE_YN\",'LITERAL',1)", null] },
        ],
    };

    private string Page(string file) => File.ReadAllText(Path.Combine(_root, "schema", file));

    [Fact]
    public void Page_has_columns_keys_and_indexes_but_no_literal_bearing_parts()
    {
        var text = TableLayoutPages.Render(Emp(), "oracle");

        Assert.Contains("# EMP — 사원\n", text, StringComparison.Ordinal);
        Assert.Contains("| EMPNO | NUMBER(4) | N | PK |  |\n| DEPTNO | NUMBER(2) | Y | FK | 부서\\|번호 (내부) |\n| USE_YN | VARCHAR2(1) | Y |  |  |", text, StringComparison.Ordinal);
        Assert.Contains("- PK PK_EMP (EMPNO)\n- FK FK_DEPT (DEPTNO) → SCOTT.DEPT (DEPTNO)\n", text, StringComparison.Ordinal);
        Assert.Contains("- IX_FN ((식), DEPTNO)\n- PK_EMP (EMPNO) UNIQUE\n", text, StringComparison.Ordinal);
        foreach (var hidden in new[] { "SECRET", "HIDDEN", "LITERAL" })
        {
            Assert.DoesNotContain(hidden, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Same_table_name_of_another_owner_gets_its_own_page_and_rewriting_is_stable()
    {
        Assert.Equal(new TableLayoutWrite(2, 0), TableLayoutPages.Write(_root, [Emp(), Emp("HR", "인사")], "oracle"));
        Assert.Contains("owner: SCOTT", Page("EMP.md"), StringComparison.Ordinal);
        Assert.Contains("owner: HR", Page("HR.EMP.md"), StringComparison.Ordinal);

        Assert.Equal(new TableLayoutWrite(0, 2), TableLayoutPages.Write(_root, [Emp("HR", "인사"), Emp()], "oracle")); // 순서가 바뀌어도 자기 쪽을 찾는다
        Assert.Equal(new TableLayoutWrite(1, 0), TableLayoutPages.Write(_root, [Emp(comment: "직원")], "oracle"));
        Assert.Contains("# EMP — 직원", Page("EMP.md"), StringComparison.Ordinal);
        Assert.Equal("- [[schema/EMP]] EMP — 직원 · SCOTT\n- [[schema/HR.EMP]] EMP — 인사 · HR\n", Page("_tables.md")[Page("_tables.md").IndexOf("- [[", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void Index_gets_one_link_in_the_table_section()
    {
        var index = Path.Combine(_root, "index.md");
        File.WriteAllText(index, "# 목차\n\n## 개념\n\n(아직 없음)\n\n## 테이블\n\n(아직 없음)\n\n## 쿼리\n\n(아직 없음)\n");

        TableLayoutPages.Write(_root, [Emp()], "oracle");
        TableLayoutPages.Write(_root, [Emp()], "oracle");

        Assert.Equal("# 목차\n\n## 개념\n\n(아직 없음)\n\n## 테이블\n\n- [[schema/_tables]] 컬럼·타입·키 레이아웃(Oranda 가 DB 에서 읽음)\n\n## 쿼리\n\n(아직 없음)\n", File.ReadAllText(index));
    }

    [Theory]
    [InlineData("## 테이블\n\n- [[tables/EMP]] 사원\n\n## 쿼리\n", "## 테이블\n\n- [[schema/_tables]] 컬럼·타입·키 레이아웃(Oranda 가 DB 에서 읽음)\n- [[tables/EMP]] 사원\n\n## 쿼리\n")]
    [InlineData("## 테이블\n\n## 쿼리\n", "## 테이블\n\n- [[schema/_tables]] 컬럼·타입·키 레이아웃(Oranda 가 DB 에서 읽음)\n\n## 쿼리\n")]
    [InlineData("# 목차", "# 목차\n\n## 테이블\n\n- [[schema/_tables]] 컬럼·타입·키 레이아웃(Oranda 가 DB 에서 읽음)\n")]
    public void Index_link_keeps_what_is_there(string before, string after)
    {
        var index = Path.Combine(_root, "index.md");
        File.WriteAllText(index, before);
        TableLayoutPages.Write(_root, [Emp()], "oracle");
        Assert.Equal(after, File.ReadAllText(index));
    }

    [Fact]
    public void No_tables_write_nothing_and_a_missing_index_is_not_created()
    {
        Assert.Equal(new TableLayoutWrite(0, 0), TableLayoutPages.Write(_root, [], "oracle"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
        TableLayoutPages.Write(_root, [Emp()], "oracle");
        Assert.False(File.Exists(Path.Combine(_root, "index.md")));
    }
}
