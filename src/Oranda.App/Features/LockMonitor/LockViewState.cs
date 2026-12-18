namespace Oranda.App.Features.LockMonitor;

/// <summary>본문에 보일 상태(시안 c). 데이터가 있으면 <see cref="Data"/>.</summary>
public enum LockViewState
{
    /// <summary>모니터 세션 없음 — 「접속이 없습니다」.</summary>
    NoConnection,

    /// <summary>첫 읽기 — 진행 막대 + 「잠금 정보를 읽는 중…」.</summary>
    Loading,

    /// <summary>대기·잠금 없음 — 「대기 중인 잠금이 없습니다」 + 거르기 풀기.</summary>
    Empty,

    /// <summary>권한 없음 — 기존 MonitorAccessBanner.</summary>
    Denied,

    Data,
}
