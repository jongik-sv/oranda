using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;

namespace Oranda.App.Tests.Features.ResultGrid;

/// <summary>
/// 코드 값 풀이(idea §2.4)의 그리드 쪽: 풀이한 칸·머리글 위에서 풍선 도움말이 출처(<c>DEPT.DNAME</c>)나 실패 까닭을 보이고,
/// 덧붙인 이름이 있어도 그리기·셀 글자가 그대로다.
/// </summary>
public sealed class CodeLookupGridTests
{
    private static readonly DbObjectRef Dept = new("SCOTT", "DEPT", "TABLE");

    private sealed class Rows : IResultSet
    {
        public IReadOnlyList<ResultColumn> Columns { get; } =
        [
            new(0, "EMPNO", "NUMBER", ColumnDataKind.Number),
            new(1, "DEPTNO", "NUMBER", ColumnDataKind.Number),
            new(2, "MGR", "NUMBER", ColumnDataKind.Number),
        ];

        public bool IsComplete => true;

        public long? KnownRowCount => 3;

        public Task<ResultPage> GetPageAsync(int pageIndex, CancellationToken ct) =>
            Task.FromResult(new ResultPage(pageIndex, 0, 3,
            [
                [7369m, 7499m, 7521m],
                [10m, 20m, 30m],
                [7902m, 7698m, 7698m],
            ]) { IsLast = true });

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public Task Hovering_an_annotated_cell_or_header_shows_where_the_name_comes_from() => HeadlessHost.Run(async () =>
    {
        await using var m = new ResultGridModel(new Rows());
        var grid = new ResultGridControl { Model = m };
        var window = new Window { Content = grid, Width = 700, Height = 300 };
        window.Show();
        try
        {
            await HeadlessHost.WaitUntil(() => m.LoadedRowCount == 3 && grid.Bounds.Height > 0);
            var names = new CodeAnnotations(
            [
                new CodeLookupColumn(1, Dept, "DEPTNO", "DNAME", Numeric: true),
                new CodeLookupColumn(2, new DbObjectRef("SCOTT", "EMP", "TABLE"), "EMPNO", "ENAME", Numeric: true),
            ]);
            names.For(1)!.Add(new Dictionary<string, string?> { ["10"] = "영업부", ["20"] = "연구소" });
            names.For(2)!.Fail("ORA-00942: table or view does not exist");
            m.SetCodeNames(names);
            await HeadlessHost.WaitUntil(() => true);

            double Left(int col) => grid.RowHeaderWidth + Enumerable.Range(0, col).Sum(c => m.GetColumnWidth(c)) + 20;
            Point At(int col, double y) => grid.TranslatePoint(new Point(Left(col), y), window)!.Value;
            var firstRowY = grid.HeaderHeight + (grid.RowHeight / 2);

            window.MouseMove(At(1, firstRowY));
            Assert.Equal("코드 값 풀이: DEPT.DNAME", ToolTip.GetTip(grid));

            window.MouseMove(At(0, firstRowY));
            Assert.Null(ToolTip.GetTip(grid)); // 풀이하지 않는 열

            window.MouseMove(At(2, grid.HeaderHeight / 2));
            Assert.Contains("ORA-00942", ToolTip.GetTip(grid) as string, StringComparison.Ordinal); // 실패한 열의 머리글

            window.MouseMove(At(1, grid.HeaderHeight + (grid.RowHeight * 2.5)));
            Assert.Null(ToolTip.GetTip(grid)); // 30: 이름을 모르는 칸

            Assert.Equal("10", m.GetCellText(0, 1)); // 셀 글자는 원래 값
            Assert.True(m.HasCodeNameFailure(2));

            m.SetCodeNames(null);
            window.MouseMove(At(1, firstRowY));
            Assert.Null(ToolTip.GetTip(grid));
        }
        finally
        {
            window.Close();
        }
    });
}
