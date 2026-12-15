using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.DataTransfer;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Team;

/// <summary>「팀에 올리기」 창 글(한국어 원문 + literals-en.json 영어, <see cref="WikiText.L"/>·<see cref="WikiText.F"/> 로 보인다).</summary>
public static class TeamShareWindowText
{
    public const string NoTeamWiki = "팀 위키가 없습니다. 위키 칩의 「위키 붙이기…」로 팀 위키를 붙이세요";
    public const string NotRepository = "팀 위키 폴더가 git 저장소가 아니거나 origin 원격이 없습니다: {0}";
    public const string InspectFailed = "팀 위키를 살피지 못했습니다: {0}";
    public const string MainWikiName = "업무 설정의 팀 위키";
    public const string TagActive = "지금 접속의 주 위키";
    public const string Inspecting = "팀 위키 살피는 중…";
    public const string Preparing = "올릴 준비 중…";
    public const string Fetching = "팀 위키 받는 중…";
    public const string Remote = "{0} · 기본 브랜치 {1}";
    public const string KindGraphify = "graphify 위키";
    public const string KindKarpathy = "karpathy 위키";
    public const string KindFromFile = "oranda-wiki.json 에 적힌 종류";
    public const string KindDetectedGraphify = "자동 판별 (graphify-out/ 있음)";
    public const string KindDetectedKarpathy = "자동 판별 (graphify-out/ 없음)";
    public const string MethodAi = "AI 로 맞추기";
    public const string MethodRegisterNote = "{0}으로 팀 형식에 맞춤";
    public const string MethodAiNote = "AI 가 팀 쿼리 문서 형식에 맞춤";
    public const string MethodCopyNote = "파일을 그대로 넣음";
    public const string QueriesHeader = "올릴 쿼리 {0}개";
    public const string ChangesHeader = "바뀐 파일 {0}개";
    public const string StepCommit = "쿼리 {0}개 넣고 커밋 → 브랜치 푸시 (강제 푸시 안 함)";
    public const string StepMergeGraphify = "바뀐 파일 미리 보기 → 확인하면 푸시 → GitLab 머지 요청 화면 열기 (본문에 「머지 뒤 graphify 재빌드」 자동 기재) → 「올림」";
    public const string StepMergeKarpathy = "바뀐 파일 미리 보기 → 확인하면 푸시 → GitLab 머지 요청 화면 열기 (본문에 「머지 뒤 위키 넣기(ingest)」 자동 기재) → 「올림」";
    public const string NoUrl = "브랜치를 올렸습니다: {0}. 팀 위키 저장소에서 머지 요청을 만드세요";
    public const string UrlNotOpened = "브랜치를 올렸으나 머지 요청 화면을 열지 못했습니다. 아래 주소를 복사해 브라우저에서 여세요:\n{0}";
    public const string AlreadyOpen = "팀에 올리기 창이 이미 열려 있습니다. 끝내거나 닫은 뒤 다시 고르세요";
}

/// <summary>
/// 짧은 화면 글. 보이는 한국어는 시안 그대로 두고, 영어 표(literals-en.json)의 열쇠는 이 창에만 쓰는 구체적인 한국어로 둔다:
/// 「원격」·「경고」 같은 짧은 열쇠를 표에 넣으면 다른 화면의 같은 글까지 바뀐다(예: 「지우기」 = Clear).
/// 창의 axaml 은 <c>{x:Static}</c> 으로 묶는다(창을 만들 때의 언어).
/// </summary>
public static class TeamShareLabels
{
    /// <summary>영어 표 열쇠(시험이 모두 표에 있는지 본다).</summary>
    internal static readonly string[] Keys =
    [
        TeamWikiKey, RemoteKey, KindKey, BranchKey, StepsKey, TagMainKey, ConvertingKey, PushingKey,
        MethodRegisterKey, MethodCopyKey, BadgeOkKey, BadgeWarnKey, BadgeErrorKey,
    ];

    private const string TeamWikiKey = "팀에 올리기 · 팀 위키";
    private const string RemoteKey = "팀에 올리기 · 원격";
    private const string KindKey = "팀에 올리기 · 종류 · 맞춤";
    private const string BranchKey = "팀에 올리기 · 새 브랜치";
    private const string StepsKey = "팀에 올리기 · 하는 일";
    private const string TagMainKey = "팀에 올리기 · 업무 설정";
    private const string ConvertingKey = "팀에 올리기 · 변환 중…";
    private const string PushingKey = "팀에 올리기 · 올리는 중…";
    private const string MethodRegisterKey = "팀에 올리기 · 등록 명령";
    private const string MethodCopyKey = "팀에 올리기 · 그대로 복사";
    private const string BadgeOkKey = "팀 위키 검사 · 통과";
    private const string BadgeWarnKey = "팀 위키 검사 · 경고";
    private const string BadgeErrorKey = "팀 위키 검사 · 오류";

    public static string TeamWiki => Pick("팀 위키", TeamWikiKey);

    public static string Remote => Pick("원격", RemoteKey);

    public static string Kind => Pick("종류 · 맞춤", KindKey);

    public static string Branch => Pick("새 브랜치", BranchKey);

    public static string Steps => Pick("하는 일", StepsKey);

    public static string TagMain => Pick("업무 설정", TagMainKey);

    public static string Converting => Pick("변환 중…", ConvertingKey);

    public static string Pushing => Pick("올리는 중…", PushingKey);

    public static string MethodRegister => Pick("등록 명령", MethodRegisterKey);

    public static string MethodCopy => Pick("그대로 복사", MethodCopyKey);

    public static string BadgeOk => Pick("통과", BadgeOkKey);

    public static string BadgeWarn => Pick("경고", BadgeWarnKey);

    public static string BadgeError => Pick("오류", BadgeErrorKey);

    /// <summary>영어 화면이면 <paramref name="key"/> 의 영어, 아니면 <paramref name="korean"/>.</summary>
    private static string Pick(string korean, string key) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(key, out var english) ? english : korean;
}

/// <summary>「팀 위키」 고르기 한 줄.</summary>
/// <param name="Label">보이는 글(이름 · 폴더 (표시)).</param>
/// <param name="Folder">팀 위키 폴더.</param>
public sealed record TeamWikiChoice(string Label, string Folder)
{
    public override string ToString() => Label;
}

/// <summary>맞춤 방법 고르기 한 줄.</summary>
public sealed record TeamMethodChoice(TeamShareMethod Method, string Label, string Note)
{
    public override string ToString() => Label;
}

/// <summary>올릴 쿼리 한 줄: 질문 → 대상 경로(준비 전에는 기여 폴더).</summary>
public sealed record TeamShareRow(string Question, string Target);

/// <summary>팀 위키 검사 한 줄. 아이콘 대신 「통과/경고/오류」 글 표(테마 색).</summary>
public sealed record TeamCheckRow(string Level, string Badge, string Message, string? Query)
{
    public bool IsOk => Level == "ok";

    public bool IsWarn => Level == "warn";

    public bool IsError => !IsOk && !IsWarn;

    public bool HasQuery => !string.IsNullOrEmpty(Query);
}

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

    // ---------- 팀 위키 고르기 후보 ----------

    /// <summary>
    /// 팀 위키 후보: 업무 설정의 <paramref name="mainWikiFolder"/> + 붙인 위키 항목 중 업무 SQL 위키가 아닌 것(같은 폴더는 한 번).
    /// 처음 = 「반영 확인」 과 같은 고르기(<see cref="TeamShareCommands.DefaultTeamFolder"/>: 업무 설정의 팀 위키 → 지금 접속의 주 위키 → 첫 것). 하나도 없으면 빈 목록과 null.
    /// </summary>
    public static (IReadOnlyList<TeamWikiChoice> Choices, TeamWikiChoice? Initial) WikiChoices(AiWikiSettings wiki, string? mainWikiFolder, Guid? connectionId)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        var entries = wiki.Entries.Where(e => !string.IsNullOrWhiteSpace(e.Folder) && !WikiScopePlanner.IsAreaEntry(wiki, e)).ToList();
        var active = wiki.ActiveFor(connectionId);
        var main = string.IsNullOrWhiteSpace(mainWikiFolder) ? null : mainWikiFolder.Trim();
        var folders = new List<string>();
        if (main is not null)
        {
            folders.Add(main);
        }

        foreach (var entry in entries.Where(e => !folders.Any(f => WikiNames.SameFolder(f, e.Folder))))
        {
            folders.Add(entry.Folder);
        }

        var choices = new List<TeamWikiChoice>();
        foreach (var folder in folders)
        {
            var entry = entries.FirstOrDefault(e => WikiNames.SameFolder(e.Folder, folder));
            var isMain = main is not null && WikiNames.SameFolder(folder, main);
            var isActive = active is not null && entry is not null && WikiNames.SameFolder(active.Folder, folder);
            var tags = new List<string>();
            if (isMain)
            {
                tags.Add(TeamShareLabels.TagMain);
            }

            if (isActive)
            {
                tags.Add(WikiText.L(TeamShareWindowText.TagActive));
            }

            var name = entry?.Name ?? WikiText.L(TeamShareWindowText.MainWikiName);
            var label = $"{name} · {Shorten(folder)}" + (tags.Count > 0 ? $" ({string.Join(", ", tags)})" : string.Empty);
            choices.Add(new TeamWikiChoice(label, folder));
        }

        var preferred = TeamShareCommands.TeamFolderFor(wiki, main, connectionId);
        return (choices, choices.FirstOrDefault(c => preferred is not null && WikiNames.SameFolder(c.Folder, preferred)) ?? choices.FirstOrDefault());
    }

    /// <summary>집 폴더 앞머리를 <c>~</c> 로 줄인 표시용 경로.</summary>
    private static string Shorten(string folder)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return home.Length > 1 && folder.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal) ? "~" + folder[home.Length..] : folder;
    }

    // ---------- 일 ----------

    /// <summary>처음 고른 팀 위키를 살핀다(창을 열 때 한 번).</summary>
    public Task LoadAsync()
    {
        InspectTask = InspectAsync();
        return InspectTask;
    }

    private async Task InspectAsync()
    {
        var choice = SelectedWiki;
        ApplyTarget(null);
        TargetError = string.Empty;
        if (choice is null)
        {
            return;
        }

        TeamShareTarget? target;
        IsBusy = true;
        Status = WikiText.L(TeamShareWindowText.Inspecting);
        try
        {
            target = await _actions.InspectAsync(choice.Folder, _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (TeamGitMissingException)
        {
            if (ReferenceEquals(choice, SelectedWiki))
            {
                TargetError = WikiText.L(TeamText.GitMissing); // 저장소가 아니라는 안내와 가린다: git 을 설치해야 한다
            }

            return;
        }
#pragma warning disable CA1031 // 서비스·git 의 어떤 실패도 창(과 앱)을 멈추지 않고 까닭을 보인다. 처리기 없는 UI 예외는 앱을 끈다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            if (ReferenceEquals(choice, SelectedWiki))
            {
                TargetError = WikiText.F(TeamShareWindowText.InspectFailed, TeamShareNames.ScrubText(ex.Message));
            }

            return;
        }
        finally
        {
            IsBusy = false;
            Status = string.Empty;
        }

        if (!ReferenceEquals(choice, SelectedWiki) || _closed)
        {
            return; // 살피는 동안 다른 팀 위키를 골랐다
        }

        if (target is null)
        {
            TargetError = WikiText.F(TeamShareWindowText.NotRepository, choice.Folder);
            return;
        }

        ApplyTarget(target);
    }

    private void ApplyTarget(TeamShareTarget? target)
    {
        _target = target;
        _applying = true;
        try
        {
            Methods.Clear();
            AiNote = string.Empty;
            if (target is not null)
            {
                if (target.Config.RegisterCommand is { Count: > 0 } command)
                {
                    Methods.Add(new TeamMethodChoice(TeamShareMethod.RegisterCommand, TeamShareLabels.MethodRegister,
                        WikiText.F(TeamShareWindowText.MethodRegisterNote, CommandName(command))));
                }

                var aiBlocked = _actions.AiBlockedReason(target);
                if (aiBlocked is null)
                {
                    Methods.Add(new TeamMethodChoice(TeamShareMethod.AiAdapt, WikiText.L(TeamShareWindowText.MethodAi), WikiText.L(TeamShareWindowText.MethodAiNote)));
                }
                else
                {
                    AiNote = aiBlocked;
                }

                Methods.Add(new TeamMethodChoice(TeamShareMethod.PlainCopy, TeamShareLabels.MethodCopy, WikiText.L(TeamShareWindowText.MethodCopyNote)));
            }

            SelectedMethod = Methods.FirstOrDefault(m => m.Method == target?.Method) ?? Methods.LastOrDefault();
        }
        finally
        {
            _applying = false;
        }

        OnPropertyChanged(nameof(HasTarget));
        OnPropertyChanged(nameof(RemoteText));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(KindNote));
        OnPropertyChanged(nameof(StepMerge));
        ResetRows();
        PreviewCommand.NotifyCanExecuteChanged();
    }

    /// <summary>등록 명령의 보일 이름: 마지막 인자(옵션 아닌 것)의 파일 이름. 예: <c>register.py</c>.</summary>
    private static string CommandName(IReadOnlyList<string> command)
    {
        var last = command.LastOrDefault(a => !a.StartsWith('-')) ?? command[^1];
        var name = Path.GetFileName(last.Replace('\\', '/').TrimEnd('/').Split('/')[^1]);
        return name.Length > 0 ? name : last;
    }

    private bool CanPreview() =>
        !IsBusy && !Pushed && _target is not null && SelectedMethod is not null && _items.Count > 0 && !HasBranchError && !_closed;

    /// <summary>「바뀐 파일 미리 보기」: 전용 worktree 에 바꾸고 검사·diff 를 본다. UI 문맥에서 서비스를 바로 부른다(AI 맞춤 사용 확인 창).</summary>
    [RelayCommand(CanExecute = nameof(CanPreview))]
    private async Task PreviewAsync()
    {
        if (IsBusy || _closed || Pushed || _target is not { } target || SelectedMethod is not { } method)
        {
            return; // 이미 도는 중(같은 명령을 겹쳐 불렀다)
        }

        Invalidate();
        Notice = string.Empty;
        IsBusy = true;
        Status = WikiText.L(TeamShareWindowText.Preparing); // AI 맞춤이면 사용 확인 창이 먼저 뜬다: 받기는 Fetching 알림 뒤에

        // 앞선 미리 보기의 worktree·브랜치를 다 지운 뒤 준비한다(같은 이름을 두고 다투지 않게). 지우기는 던지지 않는다.
        await CancelTask.ConfigureAwait(true);
        var progress = new StageProgress(stage => Status = stage == TeamShareStage.Converting ? TeamShareLabels.Converting : WikiText.L(TeamShareWindowText.Fetching));
        TeamSharePlan plan;
        try
        {
            plan = await _actions.PrepareAsync(target with { Method = method.Method }, _area, _items, _author, Branch, progress, _lifetime.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // 창을 닫았다: 서비스가 worktree 를 지웠다
        }
#pragma warning disable CA1031 // 서비스는 뜻밖의 실패를 다시 던진다(worktree 는 지운 뒤): 창이 까닭을 보이고 다시 미리 볼 수 있게 한다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            ShowNotice(WikiText.F(TeamText.PrepareFailed, TeamShareNames.ScrubText(ex.Message)), error: true);
            return;
        }
        finally
        {
            IsBusy = false;
            Status = string.Empty;
        }

        if (_closed)
        {
            CancelInBackground(plan); // 준비가 끝나기 전에 창을 닫았다
            return;
        }

        ApplyPlan(plan);
    }

    private void ApplyPlan(TeamSharePlan plan)
    {
        Plan = plan;
        _applying = true;
        try
        {
            Branch = plan.Branch; // 겹치면 서비스가 -2… 를 붙였다
        }
        finally
        {
            _applying = false;
        }

        Checks.Clear();
        foreach (var check in plan.Checks)
        {
            Checks.Add(new TeamCheckRow(check.Level, Badge(check.Level), check.Message, QuestionOf(check.Source)));
        }

        OnPropertyChanged(nameof(HasChecks));
        ResetRows();
        ChangesHeader = WikiText.F(TeamShareWindowText.ChangesHeader, plan.Changes.Count);
        ChangesText = string.Join("\n", plan.Changes.Select(c => $"{c.Status}  {c.Path}"));
        Diff = plan.Diff;
        if (plan.Refusal is { Length: > 0 } refusal)
        {
            ShowNotice(refusal, error: true);
        }
    }

    private static string Badge(string level) => level switch
    {
        "ok" => TeamShareLabels.BadgeOk,
        "warn" => TeamShareLabels.BadgeWarn,
        _ => TeamShareLabels.BadgeError,
    };

    private string? QuestionOf(string? source) =>
        source is null ? null : _items.FirstOrDefault(i => string.Equals(i.RelativePath, source, StringComparison.Ordinal)) is { } item
            ? item.Document?.Question ?? item.RelativePath
            : source;

    private bool CanPush() => !IsBusy && !Pushed && !_closed && Plan is { CanPush: true };

    /// <summary>「올리고 머지 요청 열기」: 기록·push 뒤 머지 요청 주소를 열고 창을 닫는다. 실패면 까닭을 보이고 창을 남겨 다시 올릴 수 있다.</summary>
    [RelayCommand(CanExecute = nameof(CanPush))]
    private async Task PushAsync()
    {
        if (_pushing || IsBusy || Pushed || Plan is not { CanPush: true } plan)
        {
            return; // 이미 올리는 중(같은 명령을 겹쳐 불렀다)
        }

        Notice = string.Empty;
        _pushing = true;
        IsBusy = true;
        Status = TeamShareLabels.Pushing;
        TeamShareResult result;
        try
        {
            // 원격에 올리는 중에는 창을 닫아도 멈추지 않는다(반쯤 올린 채 남기지 않는다).
            result = await _actions.PushAsync(plan, _area, _author, CancellationToken.None).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 어떤 실패도 창을 남겨 다시 올릴 수 있게 한다(토큰을 쓰지 않으므로 취소 예외도 뜻밖의 실패다).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            result = new TeamShareResult(false, WikiText.F(TeamText.PushFailed, TeamShareNames.ScrubText(ex.Message)), null);
        }
        finally
        {
            _pushing = false;
            IsBusy = false;
            Status = string.Empty;
        }

        if (!result.Ok)
        {
            if (_closed)
            {
                Notify?.Invoke(result.Message, true);
                CancelInBackground(plan);
                return;
            }

            ShowNotice(result.Message, error: true);
            return;
        }

        Pushed = true;
        Plan = null; // 서비스가 worktree 를 지웠다: 닫을 때 다시 지우지 않는다
        var url = result.MergeRequestUrl;
        var opened = url is not null && OpenUrl(url);
        var text = opened ? result.Message
            : url is not null ? WikiText.F(TeamShareWindowText.UrlNotOpened, url) // 열지 못한 주소는 복사할 수 있게 창에 남긴다
            : WikiText.F(TeamShareWindowText.NoUrl, plan.Branch);
        var marking = result.Marking;
        if (marking is not null && !marking.IsCompleted)
        {
            await Task.WhenAny(marking, Task.Delay(MarkGrace)).ConfigureAwait(true);
        }

        if (marking is null || marking.IsCompleted)
        {
            var mark = marking is null ? null : await marking.ConfigureAwait(true);
            var extra = MarkText(mark);
            var failed = mark is { Ok: false };
            if (extra is not null)
            {
                text += "\n" + extra;
            }

            ShowNotice(text, error: failed);
            Notify?.Invoke(text, failed);
            if (AfterPush is { } after)
            {
                AfterPushTask = AfterPushQuietlyAsync(after);
            }
        }
        else
        {
            // 정리(AI)가 업무 잠금을 쥐고 있다: 올림은 끝났다고 먼저 알리고, 표시는 끝나면 알린 뒤 목록을 새로 고친다.
            text += "\n" + WikiText.L(TeamText.MarkPending);
            ShowNotice(text, error: false);
            Notify?.Invoke(text, false);
            AfterPushTask = FinishMarkingAsync(marking);
        }

        if (!_closed && (opened || url is null))
        {
            Close?.Invoke();
        }
    }

    /// <summary>올림 표시 결과의 덧붙일 글: 실패면 까닭, 기록만 못 남겼으면 안내, 그 밖에는 null.</summary>
    private static string? MarkText(WikiFileOutcome? mark) =>
        mark is null ? null : !mark.Ok ? mark.Message : string.IsNullOrEmpty(mark.Note) ? null : mark.Note;

    /// <summary>기다리던 올림 표시가 끝나면 알리고(창이 열려 있으면 안내에도 붙인다) 내 위키 쿼리 목록을 새로 고친다.</summary>
    private async Task FinishMarkingAsync(Task<WikiFileOutcome> marking)
    {
        var mark = await marking.ConfigureAwait(true); // 서비스는 던지지 않는다
        var text = MarkText(mark) ?? WikiText.L(TeamText.MarkDone);
        Notify?.Invoke(text, !mark.Ok);
        if (!_closed)
        {
            ShowNotice(Notice + "\n" + text, error: NoticeIsError || !mark.Ok);
        }

        if (AfterPush is { } after)
        {
            await AfterPushQuietlyAsync(after).ConfigureAwait(true);
        }
    }

    private static async Task AfterPushQuietlyAsync(Func<Task> after)
    {
        try
        {
            await after().ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 올린 뒤 목록 새로 고침: 실패해도 올림은 끝났다. 기록만 남긴다.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("팀에 올린 뒤 내 위키 쿼리 목록을 새로 고치지 못했습니다: {0}", ex.GetType().Name);
        }
    }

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
