using Oranda.Language.Lexing;

namespace Oranda.Language.Ai.Wiki.Register;

/// <summary>
/// SQL 의 코드 줄 수. 빈 줄과 주석만 있는 줄은 세지 않는다(힌트 <c>/*+ */</c> 는 코드). 여러 줄에 걸친 문자열·식별자는 걸친 줄을 모두 센다.
/// 자동 등록은 <see cref="ShortMax"/> 줄 이하의 짧은 쿼리를 분석하지 않는다.
/// </summary>
public static class SqlCodeLines
{
    /// <summary>이 줄 수 이하면 짧은 쿼리다.</summary>
    public const int ShortMax = 10;

    public static bool IsShort(string? sql) => Count(sql) <= ShortMax;

    public static int Count(string? sql)
    {
        var text = sql ?? "";
        if (text.Length == 0)
        {
            return 0;
        }

        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                starts.Add(i + 1);
            }
        }

        var code = new bool[starts.Count];
        foreach (var token in SqlLexer.Tokenize(text))
        {
            if (token.Kind == TokenKind.Comment || token.Length == 0)
            {
                continue;
            }

            var first = LineOf(token.Start);
            var last = LineOf(token.End - 1);
            for (var line = first; line <= last; line++)
            {
                code[line] = true;
            }
        }

        return code.Count(c => c);

        int LineOf(int at)
        {
            var found = starts.BinarySearch(at);
            return found >= 0 ? found : ~found - 1;
        }
    }
}
