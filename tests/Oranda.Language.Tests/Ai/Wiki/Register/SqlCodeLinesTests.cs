using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.Language.Tests.Ai.Wiki.Register;

public sealed class SqlCodeLinesTests
{
    [Theory]
    [InlineData("", 0)]
    [InlineData("SELECT 1 FROM DUAL", 1)]
    [InlineData("SELECT A\n     , B\n  FROM EMP\n WHERE A = 1", 4)]
    [InlineData("SELECT A\r\n\r\n  FROM EMP\r\n", 2)] // 빈 줄은 세지 않는다
    [InlineData("-- 사원 목록\n/* 여러 줄\n   설명 */\nSELECT A -- 끝 주석\n  FROM EMP", 2)] // 주석만 있는 줄은 세지 않는다
    [InlineData("SELECT 'a\nb\nc' AS X\n  FROM DUAL", 4)] // 여러 줄 문자열은 그 줄을 모두 센다
    [InlineData("SELECT /*+ INDEX(E) */ A\n  FROM EMP E", 2)]
    public void Counts_lines_that_hold_code(string sql, int expected) => Assert.Equal(expected, SqlCodeLines.Count(sql));

    [Fact]
    public void Ten_code_lines_or_fewer_are_short()
    {
        var ten = string.Join('\n', Enumerable.Range(1, 10).Select(i => i == 1 ? "SELECT C1" : $"     , C{i}")) + "\n-- 끝";
        Assert.Equal(10, SqlCodeLines.Count(ten));
        Assert.True(SqlCodeLines.IsShort(ten));
        Assert.False(SqlCodeLines.IsShort(ten + "\n  FROM T"));
        Assert.Equal(10, SqlCodeLines.ShortMax);
    }
}
