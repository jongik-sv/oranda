using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.DataTransfer;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>
/// 「팀에 올리기」 창(설계 시안 ③). 팀 위키·방법·브랜치를 고르고 「바뀐 파일 미리 보기」(= 준비)로 검사·diff 를 본 뒤에만 push 한다.
/// 바깥 일은 모두 seam(<see cref="ITeamShareActions"/>, <see cref="OpenUrl"/>, <see cref="Notify"/>, <see cref="Close"/>)으로 받는다.
/// 미리 본 뒤 팀 위키·방법·브랜치를 바꾸면 그 준비를 지운다(worktree 정리). 올리지 않고 창을 닫아도 지운다.
/// </summary>
#pragma warning disable CA1001 // _lifetime 은 타이머 없는 취소 원천이라 지울 자원이 없다. 창이 닫히면 OnClosed 가 취소한다(지우면 늦게 끝난 일이 Token 에서 던진다).
public sealed partial class TeamShareViewModel : ObservableObject
#pragma warning restore CA1001
{
    private readonly ITeamShareActions _actions;
    private readonly SqlWikiArea _area;
    private readonly IReadOnlyList<WikiQueryItem> _items;
    private readonly string _author;
    private readonly CancellationTokenSource _lifetime = new();
    private TeamWikiChoice? _selectedWiki;
    private TeamMethodChoice? _selectedMethod;
    private string _branch;
    private TeamShareTarget? _target;
    private TeamSharePlan? _plan;
    private bool _applying;
    private bool _pushing;
    private bool _closed;

    public TeamShareViewModel(
        ITeamShareActions actions,
        SqlWikiArea area,
        IReadOnlyList<WikiQueryItem> items,
        IReadOnlyList<TeamWikiChoice> wikis,
        TeamWikiChoice? initial,
        string author,
        DateOnly today)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(wikis);
        ArgumentNullException.ThrowIfNull(author);
        _actions = actions;
        _area = area;
        _items = items;
        _author = author;
        Wikis = [.. wikis];
        _selectedWiki = initial is not null && wikis.Contains(initial) ? initial : wikis.Count > 0 ? wikis[0] : null;
        var first = items.Count > 0 ? items[0].Document?.Question ?? Path.GetFileNameWithoutExtension(items[0].RelativePath) : "query";
        _branch = TeamShareNames.Branch(author, today, first);
        ResetRows();
    }

    // ---------- seam ----------

    /// <summary>머지 요청 주소를 브라우저로 연다. 열지 못하면 false.</summary>
    public Func<string, bool> OpenUrl { get; set; } = FileLauncher.Open;

    /// <summary>창이 닫힌 뒤에도 보일 알림(글, 실패인가). 앱 상태 표시줄에 잇는다.</summary>
    public Action<string, bool>? Notify { get; set; }

    /// <summary>창을 닫는다(올림 성공·취소 단추).</summary>
    public Action? Close { get; set; }

    /// <summary>push 에 성공하면 한 번 부른다(창이 이미 닫혔어도). 내 위키 쿼리 목록을 새로 고친다.</summary>
    public Func<Task>? AfterPush { get; set; }

    /// <summary>마지막으로 시작한 push 뒤 새로 고침(시험에서 기다린다). 올림 표시를 기다리면 표시가 끝난 뒤의 새로 고침까지.</summary>
    internal Task AfterPushTask { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// push 뒤 올림 표시를 이만큼 기다려 본다: 그 안에 끝나면 한 번에 알리고, 아니면(정리가 업무 잠금을 쥐고 있다) 「표시는 정리가 끝나면 남깁니다」 를 먼저 알린다.
    /// </summary>
    internal TimeSpan MarkGrace { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>마지막으로 시작한 팀 위키 살피기(시험에서 기다린다).</summary>
    internal Task InspectTask { get; private set; } = Task.CompletedTask;

    /// <summary>마지막으로 시작한 준비 지우기(시험에서 기다린다).</summary>
    internal Task CancelTask { get; private set; } = Task.CompletedTask;

    /// <summary>올릴 쿼리(고른 차례).</summary>
    public IReadOnlyList<WikiQueryItem> Items => _items;

    /// <summary>올릴 쿼리의 업무.</summary>
    public SqlWikiArea Area => _area;

    /// <summary>
    /// 다른 쿼리로 다시 열려 했으나 이 창이 일하는 중이다: 끝내거나 닫으라고 알린다.
    /// 올린 뒤라면(열지 못한 머지 요청 주소가 남아 있을 수 있다) 지우지 않고 뒤에 붙인다.
    /// </summary>
    public void ShowAlreadyOpen()
    {
        var text = WikiText.L(TeamShareWindowText.AlreadyOpen);
        if (Pushed && Notice.Length > 0)
        {
            if (!Notice.EndsWith(text, StringComparison.Ordinal))
            {
                Notice = Notice + "\n" + text; // 오류 표시는 그대로 둔다
            }

            return;
        }

        ShowNotice(text, error: false);
    }

    // ---------- 팀 위키 ----------

    public ObservableCollection<TeamWikiChoice> Wikis { get; }

    public bool HasWikis => Wikis.Count > 0;

    public string NoWikiText => HasWikis ? string.Empty : WikiText.L(TeamShareWindowText.NoTeamWiki);

    public TeamWikiChoice? SelectedWiki
    {
        get => _selectedWiki;
        set
        {
            if (!SetProperty(ref _selectedWiki, value))
            {
                return;
            }

            Invalidate();
            InspectTask = InspectAsync();
        }
    }

    /// <summary>팀 위키를 살필 수 없는 까닭(빨간 안내). 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTargetError))]
    private string _targetError = string.Empty;

    public bool HasTargetError => TargetError.Length > 0;

    public bool HasTarget => _target is not null;

    public string RemoteText => _target is { } t ? WikiText.F(TeamShareWindowText.Remote, TeamShareNames.Redact(t.Repo.OriginUrl), t.Repo.DefaultBranch) : string.Empty;

    public string KindText => _target is null ? string.Empty
        : WikiText.L(IsGraphify ? TeamShareWindowText.KindGraphify : TeamShareWindowText.KindKarpathy);

    public string KindNote => _target is not { } t ? string.Empty
        : WikiText.L(t.Config.FromFile ? TeamShareWindowText.KindFromFile
            : IsGraphify ? TeamShareWindowText.KindDetectedGraphify : TeamShareWindowText.KindDetectedKarpathy);

    private bool IsGraphify => string.Equals(_target?.Config.Kind, "graphify", StringComparison.Ordinal);

    // ---------- 방법 ----------

    public ObservableCollection<TeamMethodChoice> Methods { get; } = [];

    public TeamMethodChoice? SelectedMethod
    {
        get => _selectedMethod;
        set
        {
            if (!SetProperty(ref _selectedMethod, value))
            {
                return;
            }

            OnPropertyChanged(nameof(MethodNote));
            if (!_applying)
            {
                Invalidate();
            }

            PreviewCommand.NotifyCanExecuteChanged();
        }
    }

    public string MethodNote => SelectedMethod?.Note ?? string.Empty;

    /// <summary>「AI 로 맞추기」를 쓸 수 없는 까닭(방법 목록에 없을 때의 안내). 쓸 수 있으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAiNote))]
    private string _aiNote = string.Empty;

    public bool HasAiNote => AiNote.Length > 0;

    // ---------- 브랜치 ----------

    public string Branch
    {
        get => _branch;
        set
        {
            value ??= string.Empty;
            if (!SetProperty(ref _branch, value))
            {
                return;
            }

            OnPropertyChanged(nameof(BranchError));
            OnPropertyChanged(nameof(HasBranchError));
            if (!_applying)
            {
                Invalidate();
            }

            PreviewCommand.NotifyCanExecuteChanged();
        }
    }

    public string BranchError => TeamShareNames.IsValidBranch(Branch) ? string.Empty : WikiText.F(TeamText.BadBranch, Branch);

    public bool HasBranchError => BranchError.Length > 0;

    // ---------- 쿼리·검사·미리 보기 ----------

    public ObservableCollection<TeamShareRow> Rows { get; } = [];

    public string QueriesHeader => WikiText.F(TeamShareWindowText.QueriesHeader, _items.Count);

    public ObservableCollection<TeamCheckRow> Checks { get; } = [];

    public bool HasChecks => Checks.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    private string _changesText = string.Empty;

    [ObservableProperty]
    private string _changesHeader = string.Empty;

    [ObservableProperty]
    private string _diff = string.Empty;

    public bool HasPreview => ChangesText.Length > 0;

    public string StepCommit => WikiText.F(TeamShareWindowText.StepCommit, _items.Count);

    public string StepMerge => WikiText.L(IsGraphify ? TeamShareWindowText.StepMergeGraphify : TeamShareWindowText.StepMergeKarpathy);

    // ---------- 상태 ----------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand), nameof(PushCommand), nameof(CancelCommand))]
    private bool _isBusy;

    public bool IsIdle => !IsBusy;

    [ObservableProperty]
    private string _status = string.Empty;

    /// <summary>준비 거부·push 실패 등 마지막 결과(없으면 빈 글).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _notice = string.Empty;

    [ObservableProperty]
    private bool _noticeIsError;

    public bool HasNotice => Notice.Length > 0;

    /// <summary>push 에 성공했다(창을 닫은 뒤 내 위키 쿼리 목록을 새로 고친다).</summary>
    public bool Pushed { get; private set; }

    /// <summary>지금 준비(미리 보기) 결과. 없으면 null.</summary>
    public TeamSharePlan? Plan
    {
        get => _plan;
        private set
        {
            if (SetProperty(ref _plan, value))
            {
                PushCommand.NotifyCanExecuteChanged();
            }
        }
    }

    // ---------- 일 ----------

    private bool CanCancel() => !_pushing;

    /// <summary>「취소」: 창을 닫는다(닫힘이 준비를 지운다). 올리는 중에는 꺼진다.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => Close?.Invoke();

    /// <summary>
    /// 창이 닫혔다. 준비 중이면 멈추고(서비스가 worktree 를 지운다), 미리 보고 올리지 않았으면 준비를 지운다.
    /// push 중이면 끝까지 두고 실패했을 때만 지운다.
    /// </summary>
    public void OnClosed()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _lifetime.Cancel();
        PreviewCommand.NotifyCanExecuteChanged();
        PushCommand.NotifyCanExecuteChanged();
        if (_pushing || Pushed || Plan is not { } plan)
        {
            return;
        }

        Plan = null;
        CancelInBackground(plan);
    }

    /// <summary>미리 본 것을 버린다(팀 위키·방법·브랜치가 바뀌었다): worktree 를 지우고 검사·diff 를 비운다.</summary>
    private void Invalidate()
    {
        if (Plan is { } plan)
        {
            Plan = null;
            CancelInBackground(plan);
        }

        Checks.Clear();
        OnPropertyChanged(nameof(HasChecks));
        ChangesText = string.Empty;
        ChangesHeader = string.Empty;
        Diff = string.Empty;
        if (NoticeIsError)
        {
            Notice = string.Empty;
        }

        ResetRows();
    }

    private void CancelInBackground(TeamSharePlan plan)
    {
        if (!plan.CanPush)
        {
            return; // 거부한 계획은 서비스가 이미 지웠다
        }

        CancelTask = CancelQuietlyAsync(plan);
    }

    private async Task CancelQuietlyAsync(TeamSharePlan plan)
    {
        try
        {
            await _actions.CancelAsync(plan, CancellationToken.None).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 창을 닫으며 뒤에서 지운다: 어떤 실패도 화면을 멈추지 않고 기록만 남긴다(남은 폴더는 다음 준비가 치운다).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("팀 올리기 준비를 지우지 못했습니다: {0}", ex.GetType().Name);
        }
    }

    private void ResetRows()
    {
        Rows.Clear();
        var contrib = _target is { } t ? t.Config.ContribFolderFor(_author).TrimEnd('/') + "/" : string.Empty;
        foreach (var item in _items)
        {
            var teamPath = Plan?.Mapping.FirstOrDefault(m => string.Equals(m.RelativePath, item.RelativePath, StringComparison.Ordinal)).TeamPath;
            var target = teamPath is { Length: > 0 } ? teamPath : contrib;
            Rows.Add(new TeamShareRow(item.Document?.Question ?? item.RelativePath, target.Length > 0 ? "→ " + target : string.Empty));
        }
    }

    private void ShowNotice(string text, bool error)
    {
        NoticeIsError = error;
        Notice = text;
    }

    /// <summary>
    /// 준비 단계 알림: 만든 문맥(UI)이 있으면 거기로 넘기고, 없으면(시험) 바로 부른다.
    /// <see cref="Progress{T}"/> 는 문맥이 없으면 스레드 풀로 보내 순서가 흔들린다.
    /// </summary>
    private sealed class StageProgress(Action<TeamShareStage> handler) : IProgress<TeamShareStage>
    {
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;

        public void Report(TeamShareStage value)
        {
            if (_context is null || SynchronizationContext.Current == _context)
            {
                handler(value);
            }
            else
            {
                _context.Post(_ => handler(value), null);
            }
        }
    }
}
