using System.IO;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Workspaces;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 파일의 한 조각: <c>.sqd</c> 는 탭 하나, <c>.md</c> 는 SQL 블록 하나, <c>.sql</c> 은 파일 전체.</summary>
/// <param name="Title">탭 이름 또는 블록 앞 제목. 없으면 null.</param>
/// <param name="Note">마크다운 블록 앞의 설명. 없으면 null.</param>
/// <param name="Text">SQL 글(바인드 값 블록은 뺀 것).</param>
internal sealed record WikiSqlPart(string? Title, string? Note, string Text);

/// <summary>
/// 위키로 만들 파일을 읽는다(설계 2026-12-16 결정 2). 인코딩은 편집기와 같이 UTF-8·UTF-16·CP949 를 가린다.
/// 파일 끝에 저장된 바인드 값 블록(<see cref="SqlFileBinds"/>)은 떼어 버린다: 위키에는 값을 남기지 않는다.
/// </summary>
internal static class WikiSqlSources
{
    /// <summary>파일 고르기의 거르개.</summary>
    public static readonly IReadOnlyList<string> Patterns = ["*.sql", "*.sqd", "*.md"];

    /// <summary>읽는다. 글 파일이 아니거나(NUL 이 든 파일) 형식이 틀리면 null. 읽기 오류는 예외로 낸다.</summary>
    public static IReadOnlyList<WikiSqlPart>? Read(string path)
    {
        var text = FileEncoding.Decode(File.ReadAllBytes(path)).Text;
        if (text.Contains('\0', StringComparison.Ordinal))
        {
            return null;
        }

        if (WorkspaceFiles.IsSqd(path))
        {
            try
            {
                return [.. WorkspaceFiles.ReadSqd(text, "").Tabs.Select(t => new WikiSqlPart(t.Title, null, t.Text))];
            }
            catch (FormatException)
            {
                return null;
            }
        }

        return SqlSourceScan.IsMarkdown(path)
            ? [.. MarkdownSqlBlocks.Read(text).Select(b => new WikiSqlPart(b.Heading, b.Note, SqlFileBinds.Split(b.Sql).Body))]
            : [new WikiSqlPart(null, null, SqlFileBinds.Split(text).Body)];
    }

    /// <summary>위키에 넣을 SQL 글: 앞뒤 공백과 끝의 <c>;</c> 를 뗀다(여럿이면 모두). null 이면 빈 글.</summary>
    public static string Clean(string? text)
    {
        var s = (text ?? "").Trim();
        while (s.EndsWith(';'))
        {
            s = s[..^1].TrimEnd();
        }

        return s;
    }
}
