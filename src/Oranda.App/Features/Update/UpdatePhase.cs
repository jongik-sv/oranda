namespace Oranda.App.Features.Update;

/// <summary>업데이트 흐름의 지금 단계.</summary>
public enum UpdatePhase
{
    /// <summary>아직 확인하지 않았거나, 시작 확인이 조용히 끝났다(알릴 것 없음).</summary>
    Idle,

    Checking,

    UpToDate,

    /// <summary>새 버전을 찾았다(내려받기 전).</summary>
    Available,

    Downloading,

    /// <summary>내려받기를 마쳐 적용만 남았다.</summary>
    Ready,

    /// <summary>확인·내려받기가 실패했다(<see cref="UpdateService.ErrorDetail"/>).</summary>
    Error,

    /// <summary>설치하지 않은 실행본(개발 빌드)이라 쓸 수 없다.</summary>
    NotInstalled,

    /// <summary>피드 주소가 없다(설정도 빌드 기본값도 비었다).</summary>
    NoFeed,

    /// <summary>설정의 피드 주소를 해석하지 못했다(<see cref="UpdateService.FeedError"/>).</summary>
    InvalidFeed,

    /// <summary>「이 버전에 고정」 중이라 확인·내려받기·적용을 하지 않는다(<see cref="UpdateService.IsPinned"/>).</summary>
    Pinned,
}

/// <summary>내려받은 업데이트를 언제 적용할지.</summary>
public enum UpdateApplyMode
{
    None,

    /// <summary>앱을 끝낼 때(다시 띄우지 않는다).</summary>
    OnExit,

    /// <summary>「지금 다시 시작해 적용」: 닫기 흐름을 통과하면 적용하고 다시 띄운다.</summary>
    Restart,
}
