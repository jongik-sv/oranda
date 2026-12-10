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
}

/// <summary>위키 답에서 꺼낸 것.</summary>
/// <param name="Kind">종류.</param>
/// <param name="Sql">꺼낸 SQL(끝의 <c>;</c>·<c>/</c> 를 뺀 문장). <see cref="WikiAnswerKind.MultipleStatements"/> 이면 블록 글 전체, 그 밖에 SQL 이 없으면 null.</param>
public sealed record WikiAnswerResult(WikiAnswerKind Kind, string? Sql);

/// <summary>위키 답에서 SQL 을 꺼내고 검사한다(설계 §6). <c>```sql oranda</c> 블록을 먼저, 없으면 마지막 <c>```sql</c> 블록을 쓴다.</summary>
public static partial class WikiAnswer
{
    public static WikiAnswerResult Read(string? answer)
    {
        var text = answer ?? string.Empty;
        string? oranda = null;
        string? lastSql = null;
        foreach (Match match in FenceRegex().Matches(text))
        {
            var info = match.Groups["info"].Value.Trim();
            var body = match.Groups["body"].Value;
            var words = info.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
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
        if (block is null)
        {
            return new WikiAnswerResult(EndsWithQuestion(text) ? WikiAnswerKind.Question : WikiAnswerKind.NoSql, null);
        }

        var statements = StatementSplitter.Split(block, SplitOptions.Default)
            .Where(s => !string.IsNullOrWhiteSpace(s.Text))
            .ToList();
        return statements.Count switch
        {
            0 => new WikiAnswerResult(WikiAnswerKind.NoSql, null),
            1 => new WikiAnswerResult(statements[0].Kind == StatementKind.Query ? WikiAnswerKind.Query : WikiAnswerKind.Write, statements[0].Text.Trim()),
            _ => new WikiAnswerResult(WikiAnswerKind.MultipleStatements, block.Trim()),
        };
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
