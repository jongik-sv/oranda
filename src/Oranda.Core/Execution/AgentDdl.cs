using Oranda.Core.Connection;

namespace Oranda.Core.Execution;

/// <summary>
/// 외부 에이전트가 <c>run_ddl</c> 로 실행해도 되는 DDL 인가(D-073, 사용자 요청 2026-12-04: 운영이 아니면 DDL 을 부를 수 있게).
/// 정책 관문(<see cref="ExecutionPolicy"/>)과 처리자가 같은 함수를 쓴다. 순수 함수이고, 모르는 꼴은 거부한다.
/// <list type="bullet">
/// <item>접속: 운영이 아니다(개발·시험). 접속 읽기 전용은 정책 규칙 1 이 따로 막는다.</item>
/// <item>동사: CREATE·ALTER·DROP 의 TABLE·INDEX·VIEW·MATERIALIZED VIEW·SEQUENCE·(공용이 아닌) SYNONYM, 그리고 COMMENT ON·RENAME.</item>
/// <item>막는 것: GRANT·REVOKE·TRUNCATE·PURGE·FLASHBACK·AUDIT, ALTER SYSTEM·SESSION·DATABASE·USER 같은 관리 명령, PL/SQL 객체, DB 링크(<c>@</c>).</item>
/// </list>
/// </summary>
public static class AgentDdl
{
    private static readonly HashSet<string> Modifiers = new(StringComparer.Ordinal)
    {
        "OR", "REPLACE", "GLOBAL", "PRIVATE", "TEMPORARY", "UNIQUE", "BITMAP", "FORCE", "NO", "NOFORCE",
        "EDITIONABLE", "NONEDITIONABLE", "EDITIONING", "IMMUTABLE", "SHARDED", "DUPLICATED", "BLOCKCHAIN", "MULTIVALUE",
    };

    /// <summary>그 환경의 접속에서 에이전트 DDL 을 여는가: 운영이 아닐 때만.</summary>
    public static bool IsAllowedIn(ConnectionEnvironment environment) =>
        environment is ConnectionEnvironment.Development or ConnectionEnvironment.Test;

    /// <summary>문장이 허용 목록의 DDL 인가. 분류가 DDL 이 아니거나 불확실하면 거짓.</summary>
    public static bool IsAllowedStatement(SqlStatement stmt)
    {
        ArgumentNullException.ThrowIfNull(stmt);
        if (stmt.Kind != StatementKind.Ddl || stmt.IsClassificationUncertain)
        {
            return false;
        }

        return Scan(stmt.Text) is { } words && IsAllowed(words);
    }

    private static bool IsAllowed(List<string> words)
    {
        if (words.Count < 2)
        {
            return false;
        }

        switch (words[0])
        {
            case "COMMENT":
                return words[1] == "ON";
            case "RENAME":
                return true;
            case "CREATE":
            case "ALTER":
            case "DROP":
                // 행을 지우는 ALTER TABLE … TRUNCATE PARTITION 과 서버 프로그램을 부를 수 있는 외부 테이블은 뺀다.
                if ((words[0] == "ALTER" && words.Contains("TRUNCATE")) || HasExternalTable(words))
                {
                    return false;
                }

                var i = 1;
                while (words[0] == "CREATE" && i < words.Count && Modifiers.Contains(words[i]))
                {
                    i++;
                }

                return i < words.Count
                    && (words[i] is "TABLE" or "INDEX" or "VIEW" or "SEQUENCE" or "SYNONYM"
                        || (words[i] == "MATERIALIZED" && i + 1 < words.Count && words[i + 1] == "VIEW"));
            default:
                return false;
        }
    }

    private static bool HasExternalTable(List<string> words)
    {
        for (var i = 1; i < words.Count; i++)
        {
            if (words[i] == "EXTERNAL" && words[i - 1] == "ORGANIZATION")
            {
                return true;
            }
        }

        return words.Contains("PREPROCESSOR");
    }

    /// <summary>
    /// 주석·글자·따옴표 이름을 건너뛰며 앞쪽 낱말(대문자)을 모은다. 따옴표 이름은 빈 낱말로 둔다(예약어와 섞이지 않게).
    /// 건너뛴 자리 밖에 <c>@</c>(DB 링크)나 <c>;</c>(둘째 문장)가 있거나 주석·글자가 닫히지 않았으면 null.
    /// </summary>
    private static List<string>? Scan(string text)
    {
        var words = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '-' && next == '-')
            {
                var end = text.IndexOfAny(['\r', '\n'], i);
                i = end < 0 ? text.Length : end;
            }
            else if (c == '/' && next == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    return null;
                }

                i = end + 2;
            }
            else if (c == '\'')
            {
                var end = text.IndexOf('\'', i + 1);
                if (end < 0)
                {
                    return null;
                }

                i = end + 1;
            }
            else if (c == '"')
            {
                var end = text.IndexOf('"', i + 1);
                if (end < 0)
                {
                    return null;
                }

                words.Add(string.Empty);
                i = end + 1;
            }
            else if (char.IsLetter(c))
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '$' or '#'))
                {
                    i++;
                }

                var word = text[start..i].ToUpperInvariant();
                if (word is "Q" or "NQ" && i < text.Length && text[i] == '\'')
                {
                    if (i + 1 >= text.Length)
                    {
                        return null;
                    }

                    var close = text[i + 1] switch { '[' => ']', '(' => ')', '{' => '}', '<' => '>', var d => d };
                    var end = text.IndexOf(close + "'", i + 2, StringComparison.Ordinal);
                    if (end < 0)
                    {
                        return null;
                    }

                    i = end + 2;
                    continue;
                }

                words.Add(word);
            }
            else if (c is '@' or ';')
            {
                return null;
            }
            else
            {
                i++;
            }
        }

        return words;
    }
}
