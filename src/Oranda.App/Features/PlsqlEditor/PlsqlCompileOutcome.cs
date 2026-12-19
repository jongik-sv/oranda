using Oranda.Core.Metadata;

namespace Oranda.App.Features.PlsqlEditor;

/// <summary>컴파일 시도 결과.</summary>
public enum PlsqlCompileStatus
{
    /// <summary>오류 없이 컴파일됨.</summary>
    Compiled,

    /// <summary>컴파일됐지만 서버가 오류를 알렸다(객체는 INVALID).</summary>
    CompiledWithErrors,

    /// <summary>편집을 시작한 뒤 서버 소스가 바뀌었다. 보내지 않았다(<c>force</c> 로 덮어쓸 수 있다).</summary>
    Conflict,

    /// <summary>다른 세션이 객체를 쓰고 있다. 보내지 않았다(<c>force</c> 로 진행할 수 있다).</summary>
    InUse,

    /// <summary>서버가 문장을 거부했다(ORA 오류).</summary>
    Failed,

    /// <summary>정책 관문이 막았거나 사용자가 확인을 거절했다.</summary>
    Blocked,

    NoSession,

    NothingToCompile,

    /// <summary>사용자가 컴파일을 취소했다(「컴파일 취소」 단추·실행 취소·탭 닫기). 서버에서 끝나지 않았을 수 있다.</summary>
    Cancelled,

    /// <summary>대기 상한(설정 <c>execution.plsqlCompileWaitSeconds</c>) 안에 끝나지 않아 멈췄다. 대개 다른 세션이 이 객체를 실행 중이라 잠금을 기다린 것이다.</summary>
    Timeout,
}

public sealed record PlsqlCompileOutcome(PlsqlCompileStatus Status, IReadOnlyList<CompileError> Errors, string Message);
