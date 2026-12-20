using System.Diagnostics;
using Oranda.App.Shell.Settings;
using Oranda.Core.Settings;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Update;

/// <summary>
/// 업데이트 확인·내려받기·적용의 상태 기계. 앱에 하나뿐이며(싱글턴) 대화상자·상태 표시줄·설정 화면·시작 확인이 같은 값을 본다.
/// 상태가 바뀌면 <see cref="Changed"/> 가 임의 스레드에서 나므로 화면은 UI 스레드로 옮겨 읽는다.
/// 적용은 두 단계다: 종료 확인을 모두 통과하면 처리기가 적용 방식을 <b>예약</b>만 하고(<see cref="OnExitConfirmed"/>),
/// 앱이 완전히 끝난 뒤 <c>Program.Main</c> 이 <see cref="CompleteExit"/> 로 갱신기를 띄운다. 갱신기는 60초만 기다리고 그 뒤에는
/// 실행 중인 앱을 강제로 끝내므로, 작업 공간 저장·서비스 정리가 모두 끝난 뒤에 띄워야 한다.
/// </summary>
[OrandaService(typeof(UpdateService))]
public sealed partial class UpdateService : IDisposable
{
    /// <summary>실행 중 주기 확인의 간격.</summary>
    public static readonly TimeSpan PeriodicInterval = TimeSpan.FromHours(1);

    /// <summary>메인 창이 뜬 뒤 시작 확인까지 기다리는 시간.</summary>
    public static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(5);

    /// <summary>응답 없는 서버(UNC 공유·웹)에서 확인이 끝없이 매달리지 않게 하는 상한.</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(60);

    /// <summary>GitHub 릴리스에 설치 패키지(<c>releases.{win|osx}.json</c>·full nupkg)가 있는 가장 오래된 버전. 그보다 옛 릴리스는 첨부 파일이 없다.</summary>
    public const string OldestInstallableVersion = "0.1.16";

    private readonly IAppUpdater _updater;
    private readonly SettingsService _settings;
    private readonly IExitFlow _exit;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _download;
    private Task? _check;
    private bool _manualWanted;
    private Action? _exitAction;
    private bool _installing;
    private string? _installVersion;

    public UpdateService(IAppUpdater updater, SettingsService settings, IExitFlow exit)
    {
        _updater = updater;
        _settings = settings;
        _exit = exit;
        DefaultFeed = AppVersion.BuildDefaultFeed;
        Current = this;
        exit.OnExit(OnExitConfirmed);
    }

    /// <summary>
    /// 앱에 하나뿐인 서비스(설정 화면·<c>Program.Main</c> 처럼 주입받기 어려운 곳이 쓴다). 조립이 만들 때 채워진다.
    /// 컨테이너가 정리된 뒤에도 남겨 둔다: 종료 마무리(<see cref="CompleteExit"/>)가 그 뒤에 돈다.
    /// </summary>
    public static UpdateService? Current { get; private set; }

    /// <summary>시각 원천. 시험이 바꾼다(컨테이너가 모르는 형식을 생성자로 받으면 지연 어셈블리 훑기가 일어나므로 속성으로 둔다).</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>설정의 피드 주소가 비었을 때 쓸 기본값(빌드 때 넣은 값). 시험이 바꾼다.</summary>
    public string? DefaultFeed { get; set; }

    public bool IsInstalled => _updater.IsInstalled;

    /// <summary>설정의 「자동으로 내려받기」. 꺼져 있으면 찾은 버전을 사용자가 직접 받아야 한다.</summary>
    public bool AutoDownload => _settings.Current.Update.AutoDownload;

    public UpdatePhase Phase { get; private set; } = UpdatePhase.Idle;

    /// <summary>찾은 새 버전. <see cref="UpdatePhase.Available"/>·<see cref="UpdatePhase.Downloading"/>·<see cref="UpdatePhase.Ready"/> 에서 값이 있다.</summary>
    public UpdateOffer? Offer { get; private set; }

    /// <summary>적용만 남은 버전(방금 받은 것 또는 앞선 실행에서 받아 둔 것).</summary>
    public string? ReadyVersion { get; private set; }

    /// <summary>내려받기 진행률(0~100).</summary>
    public int Progress { get; private set; }

    /// <summary>찾은 버전이 「건너뛴 버전」인지.</summary>
    public bool IsSkipped { get; private set; }

    public UpdateApplyMode ApplyMode { get; private set; }

    public UpdateFeedError FeedError { get; private set; }

    /// <summary>오류 원문(예외 형식과 메시지). 화면은 툴팁으로 보인다.</summary>
    public string? ErrorDetail { get; private set; }

    /// <summary>오류 종류. 화면은 종류별 쉬운 문구를 보인다(<see cref="UpdateFailure.Other"/> 면 원문).</summary>
    public UpdateFailure ErrorKind { get; private set; }

    /// <summary>오류가 확인 중에 났는지(false 면 내려받기 중).</summary>
    public bool ErrorWhileDownloading { get; private set; }

    /// <summary>지금 보이는 현재 버전 글.</summary>
    public string CurrentVersionText => _updater.InstalledVersion ?? AppVersion.Display;

    public DateTimeOffset? LastCheckedUtc => _settings.Current.Update.LastCheckedUtc;

    public event EventHandler? Changed;

    /// <summary>설정에 적힌 고정 버전(실행 중인 버전과 다를 수 있다). 없으면 null.</summary>
    public string? PinnedVersion => _settings.Current.Update.PinnedVersion;

    /// <summary>
    /// 「이 버전에 고정」 중인지: 설치본이고 고정 버전이 실행 중인 버전과 같다. 고정 중이면 조용한 확인·자동 내려받기·종료 때 적용을 하지 않는다.
    /// </summary>
    public bool IsPinned =>
        _updater.IsInstalled && PinnedVersion is { } pinned && _updater.InstalledVersion is { } running && SameVersion(pinned, running);

    /// <summary>고정할 수 있는지(설치본만).</summary>
    public bool CanPin => _updater.IsInstalled && _updater.InstalledVersion is not null;

    /// <summary>지금 실행 중인 설치 버전. 설치본이 아니면 null.</summary>
    public string? InstalledVersion => _updater.InstalledVersion;

    /// <summary>설정·빌드 기본값에서 쓸 피드를 정한다. 둘 다 비면 <c>(null, None)</c>, 설정 값이 잘못이면 <c>(null, 이유)</c>.</summary>
    public (UpdateFeed? Feed, UpdateFeedError Error) ResolveFeed()
    {
        var configured = _settings.Current.Update.FeedUrl;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var parsed = UpdateFeedParser.Parse(configured);
            return (parsed.Feed, parsed.Error);
        }

        if (!string.IsNullOrWhiteSpace(DefaultFeed))
        {
            var parsed = UpdateFeedParser.Parse(DefaultFeed);
            return (parsed.Feed, parsed.Error);
        }

        return (null, UpdateFeedError.None);
    }

    /// <summary>찾은 버전을 내려받는다. 취소하면 「있음」으로 돌아가고, 실패하면 오류로 바뀐다(다시 누르면 재시도).</summary>
    public async Task DownloadAsync(CancellationToken ct = default)
    {
        CancellationTokenSource cts;
        UpdateOffer target;
        lock (_gate)
        {
            if (Offer is not { } offer || Phase is not (UpdatePhase.Available or UpdatePhase.Error) || _download is not null || IsPinned || _installing)
            {
                return;
            }

            target = offer;
            cts = CancellationTokenSource.CreateLinkedTokenSource(ct, _life.Token);
            _download = cts;
        }

        try
        {
            Progress = 0;
            Set(UpdatePhase.Downloading);
            await _updater.DownloadAsync(target, new SyncProgress(OnProgress), cts.Token).ConfigureAwait(false);
            MarkReady(target.Version);
        }
        catch (OperationCanceledException)
        {
            Progress = 0;
            Set(IsPinned ? UpdatePhase.Pinned : UpdatePhase.Available);
        }
        catch (Exception ex)
        {
            ErrorKind = LogFailure("내려받기", ResolveFeed().Feed, ex);
            ErrorDetail = UpdateFailures.Describe(ex);
            ErrorWhileDownloading = true;
            Progress = 0;
            Set(UpdatePhase.Error);
        }
        finally
        {
            lock (_gate)
            {
                _download = null;
            }

            cts.Dispose();
        }
    }

    /// <summary>내려받는 중이면 취소한다.</summary>
    public void CancelDownload()
    {
        lock (_gate)
        {
            _download?.Cancel();
        }
    }

    /// <summary>찾은 버전을 시작 확인에서 알리지 않게 한다.</summary>
    public async Task SkipVersionAsync()
    {
        if (Offer is not { } offer || Phase is not (UpdatePhase.Available or UpdatePhase.Error))
        {
            return;
        }

        try
        {
            await _settings.UpdateAsync(s => s with { Update = s.Update with { SkippedVersion = offer.Version } }).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("건너뛴 버전을 저장하지 못했다: {0}", ex.Message);
            return;
        }

        IsSkipped = true;
        RaiseChanged();
    }

    /// <summary>설정 화면이 저장한 뒤 부른다: 「건너뛴 버전」 표시를 지금 설정에 맞춘다.</summary>
    public void RefreshSettings()
    {
        IsSkipped = Offer is { } offer && string.Equals(_settings.Current.Update.SkippedVersion, offer.Version, StringComparison.Ordinal);
        if (IsPinned)
        {
            EnterPinned();
            return;
        }

        if (Phase == UpdatePhase.Pinned)
        {
            // 고정을 풀었다: 앞서 받아 둔 업데이트가 있으면 다시 「준비됨」, 아니면 처음 상태.
            if (PendingVersion() is { } pending)
            {
                MarkReady(pending);
            }
            else
            {
                Set(UpdatePhase.Idle);
            }

            return;
        }

        RaiseChanged();
    }

    public void Dispose()
    {
        CancelDownload();
        _life.Cancel();
    }

    /// <summary>실패를 앱 로그(<c>logs/oranda-yyyyMMdd.log</c>)에 한 줄 남긴다: 시각·종류·피드·원문.</summary>
    private UpdateFailure LogFailure(string step, UpdateFeed? feed, Exception ex)
    {
        var kind = UpdateFailures.Classify(ex);
        Trace.TraceWarning(
            "{0:yyyy-MM-dd HH:mm:ss} 업데이트 {1} 실패 [{2}] 피드={3}: {4}",
            Time.GetLocalNow(), step, kind, feed?.Location ?? "-", UpdateFailures.Describe(ex));
        return kind;
    }

    private async Task<bool> SaveUpdateAsync(Func<UpdateSettings, UpdateSettings> change)
    {
        try
        {
            await _settings.UpdateAsync(s => s with { Update = change(s.Update) }).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Trace.TraceWarning("업데이트 설정을 저장하지 못했다: {0}", ex.Message);
            return false;
        }
    }

    /// <summary>두 버전 글이 같은 버전인지(<c>0.1.5</c>·<c>v0.1.5</c>·<c>0.1.5.0</c>).</summary>
    private static bool SameVersion(string? a, string? b) =>
        ReleaseNotesCatalog.Parse(Strip(a)) is { } x && ReleaseNotesCatalog.Parse(Strip(b)) is { } y && x == y;

    private static string? Strip(string? text) => text?.Trim().TrimStart('v', 'V');

    private string? PendingVersion()
    {
        try
        {
            // 지금보다 새 버전만 「받아 둔 업데이트」다: 닫기를 취소한 다른 버전 설치가 남긴 낮은 버전 패키지를 종료 때 적용하지 않는다.
            var pending = _updater.PendingRestart;
            return pending is not null
                && ReleaseNotesCatalog.Parse(Strip(pending)) is { } p && ReleaseNotesCatalog.Parse(Strip(_updater.InstalledVersion)) is { } running && p <= running
                ? null
                : pending;
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("받아 둔 업데이트를 확인하지 못했다: {0}", ex.Message);
            return null;
        }
    }

    private void OnProgress(int percent)
    {
        if (Phase == UpdatePhase.Downloading)
        {
            Progress = Math.Clamp(percent, 0, 100);
            RaiseChanged();
        }
    }

    private void MarkReady(string version)
    {
        ReadyVersion = version;
        Progress = 100;
        if (IsPinned)
        {
            ApplyMode = UpdateApplyMode.None; // 받는 사이 고정했다: 종료 때 적용하지 않는다
            Set(UpdatePhase.Pinned);
            return;
        }

        ApplyMode = UpdateApplyMode.OnExit; // 기본 = 종료할 때 적용
        Set(UpdatePhase.Ready);
    }

    private void Set(UpdatePhase phase)
    {
        Phase = phase;
        RaiseChanged();
    }

    // 받는 쪽 처리기 하나가 예외를 던져도 상태 기계가 중간에 멈추지 않게 처리기마다 따로 부른다.
    private void RaiseChanged()
    {
        if (Changed is not { } handlers)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler>())
        {
            try
            {
                handler(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                Trace.TraceError("업데이트 상태 알림 처리기 실패: {0}", ex);
            }
        }
    }

    /// <summary><see cref="Progress{T}"/> 는 보고를 UI 컨텍스트로 미뤄 끝난 뒤에 도착할 수 있으므로, 순서가 보장되는 동기 보고자를 쓴다.</summary>
    private sealed class SyncProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }
}
