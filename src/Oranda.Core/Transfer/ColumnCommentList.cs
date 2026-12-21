using System.Globalization;
using System.Net;
using System.Text;
using Oranda.Core.Grid;

namespace Oranda.Core.Transfer;

/// <summary>컬럼 주석 목록에 넣을 열 하나(소유자·테이블·열·주석).</summary>
public sealed record ColumnCommentSource(string Owner, string Table, string Column, string? Comment);

/// <summary>
/// 컬럼 주석 목록 한 줄. <see cref="Tables"/> 는 이 열이 있는 테이블(소유자가 여럿이면 <c>OWNER.TABLE</c>).
/// <see cref="FixedComment"/> 는 띄어쓰기만 고친 주석(AI 가 고친 것, 없으면 null).
/// </summary>
public sealed record ColumnCommentRow(string Column, string? Comment, IReadOnlyList<string> Tables)
{
    public string? FixedComment { get; init; }
}

/// <summary>띄어쓰기 고침 검사 결과: 받은 것(원래 주석 → 고친 주석)과 받지 않은 원래 주석.</summary>
public sealed record ColumnCommentFixes(IReadOnlyDictionary<string, string> Accepted, IReadOnlyList<string> Unknown, IReadOnlyList<string> NotSpacingOnly);

/// <summary>
/// 테이블 정의서의 「컬럼 주석 목록」(ai-chat-1221 기능 3): 여러 소유자·테이블의 열 주석을 한 시트에 모은다. 뺄 열 패턴(감사 컬럼 등)을 거르고,
/// 같은 열 이름·주석이면 한 줄로 묶어 테이블 이름을 콤마로 잇는다. 띄어쓰기를 고친 주석(AI)은 별도 열로 쓰되, 공백만 다를 때만 받는다(낱말을 바꾸지 못하게).
/// 읽기만 한 메타데이터로 만들며 DB 에 아무것도 쓰지 않는다.
/// </summary>
public static class ColumnCommentList
{
    /// <summary>시트·표 머리(파일 안 글은 정의서처럼 한국어).</summary>
    internal static readonly string[] Headers = ["순번", "열 이름", "주석", "테이블 수", "테이블"];

    /// <summary>띄어쓰기 고친 주석 열 머리(주석 다음에 들어간다).</summary>
    internal const string FixedHeader = "띄어쓰기 고친 주석(AI)";

    internal const string SheetName = "컬럼 주석";

    /// <summary>
    /// 열 이름이 패턴에 맞는가: <c>*</c> 는 아무 글자 여럿, <c>?</c> 는 한 글자, 그 밖(<c>_</c> 포함)은 글자 그대로, 대소문자 무시.
    /// <c>%</c> 도 <c>*</c> 처럼 받는다(SQL LIKE 에 익은 사람).
    /// </summary>
    public static bool Matches(string name, string pattern)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(pattern);
        return Glob(name.ToUpperInvariant(), 0, pattern.Trim().ToUpperInvariant().Replace('%', '*'), 0);
    }

    private static bool Glob(string s, int i, string p, int j)
    {
        while (j < p.Length)
        {
            var c = p[j];
            if (c == '*')
            {
                for (var k = i; k <= s.Length; k++)
                {
                    if (Glob(s, k, p, j + 1))
                    {
                        return true;
                    }
                }

                return false;
            }

            if (i >= s.Length || (c != '?' && c != s[i]))
            {
                return false;
            }

            i++;
            j++;
        }

        return i == s.Length;
    }

    public static bool IsExcluded(string column, IReadOnlyList<string> patterns) =>
        patterns.Any(p => !string.IsNullOrWhiteSpace(p) && Matches(column, p));

    /// <summary>
    /// 목록을 만든다. 뺄 열을 거른 뒤, <paramref name="merge"/> 면 (열 이름, 주석)으로 묶어 열 이름·주석 순으로, 아니면 받은 순서(테이블마다 열 순서)대로 한 줄씩.
    /// 주석은 앞뒤 공백을 떼고, 빈 주석은 null 이다. 소유자가 둘 이상이면 테이블을 <c>OWNER.TABLE</c> 로 적는다.
    /// </summary>
    public static IReadOnlyList<ColumnCommentRow> Build(IEnumerable<ColumnCommentSource> columns, IReadOnlyList<string> exclude, bool merge)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(exclude);
        var kept = columns.Where(c => !IsExcluded(c.Column, exclude)).ToList();
        var qualify = kept.Select(c => c.Owner).Distinct(StringComparer.Ordinal).Count() > 1;
        string TableName(ColumnCommentSource c) => qualify ? c.Owner + "." + c.Table : c.Table;

        if (!merge)
        {
            return [.. kept.Select(c => new ColumnCommentRow(c.Column, Clean(c.Comment), [TableName(c)]))];
        }

        return [.. kept
            .GroupBy(c => (c.Column, Comment: Clean(c.Comment)))
            .OrderBy(g => g.Key.Column, StringComparer.Ordinal)
            .ThenBy(g => g.Key.Comment ?? string.Empty, StringComparer.Ordinal)
            .Select(g => new ColumnCommentRow(g.Key.Column, g.Key.Comment,
                [.. g.Select(TableName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)]))];
    }

    /// <summary>목록에 나오는 서로 다른 주석(빈 주석 빼고), 글자 순.</summary>
    public static IReadOnlyList<string> DistinctComments(IEnumerable<ColumnCommentRow> rows) =>
        [.. rows.Select(r => r.Comment).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>두 글이 공백(띄어쓰기·줄바꿈)만 다른가. 같은 글도 참이다.</summary>
    public static bool IsSpacingOnly(string original, string fixedText)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(fixedText);
        return string.Equals(Squeeze(original), Squeeze(fixedText), StringComparison.Ordinal);
    }

    /// <summary>
    /// 띄어쓰기 고침을 검사한다: 목록에 있는 주석이고 공백만 다를 때만 받는다. 고친 글은 앞뒤 공백을 떼고 공백 여럿을 하나로 줄인다.
    /// 원래와 같은 글(고칠 것 없음)은 받지 않고 버린다. 같은 주석을 두 번 주면 나중 것.
    /// </summary>
    public static ColumnCommentFixes CheckFixes(IEnumerable<(string Comment, string Fixed)> fixes, IReadOnlyCollection<string> known)
    {
        ArgumentNullException.ThrowIfNull(fixes);
        ArgumentNullException.ThrowIfNull(known);
        var set = known as IReadOnlySet<string> ?? known.ToHashSet(StringComparer.Ordinal);
        var accepted = new Dictionary<string, string>(StringComparer.Ordinal);
        var unknown = new List<string>();
        var changed = new List<string>();
        foreach (var (comment, raw) in fixes)
        {
            var original = Clean(comment);
            if (original is null || !set.Contains(original))
            {
                unknown.Add(comment);
                continue;
            }

            var fixedText = OneSpace(raw);
            if (!IsSpacingOnly(original, fixedText))
            {
                changed.Add(original);
                continue;
            }

            if (!string.Equals(original, fixedText, StringComparison.Ordinal))
            {
                accepted[original] = fixedText;
            }
            else
            {
                accepted.Remove(original);
            }
        }

        return new ColumnCommentFixes(accepted, unknown, changed);
    }

    /// <summary>받은 고침을 줄마다 <see cref="ColumnCommentRow.FixedComment"/> 에 넣는다(고침이 없는 줄은 null).</summary>
    public static IReadOnlyList<ColumnCommentRow> ApplyFixes(IEnumerable<ColumnCommentRow> rows, IReadOnlyDictionary<string, string> fixes) =>
        [.. rows.Select(r => r with { FixedComment = r.Comment is { } c && fixes.TryGetValue(c, out var f) ? f : null })];

    /// <summary>
    /// 파일로 쓴다: xlsx(시트 하나)·Markdown·HTML. <paramref name="withFixes"/> 면 「띄어쓰기 고친 주석(AI)」 열을 주석 다음에 넣는다.
    /// 압축·XML 은 CPU 일이라 풀 스레드에서 한다.
    /// </summary>
    public static Task WriteAsync(IReadOnlyList<ColumnCommentRow> rows, TableSpecFormat format, bool withFixes, string title, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(destination);
        ct.ThrowIfCancellationRequested();
        return Task.Run(() => Write(rows, format, withFixes, title, destination), ct);
    }

    internal static string[] HeaderRow(bool withFixes) =>
        withFixes ? [Headers[0], Headers[1], Headers[2], FixedHeader, Headers[3], Headers[4]] : Headers;

    internal static string[] Cells(ColumnCommentRow row, int no, bool withFixes)
    {
        var count = row.Tables.Count.ToString(CultureInfo.InvariantCulture);
        var tables = string.Join(", ", row.Tables);
        var number = no.ToString(CultureInfo.InvariantCulture);
        return withFixes
            ? [number, row.Column, row.Comment ?? string.Empty, row.FixedComment ?? string.Empty, count, tables]
            : [number, row.Column, row.Comment ?? string.Empty, count, tables];
    }

    private static void Write(IReadOnlyList<ColumnCommentRow> rows, TableSpecFormat format, bool withFixes, string title, Stream destination)
    {
        switch (format)
        {
            case TableSpecFormat.Xlsx:
                WriteXlsx(rows, withFixes, destination);
                break;
            case TableSpecFormat.Markdown:
                WriteText(destination, Markdown(rows, withFixes, title));
                break;
            case TableSpecFormat.Html:
                WriteText(destination, Html(rows, withFixes, title));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static void WriteXlsx(IReadOnlyList<ColumnCommentRow> rows, bool withFixes, Stream destination)
    {
        var headers = HeaderRow(withFixes);
        var countColumn = Array.IndexOf(headers, Headers[3]);
        var columns = headers.Select((h, i) => new ResultColumn(i, h, i == 0 || i == countColumn ? "NUMBER" : "VARCHAR2",
            i == 0 || i == countColumn ? ColumnDataKind.Number : ColumnDataKind.Text)).ToList();
        using var writer = TransferWriters.Create(new ExportOptions(TransferFormat.Xlsx) { SheetName = SheetName }, destination);
        writer.Begin(columns);
        for (var i = 0; i < rows.Count; i++)
        {
            writer.WriteRow([.. Cells(rows[i], i + 1, withFixes).Select((text, n) => n == 0 || n == countColumn ? (object?)long.Parse(text, CultureInfo.InvariantCulture) : text)]);
        }

        writer.Finish();
    }

    internal static string Markdown(IReadOnlyList<ColumnCommentRow> rows, bool withFixes, string title)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(TableSpecWriter.MdText(title)).Append("\n\n");
        var headers = HeaderRow(withFixes);
        sb.Append("| ").Append(string.Join(" | ", headers)).Append(" |\n");
        sb.Append('|').Append(string.Concat(Enumerable.Repeat(" --- |", headers.Length))).Append('\n');
        for (var i = 0; i < rows.Count; i++)
        {
            sb.Append("| ").Append(string.Join(" | ", Cells(rows[i], i + 1, withFixes).Select(TableSpecWriter.MdText))).Append(" |\n");
        }

        return sb.ToString();
    }

    internal static string Html(IReadOnlyList<ColumnCommentRow> rows, bool withFixes, string title)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html>\n<html lang=\"ko\">\n<head>\n<meta charset=\"utf-8\">\n");
        sb.Append("<title>").Append(H(title)).Append("</title>\n");
        sb.Append("<style>\nbody{font-family:-apple-system,'Malgun Gothic',sans-serif;margin:24px;color:#222}\n");
        sb.Append("table{border-collapse:collapse;margin:8px 0 20px}\nth,td{border:1px solid #bbb;padding:4px 10px;text-align:left;vertical-align:top}\nth{background:#eef2f7}\n</style>\n");
        sb.Append("</head>\n<body>\n<h1>").Append(H(title)).Append("</h1>\n<table>\n<tr>");
        foreach (var h in HeaderRow(withFixes))
        {
            sb.Append("<th>").Append(H(h)).Append("</th>");
        }

        sb.Append("</tr>\n");
        for (var i = 0; i < rows.Count; i++)
        {
            sb.Append("<tr>");
            foreach (var cell in Cells(rows[i], i + 1, withFixes))
            {
                sb.Append("<td>").Append(H(cell)).Append("</td>");
            }

            sb.Append("</tr>\n");
        }

        sb.Append("</table>\n</body>\n</html>\n");
        return sb.ToString();
    }

    private static void WriteText(Stream destination, string text)
    {
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        destination.Write(bytes, 0, bytes.Length);
    }

    private static string H(string text) => WebUtility.HtmlEncode(text);

    private static string? Clean(string? comment) => string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();

    private static string Squeeze(string text) => string.Concat(text.Where(c => !char.IsWhiteSpace(c)));

    private static string OneSpace(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
