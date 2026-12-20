using Oranda.Core.Execution;
using Oranda.Core.Sessions;
using CorePlan = Oranda.Core.Plans.ExecutionPlan;

namespace Oranda.App.Features.Tuning.Assistant;

/// <summary>도우미 입력: 편집기 문장과(있으면) 그 계획.</summary>
/// <param name="Statement">편집기 현재 문장. 없으면 null(「문장 없음」 화면).</param>
/// <param name="Session">활성 탭의 세션. 없으면 null(「접속 없음」).</param>
public sealed record TuningAssistantInput(SqlStatement? Statement, ISession? Session)
{
    /// <summary>편집기 탭 제목(예: query3.sql).</summary>
    public string? SourceTitle { get; init; }

    /// <summary>도우미를 연 편집기 탭의 식별자. 후보를 새 탭에 넣을 때 이 탭의 바인드 값을 복사한다. 모르면 null.</summary>
    public Guid? SourceTabId { get; init; }

    /// <summary>문장 첫 줄(1 부터). 모르면 null.</summary>
    public int? FirstLine { get; init; }

    public CorePlan? Plan { get; init; }

    /// <summary>계획이 실제 계획(DISPLAY_CURSOR)인가. 거짓이면 예상 계획.</summary>
    public bool PlanIsActual { get; init; }

    public DateTime? PlanTime { get; init; }
}
