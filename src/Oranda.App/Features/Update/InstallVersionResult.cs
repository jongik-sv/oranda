namespace Oranda.App.Features.Update;

/// <summary>「다른 버전 설치」를 쓸 수 없는 이유. 문구는 <c>Update.install.block.*</c> 리소스.</summary>
public enum InstallBlock
{
    None,

    /// <summary>설치하지 않은 실행본(개발 빌드).</summary>
    NotInstalled,

    /// <summary>피드 주소가 없거나 잘못됐다.</summary>
    NoFeed,

    /// <summary>GitHub 피드가 아니라 버전 하나를 골라 받을 수 없다(일반 웹 서버·폴더).</summary>
    FeedNotSupported,
}

/// <summary>「다른 버전 설치」 결과 종류.</summary>
public enum InstallVersionOutcome
{
    /// <summary>받고 설정을 쓴 뒤 닫기 흐름을 통과했다: 앱이 끝나면 설치하고 다시 띄운다.</summary>
    Restarting,

    /// <summary>받았지만 사용자가 닫기를 취소했다: 설정을 되돌렸고 설치하지 않는다.</summary>
    ExitCancelled,

    /// <summary><see cref="UpdateService.InstallBlockReason"/> 가 막았다.</summary>
    Blocked,

    /// <summary>버전 글이 x.y.z 가 아니다.</summary>
    InvalidVersion,

    /// <summary>지금 실행 중인 버전이다.</summary>
    SameVersion,

    /// <summary>설치 패키지가 없는 옛 버전이다(<see cref="UpdateService.OldestInstallableVersion"/> 보다 낮다).</summary>
    TooOld,

    /// <summary>같은 설치본의 다른 Oranda 가 떠 있다.</summary>
    OtherInstance,

    /// <summary>이미 다른 버전을 설치하는 중이다.</summary>
    Busy,

    /// <summary>사용자가 받기를 취소했다.</summary>
    Cancelled,

    /// <summary>받았지만 고정·자동 업데이트 설정을 저장하지 못해 설치하지 않았다.</summary>
    SettingsNotSaved,

    /// <summary>찾기·받기가 실패했다(<see cref="InstallVersionResult.Failure"/>·<see cref="InstallVersionResult.Detail"/>).</summary>
    Failed,
}

/// <summary>「다른 버전 설치」 결과. 실패면 종류와 원문을 담는다.</summary>
public sealed record InstallVersionResult(InstallVersionOutcome Outcome, UpdateFailure Failure = UpdateFailure.Other, string? Detail = null);
