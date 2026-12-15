using System.Text;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>팀 올리기의 AI 맞춤 지시. 작업 폴더는 팀 위키 저장소의 올리기 전용 worktree, 개인 쿼리 파일은 첨부 파일로 간다.</summary>
public static class TeamSharePrompts
{
    /// <summary>
    /// 기존 팀 쿼리 문서 형식을 찾아 그 형식으로 기여 폴더에 새 문서를 쓰게 한다. 기여 폴더 밖은 고치지 않고, SQL 은 한 글자도 바꾸지 않는다.
    /// </summary>
    /// <param name="contribFolder">저장소 기준 기여 폴더(<c>/</c> 구분, 작성자 이름을 채운 것).</param>
    /// <param name="files">첨부한 개인 쿼리 파일 이름(첨부 순서).</param>
    public static string Adapt(string contribFolder, IReadOnlyList<string> files)
    {
        ArgumentNullException.ThrowIfNull(contribFolder);
        ArgumentNullException.ThrowIfNull(files);
        var sb = new StringBuilder();
        sb.Append("이 폴더는 팀 위키 저장소다. 첨부한 개인 SQL 쿼리 문서 ").Append(files.Count).Append("개를 팀 위키에 기여할 문서로 옮겨 적어라.\n");
        sb.Append("1. 저장소에서 이미 있는 쿼리 문서(SQL 을 설명하는 마크다운)를 찾아 그 형식(앞머리 키, 제목, 절 순서, 파일 이름 규칙)을 익힌다. 없으면 첨부 문서 형식을 그대로 쓴다.\n");
        sb.Append("2. 첨부 문서마다 그 형식에 맞춘 새 문서 하나를 `").Append(contribFolder).Append("/` 폴더 안에 쓴다. 폴더가 없으면 만든다.\n");
        sb.Append("3. SQL 은 한 글자도 바꾸지 않고 원본 그대로 옮긴다. 질문·설명·테이블·바인드도 원본의 뜻 그대로 둔다.\n");
        sb.Append("4. `").Append(contribFolder).Append("/` 밖의 파일은 만들거나 고치거나 지우지 않는다(색인·목록·로그 파일 포함). git 명령은 쓰지 않는다.\n");
        sb.Append("5. 끝나면 쓴 파일 경로를 한 줄에 하나씩 답하라.\n");
        sb.Append("첨부 문서:\n");
        foreach (var file in files)
        {
            sb.Append("- ").Append(file).Append('\n');
        }

        return sb.ToString();
    }
}
