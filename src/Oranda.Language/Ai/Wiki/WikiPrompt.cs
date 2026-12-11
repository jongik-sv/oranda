using System.Globalization;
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
/// <param name="Today">오늘 날짜(「이번 달」·「어제」 같은 말을 바인드 값으로 풀 기준). null 이면 지금 컴퓨터 날짜.</param>
public sealed record WikiPromptInput(WikiMode Mode, string? SkillName, string Question, string? DatabaseKind, string? Schema, string? EditorSql, string? IndexPath = null, DateOnly? Today = null);

/// <summary>
/// 위키 실행 프롬프트(설계 §5). ① 은 스킬 호출로 시작하고, ② 는 Karpathy 식 위키를 읽는 절차까지 준다.
/// ② 에서 하위 폴더의 index.md(예: <c>modules/a/index.md</c>)를 골랐으면 그 파일에서 시작하라고 적는다. 작업 폴더는 그대로 위키 맨 위라 다른 모듈로 가는 링크도 따라갈 수 있다.
/// </summary>
public static class WikiPrompt
{
    /// <summary>답에서 SQL 을 찾는 코드 블록의 정보 글(<c>```sql oranda</c>).</summary>
    public const string SqlFenceInfo = "sql oranda";

    /// <summary>답에서 바인드 값을 찾는 코드 블록의 정보 글(<c>```binds oranda</c>, 사용자 결정 2026-12-11).</summary>
    public const string BindsFenceInfo = "binds oranda";

    /// <summary>[답 형식] 의 바인드 값 지시(두 방식 같다). SQL 의 바인드 변수는 그대로 두고 값은 바인드 블록으로만 준다.</summary>
    public const string BindsInstruction =
        "SQL 의 바인드 변수(:이름)는 SQL 에 그대로 두고 값으로 바꾸지 않는다. 질문에서 값을 알 수 있으면(날짜·코드·숫자. 이번 달·어제·지난주 같은 말은 위의 오늘 날짜로 계산) "
        + "SQL 블록 바로 뒤에 ```" + BindsFenceInfo + " 코드 블록 하나로 JSON 객체(이름 → 문자열 값)를 적는다. 값은 컬럼이 받는 형식으로 적는다"
        + "(예 {\"FR_DD\":\"20261201\",\"TO_DD\":\"20261210\"}). 질문에서 알 수 없는 값은 빼고, 줄 값이 하나도 없으면 이 블록을 적지 않는다.\n";

    /// <summary>
    /// [답 형식] 의 출처 주석 지시(두 방식 같다, 사용자 결정 2026-12-11). 스킬(nl2sql 등)이 출처 주석을 스스로 만들 수 있으므로 모자랄 때만 채우는 대비책이다:
    /// 최종 SQL 이 이미 <c>/* 출처</c> 로 시작하면 그대로 두고 둘째 것을 더하지 않게 한다. ② 는 스킬이 없어 늘 이 지시로 만든다.
    /// 주석은 새 탭에 그대로 들어간다. 스킬이 SELECT 뒤에 넣는 힌트·태그 주석은 건드리지 않게 한다.
    /// </summary>
    public const string SourcesInstruction =
        "최종 SQL(SQL 블록 안)이 /* 출처 주석으로 시작하지 않으면 맨 위(SELECT·WITH 앞)에 아래 꼴의 출처 주석을 붙인다. "
        + "이미 /* 출처 주석으로 시작하면 그대로 두고 둘째 것을 더하지 않는다. 첫 줄은 정확히 /* 출처 다.\n"
        + "/* 출처\n"
        + " - 원본 쿼리: <위키 안 상대 경로> (<화면·서비스 이름>)\n"
        + " - 테이블 설명: <위키 안 상대 경로>\n"
        + " - 해석: <용어> = <뜻>\n"
        + "*/\n"
        + "경로는 위키 폴더 기준 상대 경로로만 적는다(절대 경로 금지). 스킬이 SELECT 뒤에 넣는 힌트·태그 주석(/*+ … */ 등)은 그대로 둔다.\n";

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
        text.Append(SourcesInstruction);
        text.Append(BindsInstruction);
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
        text.Append("- 맨 끝에 최종 SQL 을 ```").Append(SqlFenceInfo).Append(" 코드 블록 하나로\n");
        text.Append("- ").Append(SourcesInstruction);
        text.Append("- ").Append(BindsInstruction).Append('\n');
        text.Append("[질문]\n");
        text.Append(question).Append('\n');
        return text.ToString();
    }

    private static void AppendOrandaInfo(StringBuilder text, WikiPromptInput input)
    {
        text.Append("[Oranda 에서 온 정보]\n");
        text.Append("- DB: ").Append(Blank(input.DatabaseKind) ?? "모름").Append(" · 접속 스키마: ").Append(Blank(input.Schema) ?? "모름").Append('\n');
        text.Append("- 오늘: ").Append((input.Today ?? DateOnly.FromDateTime(DateTime.Now)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append('\n');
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
