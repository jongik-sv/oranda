using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Language.Ai.Wiki.Register;

/// <summary>채우기 프롬프트의 재료.</summary>
/// <param name="Sql">등록할 SQL. 호출자가 이미 값을 가린 글이다.</param>
/// <param name="Tables">SQL 에 쓰인 테이블 이름.</param>
/// <param name="Modules">고를 수 있는 모듈 목록.</param>
/// <param name="Db">DB 종류(<c>oracle</c>·<c>tibero</c>).</param>
/// <param name="MainWikiFolder">주 위키 폴더(사전·조인·코드값). 없으면 null.</param>
/// <param name="WikiQuestion">이 SQL 을 만들 때 위키에 한 질문. 없으면 null.</param>
public sealed record SqlFillInput(
    string Sql,
    IReadOnlyList<string> Tables,
    IReadOnlyList<string> Modules,
    string Db,
    string? MainWikiFolder,
    string? WikiQuestion);

/// <summary>채우기 답에서 읽은 값. 목록은 null 이 아니다.</summary>
public sealed record SqlFillResult(
    string? Question,
    string? Description,
    string? Module,
    IReadOnlyList<string> Concepts,
    IReadOnlyList<string> NewConcepts);

/// <summary>개인 SQL 위키의 넣기·채우기 프롬프트.</summary>
public static class SqlWikiPrompts
{
    /// <summary>넣기: <c>/sql-ingest</c> 스킬을 부른다. 경로는 공백에 나뉘지 않게 하나씩 큰따옴표로 감싼다.</summary>
    public static string Ingest(IReadOnlyList<string> queryRelativePaths) =>
        "/sql-ingest " + string.Join(' ', queryRelativePaths.Select(p => "\"" + p + "\"")) + "\n끝나면 한 줄로 무엇을 고쳤는지 답하라.";

    /// <summary>
    /// 위키 점검: ① 스킬 방식이면 <c>/sql-lint</c> 스킬을 부르고, ② index.md 방식이면 스킬이 없으므로 <c>sql-lint.SKILL.md</c> 틀(<see cref="SqlWikiScaffold.ReadTemplate"/>)의 본문(YAML 머리를 뺀 것)을 그대로 지시로 넣는다.
    /// 둘 다 보고만 하고 파일은 고치지 않는다(실행도 읽기 전용 도구로 돈다).
    /// </summary>
    public static string Lint(WikiMode mode) =>
        mode == WikiMode.Skill ? "/sql-lint 위키를 점검하고 보고만 한다. 파일은 고치지 않는다." : WithoutFrontmatter(SqlWikiScaffold.ReadTemplate("sql-lint.SKILL.md"));

    /// <summary>스킬 틀의 본문: 맨 앞 <c>---</c> … <c>---</c> 머리(YAML)를 빼고 앞 빈 줄을 지운다. 머리가 없으면 앞 빈 줄만 지운다.</summary>
    private static string WithoutFrontmatter(string text)
    {
        if (text.StartsWith("---\n", StringComparison.Ordinal))
        {
            var end = text.IndexOf("\n---\n", 4, StringComparison.Ordinal);
            if (end >= 0)
            {
                text = text[(end + 5)..];
            }
        }

        return text.TrimStart('\n');
    }

    /// <summary>채우기: 질문·설명·모듈·개념을 JSON 으로 답하게 한다.</summary>
    public static string Fill(SqlFillInput input)
    {
        var sb = new StringBuilder();
        sb.AppendLine("아래 SQL 의 메타데이터를 채워라. 파일을 고치지 마라(읽기만 한다).");
        sb.AppendLine("- question: 이 SQL 이 답하는 질문 한 줄");
        sb.AppendLine("- description: 업무 설명");
        sb.AppendLine("- module: 아래 모듈 목록 중 하나, 맞는 것이 없으면 null");
        sb.AppendLine("- concepts: 관련 개념(업무 용어)");
        sb.AppendLine("- newConcepts: 이 위키의 concepts/ 에 아직 없는 용어");
        sb.AppendLine();
        sb.AppendLine("근거를 찾는 순서:");
        if (!string.IsNullOrWhiteSpace(input.MainWikiFolder))
        {
            sb.AppendLine("1. 주 위키 폴더 " + input.MainWikiFolder + " 의 사전·조인·코드값");
            sb.AppendLine("2. 이 위키의 concepts/ 와 tables/");
        }
        else
        {
            sb.AppendLine("1. 이 위키의 concepts/ 와 tables/");
        }

        sb.AppendLine("근거가 없으면 지어내지 말고 null 로 둔다.");
        sb.AppendLine();
        sb.AppendLine("DB: " + input.Db);
        sb.AppendLine("테이블: " + (input.Tables.Count > 0 ? string.Join(", ", input.Tables) : "없음"));
        sb.AppendLine("모듈 목록: " + (input.Modules.Count > 0 ? string.Join(", ", input.Modules) : "없음"));
        if (!string.IsNullOrWhiteSpace(input.WikiQuestion))
        {
            sb.AppendLine("위키에 한 질문: " + input.WikiQuestion.Trim());
        }

        sb.AppendLine();
        sb.AppendLine("```sql");
        sb.AppendLine(input.Sql);
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("답은 아래 울타리 하나뿐이다(키: question, description, module, concepts, newConcepts).");
        sb.AppendLine("```" + SqlFillAnswer.Fence);
        sb.AppendLine("{\"question\":null,\"description\":null,\"module\":null,\"concepts\":[],\"newConcepts\":[]}");
        sb.AppendLine("```");
        return sb.ToString();
    }
}

/// <summary>채우기 답(울타리 안의 JSON)을 읽는다.</summary>
public static partial class SqlFillAnswer
{
    /// <summary>울타리 정보 글.</summary>
    public const string Fence = "json oranda-fill";

    const int MaxQuestion = 200;

    /// <summary>답을 읽는다. 울타리가 없거나 JSON 이 틀리면 null. 울타리가 여럿이면 마지막 것.</summary>
    public static SqlFillResult? Read(string? answer, IReadOnlyList<string> modules)
    {
        if (string.IsNullOrEmpty(answer))
        {
            return null;
        }

        string? body = null;
        foreach (Match m in FenceRegex().Matches(answer))
        {
            if (string.Equals(string.Join(' ', m.Groups["info"].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), Fence, StringComparison.OrdinalIgnoreCase))
            {
                body = m.Groups["body"].Value;
            }
        }

        if (body is null)
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var root = json.RootElement;
            var question = Str(root, "question");
            if (question is { Length: > MaxQuestion })
            {
                question = question[..MaxQuestion].Trim();
            }

            var module = Str(root, "module");
            if (module is not null && !modules.Contains(module, StringComparer.OrdinalIgnoreCase))
            {
                module = null;
            }

            return new SqlFillResult(question, Str(root, "description"), module, List(root, "concepts"), List(root, "newConcepts"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static string? Str(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var s = p.GetString()?.Trim();
        return string.IsNullOrEmpty(s) ? null : s;
    }

    static List<string> List(JsonElement root, string name)
    {
        var list = new List<string>();
        if (root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in p.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString()?.Trim() is { Length: > 0 } s && !list.Contains(s))
                {
                    list.Add(s);
                }
            }
        }

        return list;
    }

    [GeneratedRegex(@"^[ \t]*(?<fence>`{3,}|~{3,})(?<info>[^\n`]*)\r?\n(?<body>.*?)^[ \t]*\k<fence>[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex FenceRegex();
}
