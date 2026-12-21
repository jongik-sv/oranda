using Oranda.Core.Ai.Access;
using Oranda.Core.Connection;

namespace Oranda.Core.Ai.Contracts;

/// <summary>
/// AI 요청에 실어 보내는 편집기·접속 문맥(설계 §2.3). 비밀번호·호스트·서비스 이름은 담지 않는다 — 접속 별칭과 환경 라벨만.
/// </summary>
/// <param name="ConnectionName">접속 별칭(<see cref="ConnectionProfile.Name"/>). 접속이 없으면 null.</param>
/// <param name="Environment">접속의 환경 라벨. 접속이 없으면 null.</param>
/// <param name="AccessLevel">이 접속의 실효 허용 수준(<see cref="AiAccessPolicy.Effective"/>).</param>
/// <param name="TabId">요청을 낸 편집기 탭 id.</param>
/// <param name="StatementText">튜닝·설명 대상 문장 글(선택 또는 커서 위치 문장).</param>
/// <param name="SqlId">대상 문장의 sql_id 를 알면 그 값(실제 계획·통계 조회용).</param>
/// <param name="CurrentSchema">편집기 세션의 현재 스키마(<c>ALTER SESSION SET CURRENT_SCHEMA</c> 반영). 문장의 객체 이름을 푸는 기본 스키마다. null 이면 접속 사용자.</param>
/// <param name="AllowRiskyFunctions">
/// 사용자가 시작 창에서 「위험 함수도 실행」 을 켰다(대화마다, 기본 꺼짐). 켜면 benchmark 가 자치 트랜잭션·외부 접근·확인 못 한 함수도
/// 읽기 전용 트랜잭션 안에서 실행한다(자치 트랜잭션의 커밋은 읽기 전용이 막지 못한다). 끄면 실행하지 않고 커서 실측으로 대체한다.
/// </param>
/// <param name="LocalAi">
/// 이 요청을 받는 곳이 사용자가 「로컬 AI」 로 지정한 프로필이다(D-045). 대화를 시작하는 쪽이 보낼 곳을 읽은 값으로 채우고, 게이트는 설정을 다시 읽지 않고 이 값만 본다.
/// 켜져 있으면 값을 가리지 않는다(<see cref="AiAccessPolicy.MaskLiterals(bool, bool, bool)"/>·<see cref="AiAccessPolicy.DataLevel"/>).
/// </param>
public sealed record AiContext(
    string? ConnectionName,
    ConnectionEnvironment? Environment,
    AiAccessLevel AccessLevel,
    string? TabId = null,
    string? StatementText = null,
    string? SqlId = null,
    string? CurrentSchema = null,
    bool AllowRiskyFunctions = false,
    bool LocalAi = false)
{
    /// <summary>
    /// 참이면 DB 도구 중 표 구조 조회(<c>describe_object</c>)만 쓴다: 앱 안 일반 대화의 활성 SQL 탭에 문장이 없을 때(사용자 결정 2026-12-21).
    /// 게이트가 다른 DB 도구를 목록에서 빼고 호출을 <c>no_statement</c> 로 거부한다. 허용 수준·운영·가림 규칙은 그대로다.
    /// </summary>
    public bool DescribeOnly { get; init; }
}
