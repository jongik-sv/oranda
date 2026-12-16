using System.Text.RegularExpressions;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>마크다운의 SQL 코드 블록 하나.</summary>
/// <param name="Heading">블록 앞 가장 가까운 제목. 없으면 null.</param>
/// <param name="Note">제목(또는 앞 블록)과 이 블록 사이의 설명 글, 한 줄로 줄인 앞부분. 없으면 null.</param>
/// <param name="Sql">블록 본문.</param>
public sealed record MarkdownSqlBlock(string? Heading, string? Note, string Sql);

/// <summary>마크다운에서 <c>```sql</c> 블록을 모두 뽑는다(작업 공간 읽기와 달리 제목마다 하나가 아니라 전부, SQL 블록만).</summary>
public static partial class MarkdownSqlBlocks
{
    /// <summary>설명 글의 최대 길이.</summary>
    public const int MaxNote = 300;

    public static IReadOnlyList<MarkdownSqlBlock> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var blocks = new List<MarkdownSqlBlock>();
        string? heading = null;
        var note = new List<string>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (Open().Match(lines[i]) is { Success: true } open)
            {
                var fence = open.Groups["fence"].Value;
                var body = new List<string>();
                for (i++; i < lines.Length && !Closes(lines[i], fence); i++)
                {
                    body.Add(lines[i]);
                }

                if (string.Equals(open.Groups["lang"].Value, "sql", StringComparison.OrdinalIgnoreCase))
                {
                    blocks.Add(new MarkdownSqlBlock(heading, Shorten(note), string.Join('\n', body)));
                    note.Clear();
                }

                continue;
            }

            if (Heading().Match(lines[i]) is { Success: true } h)
            {
                heading = h.Groups["text"].Value.Trim();
                note.Clear();
            }
            else if (lines[i].Trim() is { Length: > 0 } line && !line.StartsWith("<!--", StringComparison.Ordinal))
            {
                note.Add(line);
            }
        }

        return blocks;
    }

    private static bool Closes(string line, string fence)
    {
        var trimmed = line.Trim();
        return trimmed.Length >= fence.Length && trimmed.All(c => c == fence[0]);
    }

    private static string? Shorten(List<string> lines)
    {
        var text = string.Join(' ', lines);
        return text.Length == 0 ? null : text.Length <= MaxNote ? text : text[..(char.IsHighSurrogate(text[MaxNote - 1]) ? MaxNote - 1 : MaxNote)];
    }

    [GeneratedRegex(@"^[ \t]*(?<fence>`{3,}|~{3,})[ \t]*(?<lang>[^\s`]*)[^`]*$")]
    private static partial Regex Open();

    [GeneratedRegex(@"^#{1,6}[ \t]+(?<text>.*?)[ \t#]*$")]
    private static partial Regex Heading();
}
