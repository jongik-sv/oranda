using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>다시 읽은 원본과 등록 쿼리 견주기: 같은 것, 바뀐 것, 새것, 없어진 것.</summary>
public sealed class QuerySourceMatchTests
{
    private const string A = "/work/sql/a.sql";
    private const string B = "/work/sql/b.sql";

    private static SourceQuery Source(string sql, string? file = A, string? title = null) =>
        new(file, title, QueryDocumentFormat.SqlKey(sql), QueryDocumentFormat.SqlKey(sql));

    private static RegisteredQuery Registered(string path, string sql, string? file = A, string? title = null, string? raw = null) =>
        new(path, new QueryDocument("질문", null, "m26", [], [], [], "tester", new DateOnly(2026, 12, 1), "editor", "oracle", QueryStatus.Personal, sql),
            file is null ? null : QueryOrigin.Of(file, title, QueryDocumentFormat.SqlKey(raw ?? sql)));

    private static SourceComparison Compare(SourceQuery[] sources, RegisteredQuery[] registered, string[]? files = null, Func<string, bool>? gone = null) =>
        QuerySourceMatch.Compare(sources, registered, files ?? [A, B], gone ?? (_ => false));

    [Fact]
    public void Same_sql_is_the_same_query_wherever_it_came_from()
    {
        var old = Registered("queries/m26/x.md", "SELECT * FROM EMP", file: null);

        var match = Assert.Single(Compare([Source("select *\n from emp;", B)], [old]).Items);

        Assert.Equal(SourceQueryState.Same, match.State);
        Assert.Same(old, match.Registered);
    }

    [Fact]
    public void Query_edited_in_the_wiki_is_still_the_same_while_the_source_is_unchanged()
    {
        var old = Registered("queries/m26/x.md", "SELECT ENAME FROM EMP /* 고침 */", raw: "SELECT * FROM EMP");

        Assert.Equal(SourceQueryState.Same, Compare([Source("SELECT * FROM EMP")], [old]).Items[0].State);
    }

    [Fact]
    public void Edited_statement_of_the_same_file_is_a_change_of_the_registered_query()
    {
        var emp = Registered("queries/m26/emp.md", "SELECT EMPNO, ENAME, SAL FROM EMP WHERE DEPTNO = :DEPTNO");
        var dept = Registered("queries/m26/dept.md", "SELECT DEPTNO, DNAME FROM DEPT ORDER BY DNAME");

        var result = Compare(
            [Source("SELECT DEPTNO, DNAME, LOC FROM DEPT ORDER BY DNAME"), Source("SELECT EMPNO, ENAME, SAL, COMM FROM EMP WHERE DEPTNO = :DEPTNO")], [emp, dept]);

        Assert.All(result.Items, i => Assert.Equal(SourceQueryState.Changed, i.State));
        Assert.Equal([dept, emp], result.Items.Select(i => i.Registered));
        Assert.Empty(result.Gone);
    }

    [Fact]
    public void Similar_statement_of_another_file_is_new()
    {
        var old = Registered("queries/m26/emp.md", "SELECT EMPNO, ENAME, SAL FROM EMP WHERE DEPTNO = :DEPTNO");

        var result = Compare([Source("SELECT EMPNO, ENAME, SAL, COMM FROM EMP WHERE DEPTNO = :DEPTNO", B)], [old], files: [B]);

        Assert.Equal(SourceQueryState.New, result.Items[0].State);
        Assert.Empty(result.Gone); // a.sql 은 이번에 읽지 않았다
    }

    [Fact]
    public void Unrelated_statement_in_place_of_the_old_one_is_new_and_the_old_one_is_gone()
    {
        var old = Registered("queries/m26/emp.md", "SELECT EMPNO, ENAME, SAL FROM EMP WHERE DEPTNO = :DEPTNO");

        var result = Compare([Source("SELECT SYSDATE FROM DUAL")], [old]);

        Assert.Equal(SourceQueryState.New, result.Items[0].State);
        Assert.Equal([old], result.Gone);
    }

    [Fact]
    public void Same_title_helps_to_find_a_query_that_changed_a_lot()
    {
        const string before = "SELECT EMPNO, ENAME, SAL FROM EMP WHERE DEPTNO = :DEPTNO";
        const string after = "SELECT E.EMPNO, E.ENAME, D.DNAME, D.LOC FROM EMP E JOIN DEPT D ON D.DEPTNO = E.DEPTNO WHERE D.LOC = :LOC AND E.HIREDATE >= :FROM_DT";
        Assert.InRange(QuerySourceMatch.Similarity(before, after), QuerySourceMatch.MinSimilarityWithTitle, QuerySourceMatch.MinSimilarity - 0.001);
        var old = Registered("queries/m26/emp.md", before, title: "부서별 사원");

        Assert.Equal(SourceQueryState.Changed, Compare([Source(after, title: "부서별 사원")], [old]).Items[0].State);
        Assert.Equal(SourceQueryState.New, Compare([Source(after, title: "다른 제목")], [old]).Items[0].State);
    }

    [Fact]
    public void One_registered_query_takes_only_one_changed_statement()
    {
        var old = Registered("queries/m26/emp.md", "SELECT EMPNO, ENAME, SAL FROM EMP WHERE DEPTNO = :DEPTNO");

        var result = Compare(
            [Source("SELECT EMPNO, ENAME FROM EMP WHERE DEPTNO = :DEPTNO AND SAL > :SAL AND JOB = :JOB"), Source("SELECT EMPNO, ENAME, SAL, COMM FROM EMP WHERE DEPTNO = :DEPTNO")], [old]);

        Assert.Equal([SourceQueryState.New, SourceQueryState.Changed], result.Items.Select(i => i.State)); // 더 비슷한 쪽
    }

    [Fact]
    public void Repeated_statement_is_marked_and_does_not_hide_the_first()
    {
        var result = Compare([Source("SELECT * FROM EMP"), Source("SELECT * FROM EMP", B)], []);

        Assert.Equal([SourceQueryState.New, SourceQueryState.Repeated], result.Items.Select(i => i.State));
    }

    [Fact]
    public void Query_of_a_deleted_file_is_gone()
    {
        var old = Registered("queries/m26/emp.md", "SELECT * FROM EMP", file: "/work/sql/old.sql");

        Assert.Equal([old], Compare([], [old], gone: f => f == "/work/sql/old.sql").Gone);
        Assert.Empty(Compare([], [old]).Gone);
    }

    [Fact]
    public void Decomposed_path_names_match()
    {
        var old = Registered("queries/m26/emp.md", "SELECT EMPNO, ENAME, SAL FROM EMP WHERE DEPTNO = :DEPTNO", file: "/work/조업/a.sql");
        var file = "/work/조업/a.sql".Normalize(System.Text.NormalizationForm.FormD);

        Assert.Equal(SourceQueryState.Changed, Compare([Source("SELECT EMPNO, ENAME FROM EMP WHERE DEPTNO = :DEPTNO", file)], [old], files: [file]).Items[0].State);
    }
}
