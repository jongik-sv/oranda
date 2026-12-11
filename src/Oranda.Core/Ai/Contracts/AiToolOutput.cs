using System.Text.RegularExpressions;

namespace Oranda.Core.Ai.Contracts;

/// <summary>
/// 도구 결과 글의 발췌(<see cref="AiToolResult.Output"/>). 오류는 대개 끝에 나오므로 끝 쪽을 남긴다: 끝 <see cref="MaxLines"/> 줄, 그래도 길면 끝 <see cref="MaxChars"/> 자.
/// 사용자 문제 제보(2026-12-11): 위키 실행의 Bash 가 <c>ModuleNotFoundError</c>·<c>command not found</c> 로 실패했는데 화면에는 「실패 · 156 자」 만 보였다.
/// </summary>
public static partial class AiToolOutput
{
    /// <summary>남기는 줄 수.</summary>
    public const int MaxLines = 20;

    /// <summary>남기는 글자 수.</summary>
    public const int MaxChars = 2048;

    /// <summary>앞을 잘랐다는 표시(발췌 맨 앞 줄).</summary>
    public const string CutMark = "…";

    /// <summary>
    /// 끝 쪽 발췌: 줄바꿈을 <c>\n</c> 으로 맞추고 터미널 색 코드를 지운 뒤 끝 <see cref="MaxLines"/> 줄·<see cref="MaxChars"/> 자를 남긴다.
    /// 앞을 잘랐으면 맨 앞 줄에 <see cref="CutMark"/> 를 둔다. 빈 글(공백뿐)이면 null.
    /// </summary>
    public static string? Tail(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalized = AnsiEscape().Replace(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'), string.Empty).TrimEnd();
        if (normalized.Trim().Length == 0)
        {
            return null;
        }

        var cut = false;
        var lines = normalized.Split('\n');
        if (lines.Length > MaxLines)
        {
            normalized = string.Join('\n', lines[^MaxLines..]);
            cut = true;
        }

        if (normalized.Length > MaxChars)
        {
            normalized = normalized[^MaxChars..];
            var newline = normalized.IndexOf('\n', StringComparison.Ordinal);
            if (newline >= 0 && newline < normalized.Length - 1)
            {
                normalized = normalized[(newline + 1)..]; // 줄 가운데에서 시작하지 않게
            }

            cut = true;
        }

        return cut ? CutMark + "\n" + normalized : normalized;
    }

    /// <summary>
    /// 글이 오류처럼 보인다(파이썬 Traceback·<c>XxxError:</c>·<c>command not found</c>·<c>No such file or directory</c>·<c>Permission denied</c>·
    /// <c>is not recognized as an internal or external command</c>). 실패로 표시되지 않은 결과(<c>cmd || true</c> 등)도 발췌를 싣기 위해 본다.
    /// </summary>
    public static bool LooksLikeError(string? text) => !string.IsNullOrEmpty(text) && ErrorPattern().IsMatch(text);

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiEscape();

    [GeneratedRegex(
        @"Traceback \(most recent call last\)|\b[A-Z]\w*(?:Error|Exception):|command not found|No such file or directory|Permission denied|is not recognized as an internal or external command",
        RegexOptions.CultureInvariant)]
    private static partial Regex ErrorPattern();
}
