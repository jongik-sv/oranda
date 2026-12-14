using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Shell;
using Oranda.App.ViewModels;

namespace Oranda.App.Features.Update;

/// <summary>다른 버전 설치 창 글자 조회(<c>{Binding Strings[키]}</c>): 키 <c>x</c> → 리소스 <c>InstallVersion.x</c>.</summary>
public sealed class InstallVersionStrings(IShellText text)
{
    public string this[string key] => text.Lookup("InstallVersion." + key);
}

/// <summary>
/// 도움말 &gt; 다른 버전 설치… 창의 모델. 포함된 릴리스 노트에서 지금보다 낮은 버전을 고르거나 버전을 직접 적고,
/// 확인을 받은 뒤 <see cref="UpdateService.InstallVersionAsync"/> 로 받아 설치하고 다시 시작한다.
/// 「이 버전에 고정」은 기본으로 켜져 있다(0.1.39 이하는 고정을 몰라 자동 확인·다운로드를 함께 끈다).
/// </summary>
public sealed partial class InstallVersionViewModel : ViewModelBase
{
    private readonly UpdateService _service;
    private readonly IShellText _text;
    private CancellationTokenSource? _running;

    /// <param name="entries">목록을 만들 릴리스 노트. null 이면 앱에 포함된 노트.</param>
    public InstallVersionViewModel(UpdateService service, IShellText text, IReadOnlyList<ReleaseNoteEntry>? entries = null)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(text);
        _service = service;
        _text = text;
        Strings = new InstallVersionStrings(text);
        Versions = UpdateService.InstallableVersions(entries ?? ReleaseNotesCatalog.Load(), service.InstalledVersion);
        BlockText = service.InstallBlockReason() switch
        {
            InstallBlock.NotInstalled => text.Lookup("Update.install.block.notInstalled"),
            InstallBlock.NoFeed => text.Lookup("Update.install.block.noFeed"),
            InstallBlock.FeedNotSupported => text.Lookup("Update.install.block.feedNotSupported"),
            _ => null,
        };
        _statusText = BlockText ?? string.Empty;
    }

    public InstallVersionStrings Strings { get; }

    public string TitleText => _text.Lookup("InstallVersion.title");

    public string CurrentVersion => _service.CurrentVersionText;

    /// <summary>고를 수 있는 이전 버전(새 버전부터).</summary>
    public IReadOnlyList<string> Versions { get; }

    public bool HasVersions => Versions.Count > 0;

    /// <summary>쓸 수 없는 이유(개발 실행본·피드 없음·GitHub 이 아닌 피드). 쓸 수 있으면 null.</summary>
    public string? BlockText { get; }

    public bool IsBlocked => BlockText is not null;

    /// <summary>
    /// 확인 대화상자: (제목, 본문, 예, 아니오) → 예를 골랐는지. 창이 실제 대화상자로 바꾸고, 시험은 바로 답한다.
    /// 기본은 「아니오」(창 없이 설치가 일어나지 않게).
    /// </summary>
    public Func<string, string, string, string, Task<bool>> Confirm { get; set; } = (_, _, _, _) => Task.FromResult(false);

    /// <summary>창을 닫아 달라는 요청(「닫기」 또는 다시 시작이 확정된 뒤).</summary>
    public event EventHandler? CloseRequested;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private string? _selectedVersion;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    private string _typedVersion = string.Empty;

    /// <summary>「이 버전에 고정」(기본 켬).</summary>
    [ObservableProperty]
    private bool _pin = true;

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isBusy;

    [ObservableProperty]
    private int _progress;

    [ObservableProperty]
    private bool _showProgress;

    public bool IsIdle => !IsBusy;

    /// <summary>설치할 버전: 직접 적은 글이 있으면 그것, 없으면 목록에서 고른 것.</summary>
    public string? TargetVersion => !string.IsNullOrWhiteSpace(TypedVersion) ? TypedVersion.Trim() : SelectedVersion;

    partial void OnSelectedVersionChanged(string? value)
    {
        if (value is not null)
        {
            TypedVersion = string.Empty; // 목록에서 고르면 직접 적은 글을 비운다(어느 쪽이 설치될지 헷갈리지 않게)
        }
    }

    partial void OnTypedVersionChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && SelectedVersion is not null)
        {
            SelectedVersion = null;
        }
    }

    private bool CanInstall() => !IsBlocked && !IsBusy && !string.IsNullOrWhiteSpace(TargetVersion);

    /// <summary>확인을 받고 설치한다. 다시 시작이 확정되면 창을 닫는다.</summary>
    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (TargetVersion is not { } typed)
        {
            return;
        }

        var version = UpdateFeedParser.NormalizeVersion(typed);
        if (version is null)
        {
            StatusText = _text.Lookup("InstallVersion.state.invalid");
            return;
        }

        var message = Format("InstallVersion.confirm.message", version, CurrentVersion) + Environment.NewLine + Environment.NewLine
            + (Pin ? Format("InstallVersion.confirm.pinned", version) : _text.Lookup("InstallVersion.confirm.unpinned"));
        if (!await Confirm(Strings["confirm.title"], message, Strings["confirm.yes"], Strings["confirm.no"]).ConfigureAwait(true))
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        _running = cts;
        IsBusy = true;
        Progress = 0;
        StatusText = Format("InstallVersion.state.checking", version);
        var progress = new UiProgress(p =>
        {
            Progress = Math.Clamp(p, 0, 100);
            ShowProgress = true;
            StatusText = Format("InstallVersion.state.downloading", version, Progress);
        });
        InstallVersionResult result;
        try
        {
            result = await _service.InstallVersionAsync(version, Pin, progress, cts.Token).ConfigureAwait(true);
        }
        finally
        {
            _running = null;
            IsBusy = false;
            ShowProgress = false;
        }

        StatusText = Describe(result, version);
        if (result.Outcome == InstallVersionOutcome.Restarting)
        {
            CloseRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool CanCancel() => IsBusy;

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => _running?.Cancel();

    [RelayCommand]
    private void Close()
    {
        _running?.Cancel();
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>결과를 사람이 읽을 한 줄로.</summary>
    internal string Describe(InstallVersionResult result, string version) => result.Outcome switch
    {
        InstallVersionOutcome.Restarting => Format("InstallVersion.state.restarting", version),
        InstallVersionOutcome.ExitCancelled => _text.Lookup("InstallVersion.state.exitCancelled"),
        InstallVersionOutcome.Blocked => BlockText ?? string.Empty,
        InstallVersionOutcome.InvalidVersion => _text.Lookup("InstallVersion.state.invalid"),
        InstallVersionOutcome.SameVersion => _text.Lookup("InstallVersion.state.same"),
        InstallVersionOutcome.TooOld => Format("InstallVersion.state.tooOld", UpdateService.OldestInstallableVersion),
        InstallVersionOutcome.OtherInstance => _text.Lookup("InstallVersion.state.otherInstance"),
        InstallVersionOutcome.Busy => _text.Lookup("InstallVersion.state.busy"),
        InstallVersionOutcome.Cancelled => _text.Lookup("InstallVersion.state.cancelled"),
        InstallVersionOutcome.SettingsNotSaved => _text.Lookup("InstallVersion.state.settingsNotSaved"),
        _ => Format("InstallVersion.state.failed", version,
            result.Failure == UpdateFailure.Other ? result.Detail : _text.Lookup(UpdateFailures.TextKey(result.Failure))),
    };

    private string Format(string key, params object?[] args) => string.Format(CultureInfo.CurrentCulture, _text.Lookup(key), args);

    /// <summary>진행률을 UI 스레드에서 반영한다(내려받기는 임의 스레드에서 보고한다).</summary>
    private sealed class UiProgress(Action<int> report) : IProgress<int>
    {
        public void Report(int value)
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                report(value);
            }
            else
            {
                Dispatcher.UIThread.Post(() => report(value));
            }
        }
    }
}
