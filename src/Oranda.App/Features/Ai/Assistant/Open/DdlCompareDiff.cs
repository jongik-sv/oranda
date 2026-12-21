using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Oranda.App.Features.MyBatisWorkspace.Save;
using Oranda.App.Features.TableSpec;
using Oranda.Core.Metadata;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>DDL 비교 한쪽: 접속 이름 · 객체 · DDL 글 · (표면) 구조.</summary>
internal sealed record DdlSide(string Connection, DbObjectRef Object, string Ddl, TableInfo? Table);

/// <summary>
/// 두 DDL 의 차이(ai-chat-1221 기능 7). 사람에게는 줄 diff(<see cref="MapperLineDiff"/>, 비교 창), AI 에게는 표 구조의 차이(열·키·인덱스)를 준다.
/// 기본값·CHECK 조건은 리터럴이 들 수 있어 <c>withLiterals</c> 일 때만 넣는다. 시스템이 지은 제약·인덱스 이름(SYS_C…)은 서로 달라도 같은 것으로 보도록
/// 제약은 (종류, 열), 인덱스는 (열, 유일) 로 맞춘다.
/// </summary>
internal static class DdlCompareDiff
{
    /// <summary>AI 에게 보내는 줄 diff 의 최대 줄 수.</summary>
    internal const int MaxDiffLines = 200;

    /// <summary>
    /// 줄 diff 용 글: 소유자가 다르면 오른쪽 DDL 의 소유자 한정자(<c>"APP_PRD".</c>)를 왼쪽 소유자로 바꾼다(모든 줄이 다르게 보이지 않게).
    /// </summary>
    public static (string Left, string Right) Normalized(DdlSide left, DdlSide right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var l = left.Ddl.Trim();
        var r = right.Ddl.Trim();
        if (!string.Equals(left.Object.Owner, right.Object.Owner, StringComparison.Ordinal))
        {
            r = r.Replace($"\"{right.Object.Owner}\".", $"\"{left.Object.Owner}\".", StringComparison.Ordinal)
                .Replace($"{right.Object.Owner}.", $"{left.Object.Owner}.", StringComparison.Ordinal);
        }

        if (!string.Equals(left.Object.Name, right.Object.Name, StringComparison.Ordinal))
        {
            r = r.Replace($"\"{right.Object.Name}\"", $"\"{left.Object.Name}\"", StringComparison.Ordinal);
        }

        return (l, r);
    }

    /// <summary>두 DDL 의 줄 diff(앞뒤 3줄). 같으면 빈 목록.</summary>
    public static IReadOnlyList<MapperDiffLine> Lines(DdlSide left, DdlSide right)
    {
        var (l, r) = Normalized(left, right);
        return MapperLineDiff.Build(l, r, 1, 1);
    }

    /// <summary>줄 diff 를 통합 diff 글로(<c>-</c> 왼쪽만, <c>+</c> 오른쪽만, 접은 자리 <c>…</c>). 최대 <paramref name="maxLines"/> 줄.</summary>
    public static string Unified(IReadOnlyList<MapperDiffLine> lines, int maxLines = MaxDiffLines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var text = new StringBuilder();
        foreach (var line in lines.Take(maxLines))
        {
            text.Append(line.Kind switch
            {
                MapperDiffKind.Added => "+ ",
                MapperDiffKind.Removed => "- ",
                MapperDiffKind.Gap => "… ",
                _ => "  ",
            }).AppendLine(line.Kind == MapperDiffKind.Gap ? string.Empty : line.Text);
        }

        if (lines.Count > maxLines)
        {
            text.Append("… (").Append(lines.Count - maxLines).AppendLine(" more lines)");
        }

        return text.ToString();
    }

    /// <summary>표 구조 차이. 차이가 없으면 <c>same: true</c> 만. 기본값·CHECK 조건은 <paramref name="withLiterals"/> 일 때만 견준다.</summary>
    public static JsonObject Structure(TableInfo left, TableInfo right, bool withLiterals)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var result = new JsonObject();
        var columns = Columns(left, right, withLiterals);
        var constraints = Pairs(Keys(left, withLiterals), Keys(right, withLiterals));
        var indexes = Pairs(Indexes(left), Indexes(right));
        var same = columns.Count == 0 && constraints.Count == 0 && indexes.Count == 0;
        result["same"] = same;
        if (columns.Count > 0)
        {
            result["columns"] = columns;
        }

        if (constraints.Count > 0)
        {
            result["constraints"] = constraints;
        }

        if (indexes.Count > 0)
        {
            result["indexes"] = indexes;
        }

        if (!withLiterals)
        {
            result["not_compared"] = "column defaults and CHECK conditions (they can hold literals, and this connection masks them)";
        }

        return result;
    }

    private static JsonObject Columns(TableInfo left, TableInfo right, bool withLiterals)
    {
        var l = left.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var r = right.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var result = new JsonObject();
        var onlyLeft = left.Columns.Where(c => !r.ContainsKey(c.Name)).Select(c => (JsonNode)Describe(c, withLiterals)).ToArray();
        var onlyRight = right.Columns.Where(c => !l.ContainsKey(c.Name)).Select(c => (JsonNode)Describe(c, withLiterals)).ToArray();
        var changed = new JsonArray();
        foreach (var column in left.Columns.Where(c => r.ContainsKey(c.Name)))
        {
            var a = Describe(column, withLiterals);
            var b = Describe(r[column.Name], withLiterals);
            if (!string.Equals(a, b, StringComparison.Ordinal))
            {
                changed.Add(new JsonObject { ["left"] = a, ["right"] = b });
            }
        }

        // 순서만 다른 열(같은 열 모음): 표 구조 바꾸기에 영향이 있어 알린다.
        var commonLeft = left.Columns.OrderBy(c => c.Position).Select(c => c.Name).Where(r.ContainsKey).ToList();
        var commonRight = right.Columns.OrderBy(c => c.Position).Select(c => c.Name).Where(l.ContainsKey).ToList();
        if (onlyLeft.Length > 0)
        {
            result["only_left"] = new JsonArray(onlyLeft);
        }

        if (onlyRight.Length > 0)
        {
            result["only_right"] = new JsonArray(onlyRight);
        }

        if (changed.Count > 0)
        {
            result["changed"] = changed;
        }

        if (!commonLeft.SequenceEqual(commonRight, StringComparer.Ordinal))
        {
            result["order_differs"] = true;
        }

        return result;
    }

    /// <summary>열 한 줄: 「EMPNO NUMBER(4) NOT NULL [DEFAULT …]」.</summary>
    private static string Describe(ColumnInfo c, bool withLiterals)
    {
        var text = new StringBuilder(c.Name).Append(' ').Append(TableSpecBuilder.FormatType(c));
        if (!c.IsNullable)
        {
            text.Append(" NOT NULL");
        }

        if (c.IsVirtual)
        {
            text.Append(" VIRTUAL");
        }

        if (c.IsIdentity)
        {
            text.Append(" IDENTITY");
        }

        if (withLiterals && !string.IsNullOrWhiteSpace(c.DefaultValue))
        {
            text.Append(" DEFAULT ").Append(c.DefaultValue.Trim());
        }

        return text.ToString();
    }

    /// <summary>제약: 「PRIMARY KEY (EMPNO)」·「FOREIGN KEY (DEPTNO) → DEPT」·「CHECK (…)」. 이름은 시스템이 지은 것이 많아 넣지 않는다.</summary>
    private static List<string> Keys(TableInfo table, bool withLiterals) =>
        [.. table.Constraints
            .Where(c => c.Kind != ConstraintKind.Check || withLiterals)
            .Select(c => c.Kind switch
            {
                ConstraintKind.PrimaryKey => $"PRIMARY KEY ({string.Join(", ", c.Columns)})",
                ConstraintKind.Unique => $"UNIQUE ({string.Join(", ", c.Columns)})",
                ConstraintKind.ForeignKey => $"FOREIGN KEY ({string.Join(", ", c.Columns)}) → {c.ReferencedTable?.Name}",
                _ => $"CHECK ({c.Condition?.Trim()})",
            } + (c.IsEnabled ? string.Empty : " DISABLED"))
            .Order(StringComparer.Ordinal)];

    /// <summary>인덱스: 「UNIQUE (EMPNO)」·「(ENAME DESC)」. 이름은 다를 수 있어 넣지 않는다.</summary>
    private static List<string> Indexes(TableInfo table) =>
        [.. table.Indexes
            .Select(i => (i.IsUnique ? "UNIQUE " : string.Empty)
                + (i.IndexType is { Length: > 0 } type && !type.Equals("NORMAL", StringComparison.OrdinalIgnoreCase) ? type + " " : string.Empty)
                + "(" + string.Join(", ", i.Columns.Select((c, n) => n < i.Descending.Count && i.Descending[n] ? c + " DESC" : c)) + ")")
            .Order(StringComparer.Ordinal)];

    private static JsonObject Pairs(List<string> left, List<string> right)
    {
        var result = new JsonObject();
        var onlyLeft = Except(left, right);
        var onlyRight = Except(right, left);
        if (onlyLeft.Count > 0)
        {
            result["only_left"] = new JsonArray([.. onlyLeft.Select(s => (JsonNode)s)]);
        }

        if (onlyRight.Count > 0)
        {
            result["only_right"] = new JsonArray([.. onlyRight.Select(s => (JsonNode)s)]);
        }

        return result;
    }

    /// <summary>여러 벌(같은 글이 둘)을 세어 뺀다.</summary>
    private static List<string> Except(List<string> a, List<string> b)
    {
        var rest = b.GroupBy(s => s, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var item in a)
        {
            if (rest.TryGetValue(item, out var n) && n > 0)
            {
                rest[item] = n - 1;
            }
            else
            {
                result.Add(item);
            }
        }

        return result;
    }
}
