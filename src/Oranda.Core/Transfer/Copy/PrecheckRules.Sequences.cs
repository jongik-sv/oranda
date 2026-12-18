using System.Text.RegularExpressions;
using Oranda.Core.Metadata;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 사전 점검의 시퀀스 판정: 열 기본값이 부르는 시퀀스, 시퀀스 보정의 간격.
/// </summary>
public static partial class PrecheckRules
{
    // ---- 기본값의 시퀀스 ----

    private static readonly Regex SequenceNextVal = new(
        "(?:(?<own>\"(?:[^\"]|\"\")+\"|[A-Za-z][\\w$#]*)\\s*\\.\\s*)?(?<seq>\"(?:[^\"]|\"\")+\"|[A-Za-z][\\w$#]*)\\s*\\.\\s*(?:\"NEXTVAL\"|NEXTVAL)(?![\\w$#\"])",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    /// <summary>
    /// 기본값 식이 <c>NEXTVAL</c> 로 가리키는 시퀀스(나온 순서, 중복 없음). 형태는 <c>SEQ.NEXTVAL</c>·<c>"SEQ".NEXTVAL</c>·<c>OWN.SEQ.NEXTVAL</c>·<c>"OWN"."SEQ"."NEXTVAL"</c>.
    /// 따옴표 없는 이름은 대문자로, 따옴표 이름은 글자 그대로 돌려준다. 소유자 접두가 없으면 <c>Owner</c> 는 null.
    /// </summary>
    public static IReadOnlyList<(string? Owner, string Name)> SequenceReferences(string? defaultValue)
    {
        var result = new List<(string? Owner, string Name)>();
        if (string.IsNullOrWhiteSpace(defaultValue))
        {
            return result;
        }

        foreach (Match m in SequenceNextVal.Matches(defaultValue))
        {
            var reference = (m.Groups["own"].Success ? IdentifierText(m.Groups["own"].Value) : null, IdentifierText(m.Groups["seq"].Value));
            if (!result.Contains(reference))
            {
                result.Add(reference);
            }
        }

        return result;
    }

    private static string IdentifierText(string identifier)
        => identifier.Length >= 2 && identifier[0] == '"' && identifier[^1] == '"'
            ? identifier[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal)
            : identifier.ToUpperInvariant();

    /// <summary>열의 기본값을 뺀 표 구조(<paramref name="columns"/> 에 든 열 이름만). 빼는 열이 없으면 <paramref name="table"/> 그대로.</summary>
    public static TableInfo WithoutDefaults(TableInfo table, IReadOnlySet<string> columns)
    {
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(columns);
        return columns.Count == 0 || !table.Columns.Any(c => columns.Contains(c.Name))
            ? table
            : table with { Columns = [.. table.Columns.Select(c => columns.Contains(c.Name) ? c with { DefaultValue = null } : c)] };
    }

    // ---- 시퀀스 ----

    /// <summary>
    /// 시퀀스를 앞당길 때 소비할 <c>NEXTVAL</c> 개수(0 이상). <paramref name="next"/> = 다음에 나올 값, <paramref name="max"/> = 열의 최대값.
    /// 값은 내리지 않고, 내림차순 시퀀스(<paramref name="increment"/> 0 이하)는 보정하지 않는다.
    /// </summary>
    public static long SequenceGap(long next, long max, long increment)
    {
        if (increment <= 0 || next > max)
        {
            return 0;
        }

        try
        {
            return checked(((max - next) / increment) + 1);
        }
        catch (OverflowException)
        {
            return long.MaxValue;
        }
    }
}
