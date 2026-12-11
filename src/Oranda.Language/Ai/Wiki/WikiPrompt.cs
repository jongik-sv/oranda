using System.Text;
using Oranda.Core.Ai.Wiki;

namespace Oranda.Language.Ai.Wiki;

/// <summary>위키 실행 프롬프트의 재료.</summary>
/// <param name="Mode">방식.</param>
/// <param name="SkillName">① 일 때 부를 스킬 이름(앞의 <c>/</c> 없이). ② 면 보지 않는다.</param>
/// <param name="Question">사용자 질문.</param>
/// <param name="DatabaseKind">DB 종류(<c>Oracle</c>·<c>Tibero</c>). 모르면 null.</param>
/// <param name="Schema">접속 스키마. 모르면 null.</param>
/// <param name="EditorSql">지금 편집기의 문장. 마스킹 대상 접속이거나 문장이 없으면 null(「없음」 으로 적는다, 설계 결정 1).</param>
/// <param name="IndexPath">
/// ② 일 때 시작할 index 파일(위키 폴더 기준 상대 경로). null 이거나 맨 위의 것이면 지금까지의 지시문 그대로(index.md 에서 시작). ① 이면 보지 않는다.
/// </param>
public sealed record WikiPromptInput(WikiMode Mode, string? SkillName, string Question, string? DatabaseKind, string? Schema, string? EditorSql, string? IndexPath = null);

/// <summary>
/// 위키 실행 프롬프트(설계 §5). ① 은 스킬 호출로 시작하고, ② 는 Karpathy 식 위키를 읽는 절차까지 준다.
/// ② 에서 하위 폴더의 index.md(예: <c>modules/a/index.md</c>)를 골랐으면 그 파일에서 시작하라고 적는다. 작업 폴더는 그대로 위키 맨 위라 다른 모듈로 가는 링크도 따라갈 수 있다.
/// </summary>
public static class WikiPrompt
{
    /// <summary>답에서 SQL 을 찾는 코드 블록의 정보 글(<c>```sql oranda</c>).</summary>
    public const string SqlFenceInfo = "sql oranda";

    public static string Build(WikiPromptInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var question = input.Question.Trim();
        return input.Mode switch
        {
            WikiMode.Skill => BuildSkill(input, question),
            _ => BuildIndex(input, question),
        };
    }

    private static string BuildSkill(WikiPromptInput input, string question)
    {
        var skill = (input.SkillName ?? string.Empty).Trim().TrimStart('/');
        if (skill.Length == 0)
        {
            throw new ArgumentException("스킬 방식에는 스킬 이름이 있어야 한다.", nameof(input));
        }

        var text = new StringBuilder();
        text.Append('/').Append(skill).Append(' ').Append(OneLine(question)).Append("\n\n");
        AppendOrandaInfo(text, input);
        text.Append('\n');
        text.Append("[답 형식]\n");
        text.Append("스킬 절차를 끝까지 마친 뒤, 최종 SQL 을 맨 끝에 ```").Append(SqlFenceInfo).Append(" 코드 블록 하나로 적는다.\n");
        text.Append("되물을 게 있으면 질문만 적고 멈춘다.\n");
        return text.ToString();
    }

    private static string BuildIndex(WikiPromptInput input, string question)
    {
        var start = WikiIndexPath.Normalize(input.IndexPath) is { } path && !WikiIndexPath.IsTopLevel(path) ? path : null;
        var text = new StringBuilder();
        text.Append("이 폴더는 Karpathy 식 llm-wiki 다. 위키를 읽고 SQL 을 쓴다.\n");
        text.Append("위키는 읽기만 한다. 페이지를 만들거나 고치지 않고, log.md 에도 적지 않는다.\n\n");
        text.Append("[위키 구조]\n");
        text.Append("- CLAUDE.md · AGENTS.md: 위키 규칙. 있으면 먼저 읽고 따른다.\n");
        if (start is null)
        {
            text.Append("- index.md: 모든 페이지의 링크와 한 줄 요약. 여기서 시작한다.\n");
        }
        else
        {
            text.Append("- ").Append(start).Append(": 이 질문의 시작 index. 그 영역 페이지의 링크와 한 줄 요약. 여기서 시작한다.\n");
            text.Append("- 경로는 모두 이 폴더(위키 맨 위) 기준이다. 다른 폴더의 index.md 나 페이지로 가는 링크도 필요하면 따라간다.\n");
        }

        text.Append("- 위키 페이지: 테이블 · 업무 · 쿼리 정리. 페이지끼리 [[링크]] 로 이어진다.\n");
        text.Append("- raw/ 등 원본: 페이지에 없는 것을 확인할 때만 본다.\n\n");
        text.Append("[순서]\n");
        text.Append("1. ").Append(start ?? "index.md").Append(" 를 읽고 질문과 관련된 페이지를 3~8개 고른다.\n");
        text.Append("   테이블명 · 컬럼명 · 업무 용어로 검색해 빠진 페이지를 보탠다.\n");
        text.Append("2. 고른 페이지를 읽고, 필요하면 링크를 한두 단계 더 따라간다.\n");
        text.Append("3. 위키에 적힌 테이블 · 컬럼 · 조인 조건 · 코드값만 써서 SELECT 한 문장을 쓴다.\n");
        text.Append("   위키에 없는 이름은 지어내지 않는다.\n");
        text.Append("4. 확실하지 않은 조건은 가정으로 적는다. 되물을 게 있으면 질문만 적고 멈춘다.\n\n");
        AppendOrandaInfo(text, input);
        text.Append('\n');
        text.Append("[답 형식]\n");
        text.Append("- 근거: 읽은 페이지 경로와, 각 페이지에서 쓴 내용 한 줄\n");
        text.Append("- 가정: 있으면\n");
        text.Append("- 맨 끝에 최종 SQL 을 ```").Append(SqlFenceInfo).Append(" 코드 블록 하나로\n\n");
        text.Append("[질문]\n");
        text.Append(question).Append('\n');
        return text.ToString();
    }

    private static void AppendOrandaInfo(StringBuilder text, WikiPromptInput input)
    {
        text.Append("[Oranda 에서 온 정보]\n");
        text.Append("- DB: ").Append(Blank(input.DatabaseKind) ?? "모름").Append(" · 접속 스키마: ").Append(Blank(input.Schema) ?? "모름").Append('\n');
        if (Blank(input.EditorSql) is { } sql)
        {
            text.Append("- 지금 편집기 SQL:\n");
            text.Append("```sql\n").Append(sql.TrimEnd()).Append("\n```\n");
        }
        else
        {
            text.Append("- 지금 편집기 SQL: 없음\n");
        }
    }

    // 스킬 인자는 첫 줄에 있어야 한다: 질문의 줄바꿈을 공백으로 바꾼다.
    private static string OneLine(string value) => string.Join(' ', value.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
