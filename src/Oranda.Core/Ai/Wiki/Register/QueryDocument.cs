using System.Globalization;
using System.Text;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>등록 쿼리의 바인드 변수.</summary>
public sealed record QueryBind(string Name, string Type);

/// <summary>등록 쿼리의 검토 상태.</summary>
public enum QueryStatus
{
    /// <summary>내 쿼리(<c>personal</c>).</summary>
    Personal,

    /// <summary>검토 필요(<c>pending-review</c>).</summary>
    PendingReview,

    /// <summary>팀에 올렸다(<c>shared</c>).</summary>
    Shared,

    /// <summary>팀 저장소에 합쳐졌다(<c>merged</c>).</summary>
    Merged,
}

/// <summary>등록 파일 하나가 담는 값.</summary>
public sealed record QueryDocument(
    string Question,
    string? Description,
    string Module,
    IReadOnlyList<string> Tables,
    IReadOnlyList<QueryBind> Binds,
    IReadOnlyList<string> Concepts,
    string Author,
    DateOnly Created,
    string Source,
    string Db,
    QueryStatus Status,
    string Sql,
    string? TeamPath = null);

/// <summary>등록 파일(YAML 앞머리 + 마크다운 본문) 읽기·쓰기. 정해진 모양만 다루는 손으로 쓴 구현이다.</summary>
public static class QueryDocumentFormat
{
    private const string Fence = "```";
    private const string RelatedPrefix = "관련: ";

    /// <summary>등록 파일 문자열(LF)을 만든다.</summary>
    public static string Write(QueryDocument d)
    {
        var sb = new StringBuilder();
        sb.Append("---\n");
        sb.Append("question: ").Append(Scalar(d.Question)).Append('\n');
        sb.Append("module: ").Append(Scalar(d.Module)).Append('\n');
        sb.Append("tables: ").Append(FlowList(d.Tables)).Append('\n');
        if (d.Binds.Count == 0) sb.Append("binds: []\n");
        else
        {
            sb.Append("binds:\n");
            foreach (var b in d.Binds)
                sb.Append("  - { name: ").Append(Scalar(b.Name)).Append(", type: ").Append(Scalar(b.Type)).Append(" }\n");
        }

        if (d.Concepts.Count > 0) sb.Append("concepts: ").Append(FlowList(d.Concepts)).Append('\n');
        sb.Append("author: ").Append(Scalar(d.Author)).Append('\n');
        sb.Append("created: ").Append(d.Created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
        sb.Append("source: ").Append(Scalar(d.Source)).Append('\n');
        sb.Append("db: ").Append(Scalar(d.Db)).Append('\n');
        sb.Append("status: ").Append(StatusText(d.Status)).Append('\n');
        if (!string.IsNullOrEmpty(d.TeamPath)) sb.Append("team: ").Append(Scalar(d.TeamPath)).Append('\n');
        sb.Append("---\n\n");
        sb.Append("# ").Append(OneLine(d.Question)).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(d.Description)) sb.Append(Lf(d.Description.Trim())).Append("\n\n");
        if (d.Concepts.Count > 0)
            sb.Append(RelatedPrefix).Append(string.Join(" · ", d.Concepts.Select(c => $"[[{c}]]"))).Append("\n\n");
        sb.Append(Fence).Append("sql\n").Append(Lf(d.Sql).TrimEnd('\n')).Append('\n').Append(Fence).Append('\n');
        return sb.ToString();
    }

    /// <summary>읽는다. 앞머리나 <c>sql</c> 블록이 없거나 필수 값이 틀리면 null.</summary>
    public static QueryDocument? Read(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var lines = Lf(text).Split('\n');
        if (lines.Length == 0 || lines[0].TrimEnd() != "---") return null;
        var end = Array.FindIndex(lines, 1, l => l.TrimEnd() == "---");
        if (end < 0) return null;

        string? question = null, module = null, author = null, source = null, db = null, statusText = null, teamPath = null;
        DateOnly? created = null;
        var tables = new List<string>();
        var concepts = new List<string>();
        var binds = new List<QueryBind>();
        for (var i = 1; i < end; i++)
        {
            var line = lines[i];
            var colon = line.IndexOf(':');
            if (colon <= 0 || char.IsWhiteSpace(line[0])) continue;
            var key = line[..colon];
            var value = line[(colon + 1)..].Trim();
            switch (key)
            {
                case "question": question = ParseScalar(value); break;
                case "module": module = ParseScalar(value); break;
                case "author": author = ParseScalar(value); break;
                case "source": source = ParseScalar(value); break;
                case "db": db = ParseScalar(value); break;
                case "status": statusText = ParseScalar(value); break;
                case "team": teamPath = ParseScalar(value); break;
                case "created":
                    if (DateOnly.TryParseExact(ParseScalar(value), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var c)) created = c;
                    break;
                case "tables": tables = ParseFlowList(value); break;
                case "concepts": concepts = ParseFlowList(value); break;
                case "binds":
                    while (i + 1 < end && lines[i + 1].TrimStart().StartsWith("- {", StringComparison.Ordinal))
                    {
                        var bind = ParseBind(lines[++i]);
                        if (bind is null) return null;
                        binds.Add(bind);
                    }

                    break;
            }
        }

        if (question is null || module is null || author is null || source is null || db is null || created is null) return null;
        QueryStatus status;
        switch (statusText)
        {
            case "personal": status = QueryStatus.Personal; break;
            case "pending-review": status = QueryStatus.PendingReview; break;
            case "shared": status = QueryStatus.Shared; break;
            case "merged": status = QueryStatus.Merged; break;
            default: return null;
        }

        var open = Array.FindIndex(lines, end + 1, l => l.TrimEnd() == Fence + "sql");
        if (open < 0) return null;
        var close = Array.FindLastIndex(lines, l => l.TrimEnd() == Fence);
        if (close <= open) return null;
        var sql = string.Join("\n", lines[(open + 1)..close]);
        if (string.IsNullOrWhiteSpace(sql)) return null;

        // 제목(# …) 과 SQL 블록 사이: 설명 + 관련 줄.
        var bodyStart = end + 1;
        while (bodyStart < open && lines[bodyStart].Trim().Length == 0) bodyStart++;
        if (bodyStart < open && lines[bodyStart].StartsWith("# ", StringComparison.Ordinal)) bodyStart++;
        var middle = lines[bodyStart..open].ToList();
        if (middle.FindLastIndex(l => l.Trim().Length > 0) is var last and >= 0
            && middle[last].StartsWith(RelatedPrefix + "[[", StringComparison.Ordinal))
            middle.RemoveAt(last);
        var description = string.Join("\n", middle).Trim();
        return new QueryDocument(question, description.Length == 0 ? null : description, module, tables, binds, concepts,
            author, created.Value, source, db, status, sql, string.IsNullOrEmpty(teamPath) ? null : teamPath);
    }

    private static string StatusText(QueryStatus status) => status switch
    {
        QueryStatus.PendingReview => "pending-review",
        QueryStatus.Shared => "shared",
        QueryStatus.Merged => "merged",
        _ => "personal",
    };

    /// <summary>같은 SQL 인지 가르는 열쇠. 앞뒤 공백·끝 <c>;</c> 제거, 연속 공백 하나로, 따옴표 밖만 대문자.</summary>
    public static string SqlKey(string sql)
    {
        var s = (sql ?? "").Trim();
        while (s.EndsWith(';')) s = s[..^1].TrimEnd();
        var sb = new StringBuilder();
        char quote = '\0';
        var space = false;
        foreach (var ch in s)
        {
            if (quote != '\0')
            {
                sb.Append(ch);
                if (ch == quote) quote = '\0';
                continue;
            }

            if (char.IsWhiteSpace(ch)) { space = true; continue; }
            if (space) { sb.Append(' '); space = false; }
            if (ch is '\'' or '"') { quote = ch; sb.Append(ch); }
            else sb.Append(char.ToUpperInvariant(ch));
        }

        return sb.ToString();
    }

    private static string Lf(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    private static string OneLine(string s) => string.Join(' ', Lf(s).Split('\n', StringSplitOptions.RemoveEmptyEntries)).Trim();

    /// <summary>YAML 이 글이 아닌 값(참·거짓·null·숫자)으로 읽는 낱말. 대소문자를 가리지 않는다.</summary>
    private static readonly HashSet<string> YamlWords = new(StringComparer.OrdinalIgnoreCase) { "true", "false", "null", "yes", "no", "on", "off", "~" };

    /// <summary>
    /// 따옴표가 있어야 하는 값: 비었거나 앞뒤 공백, 특수 글자, 목록·지시자로 시작(<c>- </c>·<c>?</c>·<c>@</c>·<c>`</c>),
    /// YAML 이 참·거짓·null 로 읽는 낱말, 숫자로 읽히는 글(<c>01</c>·<c>1.5</c>·<c>0x1F</c>·<c>.inf</c>).
    /// </summary>
    private static bool NeedsQuote(string s)
    {
        if (s.Length == 0 || s != s.Trim()) return true;
        foreach (var ch in s)
            if (":#[]{},&*!|>'\"%".Contains(ch) || char.IsControl(ch) || ch == '\\') return true;
        if (s.StartsWith("- ", StringComparison.Ordinal) || s[0] is '?' or '@' or '`') return true;
        return YamlWords.Contains(s) || LooksNumeric(s);
    }

    private static bool LooksNumeric(string s)
    {
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return true;
        var body = s.TrimStart('+', '-');
        if (body.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || body.StartsWith("0o", StringComparison.OrdinalIgnoreCase)) return body.Length > 2;
        return body.Equals(".inf", StringComparison.OrdinalIgnoreCase) || body.Equals(".nan", StringComparison.OrdinalIgnoreCase);
    }

    private static string Scalar(string s)
    {
        if (!NeedsQuote(s)) return s;
        var sb = new StringBuilder("\"");
        foreach (var ch in s)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default: sb.Append(ch); break;
            }
        }

        return sb.Append('"').ToString();
    }

    private static string FlowList(IReadOnlyList<string> items) => "[" + string.Join(", ", items.Select(Scalar)) + "]";

    private static string ParseScalar(string v)
    {
        v = v.Trim();
        if (v.Length < 2 || v[0] != '"' || v[^1] != '"') return v;
        var sb = new StringBuilder();
        for (var i = 1; i < v.Length - 1; i++)
        {
            var ch = v[i];
            if (ch != '\\' || i + 1 >= v.Length - 1) { sb.Append(ch); continue; }
            var next = v[++i];
            sb.Append(next switch { 'n' => '\n', 'r' => '\r', 't' => '\t', _ => next });
        }

        return sb.ToString();
    }

    /// <summary>따옴표 밖의 <paramref name="sep"/> 로 나눈다.</summary>
    private static List<string> SplitTop(string s, char sep)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        var inQuote = false;
        for (var i = 0; i < s.Length; i++)
        {
            var ch = s[i];
            if (inQuote)
            {
                sb.Append(ch);
                if (ch == '\\' && i + 1 < s.Length) sb.Append(s[++i]);
                else if (ch == '"') inQuote = false;
            }
            else if (ch == '"') { inQuote = true; sb.Append(ch); }
            else if (ch == sep) { parts.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }

        parts.Add(sb.ToString());
        return parts;
    }

    private static List<string> ParseFlowList(string v)
    {
        v = v.Trim();
        if (v.Length < 2 || v[0] != '[' || v[^1] != ']') return [];
        var inner = v[1..^1];
        if (inner.Trim().Length == 0) return [];
        return SplitTop(inner, ',').Select(ParseScalar).ToList();
    }

    private static QueryBind? ParseBind(string line)
    {
        var open = line.IndexOf('{');
        var close = line.LastIndexOf('}');
        if (open < 0 || close <= open) return null;
        string? name = null, type = null;
        foreach (var part in SplitTop(line[(open + 1)..close], ','))
        {
            var kv = SplitTop(part, ':');
            if (kv.Count < 2) continue;
            var key = kv[0].Trim();
            var value = ParseScalar(string.Join(":", kv.Skip(1)));
            if (key == "name") name = value;
            else if (key == "type") type = value;
        }

        return name is null || type is null ? null : new QueryBind(name, type);
    }
}
