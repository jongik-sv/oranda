using System.Globalization;
using System.Text;
using Oranda.Core.Metadata;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>레이아웃 쪽을 쓴 결과.</summary>
/// <param name="Written">새로 쓰거나 바뀐 쪽 수.</param>
/// <param name="Unchanged">그대로인 쪽 수.</param>
public sealed record TableLayoutWrite(int Written, int Unchanged);

/// <summary>
/// DB 사전에서 읽은 테이블·뷰를 개인 SQL 위키의 레이아웃 쪽(<c>schema/&lt;테이블&gt;.md</c>)으로 쓴다(설계 2026-12-16 결정 7·10).
/// Oranda 가 만들고 다시 만들면 덮어쓰는 쪽이라 AI 메모(<c>tables/</c>)와 나눈다. 기본값·체크 조건·함수 인덱스 식처럼 값이 들 수 있는 것은 적지 않는다.
/// </summary>
public static class TableLayoutPages
{
    /// <summary>레이아웃 폴더.</summary>
    public const string Folder = "schema";

    /// <summary>레이아웃 목록 파일. <c>index.md</c> 로 두면 위키 붙이기가 또 하나의 목차로 본다.</summary>
    public const string ListFile = "_tables.md";

    private const string ExpressionColumn = "(식)";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>쪽 하나의 글.</summary>
    public static string Render(TableInfo table, string db)
    {
        ArgumentNullException.ThrowIfNull(table);
        var name = table.Table.Name;
        var keys = table.Constraints.Where(c => c.Kind != ConstraintKind.Check).ToList();
        var sb = new StringBuilder();
        sb.Append("---\n");
        sb.Append("owner: ").Append(Line(table.Table.Owner)).Append('\n');
        sb.Append("table: ").Append(Line(name)).Append('\n');
        sb.Append("db: ").Append(Line(db)).Append('\n');
        sb.Append("generated: oranda\n");
        sb.Append("---\n\n");
        sb.Append("# ").Append(Line(name));
        if (Line(table.Comment) is { Length: > 0 } comment)
        {
            sb.Append(" — ").Append(comment);
        }

        sb.Append("\n\nOranda 가 DB 사전에서 읽어 만든 레이아웃이다. 다시 만들면 덮어쓰므로 고치지 않는다. 메모는 `tables/` 에 적는다.\n\n");
        sb.Append("## 컬럼\n\n| 컬럼 | 타입 | NULL | 키 | 설명 |\n|---|---|---|---|---|\n");
        foreach (var column in table.Columns.OrderBy(c => c.Position))
        {
            var marks = keys.Where(k => k.Columns.Contains(column.Name, StringComparer.Ordinal)).Select(Mark).Distinct(StringComparer.Ordinal);
            sb.Append("| ").Append(Cell(column.Name))
                .Append(" | ").Append(Cell(FormatType(column)))
                .Append(" | ").Append(column.IsNullable ? "Y" : "N")
                .Append(" | ").Append(string.Join(' ', marks))
                .Append(" | ").Append(Cell(column.Comment)).Append(" |\n");
        }

        if (keys.Count > 0)
        {
            sb.Append("\n## 키\n\n");
            foreach (var key in keys.OrderBy(k => k.Kind).ThenBy(k => k.Name, StringComparer.Ordinal))
            {
                sb.Append("- ").Append(Mark(key)).Append(' ').Append(Line(key.Name)).Append(" (").Append(Columns(key.Columns)).Append(')');
                if (key.ReferencedTable is { } parent)
                {
                    sb.Append(" → ").Append(Line(parent.Owner)).Append('.').Append(Line(parent.Name));
                    if (key.ReferencedColumns.Count > 0)
                    {
                        sb.Append(" (").Append(Columns(key.ReferencedColumns)).Append(')');
                    }
                }

                sb.Append('\n');
            }
        }

        if (table.Indexes.Count > 0)
        {
            sb.Append("\n## 인덱스\n\n");
            foreach (var index in table.Indexes.OrderBy(i => i.Name, StringComparer.Ordinal))
            {
                sb.Append("- ").Append(Line(index.Name)).Append(" (").Append(Columns(IndexColumns(index))).Append(')')
                    .Append(index.IsUnique ? " UNIQUE" : "").Append('\n');
            }
        }

        return sb.ToString();
    }

    /// <summary>열 타입(<c>VARCHAR2(10)</c>·<c>NUMBER(7,2)</c>).</summary>
    public static string FormatType(ColumnInfo c)
    {
        ArgumentNullException.ThrowIfNull(c);
        if (c.DataType.Contains('(', StringComparison.Ordinal))
        {
            return c.DataType; // INTERVAL DAY(2) TO SECOND(6) 처럼 이름에 이미 정밀도가 있다
        }

        if (c.Precision is { } p)
        {
            return c.Scale is { } s and not 0
                ? string.Create(CultureInfo.InvariantCulture, $"{c.DataType}({p},{s})")
                : string.Create(CultureInfo.InvariantCulture, $"{c.DataType}({p})");
        }

        return c.Length is { } l and > 0 && (c.DataType.Contains("CHAR", StringComparison.Ordinal) || c.DataType == "RAW")
            ? string.Create(CultureInfo.InvariantCulture, $"{c.DataType}({l})")
            : c.DataType;
    }

    /// <summary>
    /// 쪽들과 목록(<see cref="ListFile"/>)을 쓰고, <c>index.md</c> 의 「## 테이블」 에 목록으로 가는 줄이 없으면 한 줄 더한다.
    /// 같은 이름의 다른 소유자 테이블은 <c>&lt;소유자&gt;.&lt;테이블&gt;.md</c> 로 쓴다. 글이 같으면 쓰지 않는다(git 기록이 늘지 않게).
    /// </summary>
    public static TableLayoutWrite Write(string sqlFolder, IReadOnlyList<TableInfo> tables, string db)
    {
        ArgumentNullException.ThrowIfNull(tables);
        if (tables.Count == 0)
        {
            return new TableLayoutWrite(0, 0);
        }

        var folder = Path.Combine(sqlFolder, Folder);
        Directory.CreateDirectory(folder);
        var written = 0;
        foreach (var table in tables)
        {
            if (WriteIfChanged(Path.Combine(folder, FileName(folder, table.Table)), Render(table, db)))
            {
                written++;
            }
        }

        WriteIfChanged(Path.Combine(folder, ListFile), RenderList(folder));
        LinkFromIndex(Path.Combine(sqlFolder, SqlWikiLayout.IndexFile));
        return new TableLayoutWrite(written, tables.Count - written);
    }

    /// <summary>이 테이블의 파일 이름: 비었거나 같은 테이블의 쪽인 첫 이름.</summary>
    private static string FileName(string folder, DbObjectRef table)
    {
        var name = Safe(table.Name);
        foreach (var candidate in new[] { name, Safe(table.Owner) + "." + name })
        {
            if (Fits(candidate))
            {
                return candidate + ".md";
            }
        }

        for (var n = 2; ; n++) // 따옴표 이름이 대소문자만 다르거나 바꾼 글자가 겹칠 때
        {
            var candidate = string.Create(CultureInfo.InvariantCulture, $"{Safe(table.Owner)}.{name}-{n}");
            if (Fits(candidate))
            {
                return candidate + ".md";
            }
        }

        bool Fits(string stem)
        {
            var path = Path.Combine(folder, stem + ".md");
            return !File.Exists(path) || (ReadHeader(path) is { } h && h.Owner == Line(table.Owner) && h.Table == Line(table.Name));
        }
    }

    private static string RenderList(string folder)
    {
        var sb = new StringBuilder("# 테이블 레이아웃\n\nOranda 가 DB 사전에서 읽어 만든 목록이다. 고치지 않는다.\n\n");
        foreach (var path in Directory.EnumerateFiles(folder, "*.md").OrderBy(p => Path.GetFileName(p), StringComparer.Ordinal))
        {
            if (string.Equals(Path.GetFileName(path), ListFile, StringComparison.OrdinalIgnoreCase) || ReadHeader(path) is not { } header)
            {
                continue;
            }

            var stem = Path.GetFileNameWithoutExtension(path);
            sb.Append("- [[").Append(Folder).Append('/').Append(stem).Append("]] ").Append(header.Title).Append(" · ").Append(header.Owner).Append('\n');
        }

        return sb.ToString();
    }

    private static void LinkFromIndex(string index)
    {
        if (!File.Exists(index))
        {
            return; // 사용자가 지웠으면 만들지 않는다
        }

        var text = File.ReadAllText(index);
        var link = Folder + "/" + Path.GetFileNameWithoutExtension(ListFile);
        if (text.Contains(link, StringComparison.Ordinal))
        {
            return;
        }

        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var line = "- [[" + link + "]] 컬럼·타입·키 레이아웃(Oranda 가 DB 에서 읽음)";
        var lines = text.Split(newline).ToList();
        var section = lines.FindIndex(l => l.Trim() == "## 테이블");
        if (section < 0)
        {
            var tail = text.Length == 0 || text.EndsWith('\n') ? "" : newline;
            File.WriteAllText(index, text + tail + newline + "## 테이블" + newline + newline + line + newline, Utf8NoBom);
            return;
        }

        var at = section + 1;
        while (at < lines.Count && lines[at].Trim().Length == 0)
        {
            at++;
        }

        if (at < lines.Count && lines[at].Trim() == "(아직 없음)")
        {
            lines[at] = line;
        }
        else if (at == section + 1)
        {
            lines.InsertRange(at, ["", line, ""]);
        }
        else
        {
            lines.Insert(at, line);
            if (at + 1 < lines.Count && lines[at + 1].StartsWith('#'))
            {
                lines.Insert(at + 1, "");
            }
        }

        File.WriteAllText(index, string.Join(newline, lines), Utf8NoBom);
    }

    private static bool WriteIfChanged(string path, string text)
    {
        if (File.Exists(path) && File.ReadAllText(path) == text)
        {
            return false;
        }

        File.WriteAllText(path, text, Utf8NoBom);
        return true;
    }

    private static (string Owner, string Table, string Title)? ReadHeader(string path)
    {
        string? owner = null;
        string? table = null;
        foreach (var line in File.ReadLines(path).Take(20))
        {
            if (line.StartsWith("owner: ", StringComparison.Ordinal))
            {
                owner ??= line[7..];
            }
            else if (line.StartsWith("table: ", StringComparison.Ordinal))
            {
                table ??= line[7..];
            }
            else if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                return owner is null || table is null ? null : (owner, table, line[2..]);
            }
        }

        return null;
    }

    private static IEnumerable<string> IndexColumns(IndexInfo index) =>
        index.Columns.Select((c, i) => i < index.Expressions.Count && index.Expressions[i] is not null ? ExpressionColumn : c);

    private static string Columns(IEnumerable<string> columns) => string.Join(", ", columns.Select(Line));

    private static string Mark(ConstraintInfo key) => key.Kind switch
    {
        ConstraintKind.PrimaryKey => "PK",
        ConstraintKind.Unique => "UK",
        _ => "FK",
    };

    /// <summary>한 줄로(줄바꿈·이어진 공백은 하나로).</summary>
    private static string Line(string? text) => string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Cell(string? text) => Line(text).Replace("|", "\\|", StringComparison.Ordinal);

    private static string Safe(string name) => QuerySlug.Make(name, 128);
}
