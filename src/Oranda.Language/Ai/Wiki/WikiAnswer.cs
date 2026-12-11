using System.Text.Json;
using System.Text.RegularExpressions;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Language.Lexing;

namespace Oranda.Language.Ai.Wiki;

/// <summary>위키 답을 읽은 결과의 종류.</summary>
public enum WikiAnswerKind
{
    /// <summary>한 문장 조회(SELECT·WITH). 바로 넣는다.</summary>
    Query,

    /// <summary>한 문장인데 조회가 아니다(DML·DDL·PL/SQL 등). 넣기 전에 묻는다.</summary>
    Write,

    /// <summary>SQL 블록에 문장이 둘 이상이다. 넣지 않고 답만 보인다.</summary>
    MultipleStatements,

    /// <summary>SQL 블록이 없고 답이 질문으로 끝난다(되묻기). 대화창에 보이고 답을 받아 이어 실행한다.</summary>
    Question,

    /// <summary>SQL 블록이 없다(빈 블록 포함). 답만 보인다.</summary>
    NoSql,

    /// <summary>
    /// SQL 블록 없이 바인드 블록만 있다(앞 SQL 의 값만 바꾸는 이어 묻기, 설계 결정 13). 값은 직전 위키 탭에 넣는다.
    /// 답이 물음표로 끝나도 바인드 블록이 있으면 이것이다.
    /// </summary>
    BindsOnly,
}

/// <summary>위키 답에서 꺼낸 것.</summary>
/// <param name="Kind">종류.</param>
/// <param name="Sql">꺼낸 SQL(끝의 <c>;</c>·<c>/</c> 를 뺀 문장). <see cref="WikiAnswerKind.MultipleStatements"/> 이면 블록 글 전체, 그 밖에 SQL 이 없으면 null.</param>
public sealed record WikiAnswerResult(WikiAnswerKind Kind, string? Sql)
{
    /// <summary>
    /// 답의 <c>```binds oranda</c> 블록에서 읽은 바인드 값(이름 → 값 글자, 사용자 결정 2026-12-11). 이름은 꺼낸 문장에 쓰인 그대로(<c>:</c> 없이)이고,
    /// 그 문장에 실제로 나오는 이름만 담는다. 블록이 없거나 읽을 수 없으면 빈 사전. 한 문장(조회·쓰기)일 때만 채운다.
    /// </summary>
    public IReadOnlyDictionary<string, string> Binds { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>꺼낸 문장에 나온 바인드 이름(<c>:</c> 없이, 등장 순서). 한 문장이 아니면 빈 목록.</summary>
    public IReadOnlyList<string> BindNames { get; init; } = [];

    /// <summary>문장의 바인드 중 답이 값을 주지 않은 이름(등장 순서).</summary>
    public IReadOnlyList<string> MissingBinds => [.. BindNames.Where(n => !Binds.ContainsKey(n))];

    /// <summary>한 문장(조회·쓰기)일 때 그 문장의 분류(DML·DDL·PL/SQL 을 대화 안내에서 가른다). 그 밖에는 null.</summary>
    public StatementKind? StatementKind { get; init; }
}

/// <summary>
/// 위키 답에서 SQL 을 꺼내고 검사한다(설계 §6). <c>```sql oranda</c> 블록을 먼저, 없으면 마지막 <c>```sql</c> 블록을 쓴다.
/// 바인드 값은 <c>```binds oranda</c> 블록(JSON 객체, 이름 → 문자열 값)에서 읽는다. SQL 글의 바인드 변수는 그대로 두고 값으로 바꾸지 않는다.
/// </summary>
public static partial class WikiAnswer
{
    /// <summary>답을 읽는다.</summary>
    /// <param name="answer">위키 답 전체 글.</param>
    /// <param name="restoreSql">
    /// 고른 SQL 블록 글을 문장으로 나누기 전에 바꾸는 함수(가린 대화: 자리표시 → 원래 값, 사용자 문제 제보 2026-12-11). 자리표시(<c>:v1</c>)는 바인드처럼 읽히므로
    /// 나누기 전에 되돌려야 바인드 이름·값 없는 바인드·같은 SQL 비교가 진짜 SQL 을 본다. 바인드 블록의 값은 바꾸지 않는다(질문에서 온 값이다). null 이면 그대로.
    /// </param>
    public static WikiAnswerResult Read(string? answer, Func<string, string>? restoreSql = null)
    {
        var text = answer ?? string.Empty;
        string? oranda = null;
        string? lastSql = null;
        string? binds = null;
        foreach (Match match in FenceRegex().Matches(text))
        {
            var info = match.Groups["info"].Value.Trim();
            var body = match.Groups["body"].Value;
            var words = info.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0 && string.Equals(words[0], "binds", StringComparison.OrdinalIgnoreCase)
                && words.Skip(1).Any(w => string.Equals(w, "oranda", StringComparison.OrdinalIgnoreCase)))
            {
                binds = body; // 여럿이면 마지막 것
                continue;
            }

            if (words.Length == 0 || !string.Equals(words[0], "sql", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            lastSql = body;
            if (words.Skip(1).Any(w => string.Equals(w, "oranda", StringComparison.OrdinalIgnoreCase)))
            {
                oranda = body; // 같은 표시가 여럿이면 마지막 것
            }
        }

        var block = oranda ?? lastSql;
        if (block is not null && restoreSql is not null)
        {
            block = restoreSql(block);
        }

        if (block is null)
        {
            // 바인드 블록만 있다: 앞 SQL 의 값만 바꾼 이어 묻기의 답(이름은 넣을 탭이 거른다).
            if (ReadBinds(binds, null) is { Count: > 0 } only)
            {
                return new WikiAnswerResult(WikiAnswerKind.BindsOnly, null) { Binds = only };
            }

            return new WikiAnswerResult(EndsWithQuestion(text) ? WikiAnswerKind.Question : WikiAnswerKind.NoSql, null);
        }

        var statements = StatementSplitter.Split(block, SplitOptions.Default)
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .ToList();
        return statements.Count switch
        {
            0 => new WikiAnswerResult(WikiAnswerKind.NoSql, null),
            1 => new WikiAnswerResult(statements[0].Kind == StatementKind.Query ? WikiAnswerKind.Query : WikiAnswerKind.Write, WithSlash(block, WithLeadingComments(block, statements[0].Text.Trim())))
            {
                BindNames = statements[0].BindNames,
                Binds = ReadBinds(binds, statements[0].BindNames),
                StatementKind = statements[0].Kind,
            },
            _ => new WikiAnswerResult(WikiAnswerKind.MultipleStatements, block.Trim()),
        };
    }

    /// <summary>
    /// 문장 앞의 주석(출처 주석 <c>/* 출처 … */</c>, 사용자 결정 2026-12-11)을 문장 글에 붙여 둔다: 문장 나누기는 앞 주석을 문장 글에서 빼지만,
    /// 새 탭에는 위키가 쓴 그대로 넣는다. 문장 앞에 주석 말고 다른 것이 있으면 문장 글만.
    /// </summary>
    private static string WithLeadingComments(string block, string statement)
    {
        var at = block.IndexOf(statement, StringComparison.Ordinal);
        if (at <= 0)
        {
            return statement;
        }

        var prefix = block[..at];
        var tokens = SqlLexer.Tokenize(prefix);
        return tokens.Count > 0 && tokens.All(t => t.Kind == TokenKind.Comment)
            ? prefix.Trim() + "\n" + statement
            : statement;
    }

    /// <summary>
    /// PL/SQL 블록(패키지 본문·프로시저 등)이 단독 줄 <c>/</c> 로 끝나면 새 탭에도 그 <c>/</c> 를 남긴다(위키가 쓴 그대로: 탭에서 사람이 실행할 때 블록 끝 표지).
    /// 문장 나누기는 끝 표지를 문장 글에서 뺀다.
    /// </summary>
    private static string WithSlash(string block, string statement)
    {
        var lines = block.TrimEnd().Split('\n');
        return lines.Length > 1 && lines[^1].Trim() == "/" && !statement.TrimEnd().EndsWith('/') ? statement.TrimEnd() + "\n/" : statement;
    }

    /// <summary>
    /// 바인드 블록(JSON 객체)을 읽어 <paramref name="names"/> 에 있는 이름만 남긴다(null 이면 이름을 거르지 않고 모두, 이름은 앞 <c>:</c> 를 뗀 그대로). 이름은 대소문자를 가리지 않고 앞의 <c>:</c> 를 뗀다.
    /// JSON 이 아니거나 객체가 아니면 블록 전체를, 문자열이 아니거나 빈 값이면 그 항목만 버린다(값을 지어내지 않게 숫자도 받지 않는다).
    /// </summary>
    private static Dictionary<string, string> ReadBinds(string? block, IReadOnlyList<string>? names)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(block) || names is { Count: 0 })
        {
            return result;
        }

        try
        {
            using var json = JsonDocument.Parse(block);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
            {
                return result;
            }

            foreach (var property in json.RootElement.EnumerateObject())
            {
                var key = property.Name.Trim().TrimStart(':').Trim();
                if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { Length: > 0 } value || key.Length == 0
                    || (names is null ? key : names.FirstOrDefault(n => string.Equals(n, key, StringComparison.OrdinalIgnoreCase))) is not { } name)
                {
                    continue;
                }

                result[name] = value;
            }
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // 읽을 수 없는 블록은 버린다
        }

        return result;
    }

    // 마지막 빈 줄이 아닌 줄이 물음표로 끝나면 되묻기로 본다(한글·영문 물음표 모두).
    private static bool EndsWithQuestion(string text)
    {
        var last = text.TrimEnd().Split('\n').LastOrDefault()?.TrimEnd();
        return last is { Length: > 0 } && (last.EndsWith('?') || last.EndsWith('？'));
    }

    // 줄 맨 앞의 ``` 또는 ~~~ 로 여는 블록. 닫는 표지는 같은 문자 3개 이상.
    [GeneratedRegex(@"^[ \t]*(?<fence>`{3,}|~{3,})(?<info>[^\n`]*)\r?\n(?<body>.*?)^[ \t]*\k<fence>[ \t]*$", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex FenceRegex();
}
