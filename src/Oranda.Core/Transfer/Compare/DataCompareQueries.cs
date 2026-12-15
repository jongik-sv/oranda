using Oranda.Core.Rollback;
using Oranda.Core.Text;

namespace Oranda.Core.Transfer.Compare;

/// <summary>비교하는 쪽.</summary>
public enum DataCompareSide
{
    Source,
    Target,
}

/// <summary>
/// 비교 SELECT 글. 값은 그쪽 방언의 읽는 식(<see cref="IRollbackDialect.ReadExpression"/>: 고정 형식 글자)으로, LOB 은 열 그대로(대량 읽기가 값 전체를 준다) 읽고,
/// 키 열로 정렬한다. 읽기 전용 질의 하나뿐이며 서버에 아무것도 만들지 않는다.
/// </summary>
public static class DataCompareQueries
{
    private const string Alias = "t";

    /// <param name="plan">계획</param>
    /// <param name="side">어느 쪽 표·형식인가</param>
    /// <param name="dialect">그쪽 DBMS 방언</param>
    /// <param name="where">사용자 조건(앞의 <c>WHERE</c>·끝의 <c>;</c> 는 떼고 괄호로 감싼다). 비면 없음</param>
    /// <param name="binaryTextSort">문자 키를 <c>NLSSORT(…, 'NLS_SORT=BINARY')</c> 로 정렬(Oracle: 세션 NLS_SORT 가 언어 정렬이어도 이진 순서)</param>
    public static string Select(DataComparePlan plan, DataCompareSide side, IRollbackDialect dialect, string? where, bool binaryTextSort)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(dialect);
        var table = side == DataCompareSide.Source ? plan.SourceTable : plan.TargetTable;
        var list = plan.Columns.Select(c =>
        {
            var column = side == DataCompareSide.Source ? c.Source : c.Target;
            var qualified = Qualified(c.Name);
            return c.Mode == CompareMode.Lob ? qualified : dialect.ReadExpression(column, qualified);
        });
        var conditions = new List<string>();
        if (Filter(where) is { } filter)
        {
            // 조건 끝의 줄 주석(--)이 뒤 글을 먹지 않게 닫는 괄호를 다음 줄로 내린다.
            conditions.Add("(" + filter + (filter.Contains("--", StringComparison.Ordinal) ? "\n" : string.Empty) + ")");
        }

        conditions.AddRange(plan.KeyIndexes.Select(k => Qualified(plan.Columns[k].Name) + " IS NOT NULL"));
        var order = plan.KeyIndexes.Select(k =>
        {
            var c = plan.Columns[k];
            var q = Qualified(c.Name);
            return binaryTextSort && DataCompareValues.FamilyOf(c.Source) == CompareFamily.Text ? $"NLSSORT({q}, 'NLS_SORT=BINARY')" : q;
        });
        return $"SELECT {string.Join(", ", list)} FROM {SqlIdentifier.QuoteAlways(table.Owner)}.{SqlIdentifier.QuoteAlways(table.Name)} {Alias}"
               + " WHERE " + string.Join(" AND ", conditions) + " ORDER BY " + string.Join(", ", order);
    }

    /// <summary>사용자 조건 다듬기: 앞뒤 빈칸, 앞의 <c>WHERE</c>, 끝의 <c>;</c> 를 뗀다. 남는 것이 없으면 null.</summary>
    public static string? Filter(string? where)
    {
        var w = where?.Trim() ?? string.Empty;
        while (w.EndsWith(';'))
        {
            w = w[..^1].TrimEnd();
        }

        if (w.Length > 5 && w.StartsWith("WHERE", StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(w[5]))
        {
            w = w[5..].Trim();
        }

        return w.Length == 0 ? null : w;
    }

    private static string Qualified(string column) => Alias + "." + SqlIdentifier.QuoteAlways(column);
}
