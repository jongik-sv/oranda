namespace Oranda.Core.Settings;

/// <summary>자동 업데이트(TSK-10-01). 확인은 원격 전송 동의 대상이 아니라서 끄는 길만 둔다(PRD 「원격 전송(업데이트 확인 제외)」).</summary>
public sealed record UpdateSettings
{
    /// <summary>메인 창이 뜬 뒤 백그라운드로 새 버전을 확인한다(24시간에 한 번).</summary>
    public bool CheckOnStartup { get; init; } = true;

    /// <summary>새 버전을 찾으면 백그라운드로 내려받는다. 끄면 「있음」만 알린다.</summary>
    public bool AutoDownload { get; init; } = true;

    /// <summary>피드 주소: http(s) 주소, 폴더 경로(UNC 포함), <c>https://github.com/&lt;owner&gt;/&lt;repo&gt;</c>. null·빈 값 = 빌드 때 넣은 기본값.</summary>
    public string? FeedUrl { get; init; }

    /// <summary>시작 확인에서 알리지 않을 버전(「이 버전 건너뛰기」).</summary>
    public string? SkippedVersion { get; init; }

    /// <summary>마지막으로 확인을 끝낸 시각(UTC). 시작 확인의 24시간 규칙에 쓴다.</summary>
    public DateTimeOffset? LastCheckedUtc { get; init; }

    /// <summary>
    /// 「이 버전에 고정」한 버전. null = 고정 안 함. 실행 중인 버전과 같을 때만 고정으로 본다: 시작·주기 확인, 자동 내려받기,
    /// 받아 둔 업데이트의 종료 때 적용을 모두 하지 않는다(직접 확인은 「고정됨」만 알린다).
    /// 이 값을 모르는 0.1.39 이하 버전은 설정을 저장할 때 이 값을 지운다.
    /// </summary>
    public string? PinnedVersion { get; init; }

    /// <summary>
    /// 이전 버전을 고정해 설치하면서 꺼 둔 자동 확인·자동 내려받기의 원래 값(0.1.39 이하는 <see cref="PinnedVersion"/> 을 몰라 이 두 값으로 막는다).
    /// 고정을 풀 때 되돌린다. null = 꺼 둔 것이 없다.
    /// </summary>
    public UpdatePinBackup? PinBackup { get; init; }
}

/// <summary>고정 설치가 바꾸기 전의 자동 업데이트 설정(<see cref="UpdateSettings.PinBackup"/>).</summary>
public sealed record UpdatePinBackup(bool CheckOnStartup, bool AutoDownload);
