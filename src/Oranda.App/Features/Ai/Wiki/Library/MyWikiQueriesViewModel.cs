using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.Ai.Wiki.Team;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>
/// 「내 위키 쿼리」 창(설계 2d, 시안 ②): 업무의 개인 SQL 위키 쿼리·위키 페이지를 보이고 거르며, 고른 쿼리를 편집기에서 열기·검토 완료·다시 정리·다른 업무로 옮기기·지우기·폴더 열기를 한다.
/// 파일을 바꾸는 일은 <see cref="WikiRegisterService"/> 가 업무 잠금 안에서 하고, 일마다 목록을 다시 읽는다(고른 줄은 경로가 남아 있으면 그대로 고른다).
/// 목록 읽기·업무 폴더 살피기·페이지 본문 읽기는 모두 백그라운드에서 하고 화면 스레드에서 결과만 반영한다(늦게 온 결과는 버린다).
/// 밖에서 파일이 바뀌면 「새로 고침」 으로 다시 읽는다(감시하지 않는다).
/// </summary>
public sealed partial class MyWikiQueriesViewModel : ObservableObject, IDisposable
{
    private readonly WikiRegisterService _service;
    private readonly string _author;
    private readonly CancellationTokenSource _closing = new();
    private List<MyWikiQueryRow> _allRows = [];
    private List<MyWikiPageRow> _allPages = [];
    private IReadOnlyList<MyWikiAreaChoice> _moveTargets = [];
    private bool _hasMainWiki;
    private bool _reloading;
    private bool _syncingAreas;
    private bool _missingNotice;
    private int _generation;
    private int _pageGeneration;

    public MyWikiQueriesViewModel(WikiRegisterService service, IReadOnlyList<SqlWikiArea> areas, SqlWikiArea? initial, string author)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(areas);
        _service = service;
        _author = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim();
        _areas = [.. areas.Select(a => new MyWikiAreaChoice(a, Ready: true))]; // 폴더 살피기는 첫 읽기가 한다
        Statuses =
        [
            new(MyWikiStatusFilter.All, WikiText.L(LibraryText.All)),
            new(MyWikiStatusFilter.Personal, LibraryLabels.StatusPersonal),
            new(MyWikiStatusFilter.PendingReview, WikiText.L(LibraryText.StatusPending)),
            new(MyWikiStatusFilter.Shared, LibraryLabels.StatusShared),
            new(MyWikiStatusFilter.Merged, WikiText.L(LibraryText.StatusMerged)),
            new(MyWikiStatusFilter.Unreadable, WikiText.L(LibraryText.StatusUnreadable)),
        ];
        _selectedStatus = Statuses[0];
        _modules = [new MyWikiModuleChoice(null, WikiText.L(LibraryText.All))];
        _selectedModule = _modules[0];
        _selectedArea = _areas.FirstOrDefault(a => a.Area.Id == initial?.Id) ?? (_areas.Count > 0 ? _areas[0] : null);
        Reload(); // 기다리지 않는다(LoadTask)
    }

    // ---- 밖에서 잇는 것(앱은 MyWikiQueriesCommands, 시험은 가짜) ----

    /// <summary>「편집기에서 열기」: 제목·SQL 로 새 SQL 탭(바인드 없이, 접속 없이). 열었으면 true. null 이면 단추가 꺼진다.</summary>
    public Func<string, string, bool>? OpenSql
    {
        get => _openSql;
        set
        {
            _openSql = value;
            OpenInEditorCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<string, string, bool>? _openSql;

    /// <summary>폴더·파일을 OS 로 연다(앱은 <c>FileLauncher.Open</c>).</summary>
    public Func<string, bool>? OpenPath { get; set; }

    /// <summary>
    /// 「다시 정리」(앱은 접속에 기대지 않는 <see cref="WikiRegisterFlow.ReIngestAsync(SqlWikiArea, IReadOnlyList{string}, IProgress{WikiIngestOutcome}?, CancellationToken)"/>:
    /// 늘 값 가림, 전역 AI 차단·위키 사용 확인). null 이면 단추가 꺼진다.
    /// </summary>
    public Func<SqlWikiArea, IReadOnlyList<string>, IProgress<WikiIngestOutcome>?, CancellationToken, Task<WikiIngestOutcome>>? ReIngest
    {
        get => _reIngest;
        set
        {
            _reIngest = value;
            ReIngestCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<SqlWikiArea, IReadOnlyList<string>, IProgress<WikiIngestOutcome>?, CancellationToken, Task<WikiIngestOutcome>>? _reIngest;

    /// <summary>「다시 생성」(앱은 <see cref="WikiRegisterFlow.RegenerateAsync"/>). null 이면 단추가 꺼진다.</summary>
    public Func<SqlWikiArea, IReadOnlyList<string>, IProgress<WikiRegenerateStep>?, CancellationToken, Task<WikiRegenerateOutcome>>? Regenerate
    {
        get => _regenerate;
        set
        {
            _regenerate = value;
            NotifyRegenerate();
        }
    }

    private Func<SqlWikiArea, IReadOnlyList<string>, IProgress<WikiRegenerateStep>?, CancellationToken, Task<WikiRegenerateOutcome>>? _regenerate;

    /// <summary>다시 생성·다시 정리에 쓸 모델. 다시 생성을 시작할 때 저장한다.</summary>
    public WikiModelChoice Model
    {
        get => _model;
        set
        {
            _model = value ?? throw new ArgumentNullException(nameof(value));
            _model.PropertyChanged += (_, _) => NotifyRegenerate();
            OnPropertyChanged();
        }
    }

    private WikiModelChoice _model = new(null, null);

    /// <summary>「SQL 파일로 자동 등록…」 창을 연다. null 이면 단추가 꺼진다.</summary>
    public Func<Task>? OpenAutoRegister
    {
        get => _openAutoRegister;
        set
        {
            _openAutoRegister = value;
            AutoRegisterCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<Task>? _openAutoRegister;

    /// <summary>예/아니요 확인(지우기). null 이면 「아니요」로 본다(묻지 않고 지우지 않는다).</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    /// <summary>「팀에 올리기 (N)」: 고른 개인 쿼리와 업무로 팀 올리기를 연다(Task 6 이 채운다). null 이면 단추가 꺼진다(보이기는 한다).</summary>
    public Func<IReadOnlyList<WikiQueryItem>, SqlWikiArea, Task>? ShareToTeam
    {
        get => _shareToTeam;
        set
        {
            _shareToTeam = value;
            ShareCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<IReadOnlyList<WikiQueryItem>, SqlWikiArea, Task>? _shareToTeam;

    /// <summary>「반영 확인」: 팀 위키 기본 브랜치에 들어간 쿼리를 「반영됨」으로 바꾸고 바꾼 수·안내를 돌려준다(Task 4). null 이면 단추를 숨긴다.</summary>
    public Func<SqlWikiArea, CancellationToken, Task<TeamMergeCheck>>? RefreshMerged
    {
        get => _refreshMerged;
        set
        {
            _refreshMerged = value;
            OnPropertyChanged(nameof(CanShowRefreshMerged));
            RefreshMergedCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<SqlWikiArea, CancellationToken, Task<TeamMergeCheck>>? _refreshMerged;

    /// <summary>
    /// 업무 설정(<c>MainWikiFolder</c>)에 팀 위키가 없을 때 이 업무의 팀 위키를 따로 찾을 수 있는가(업무, 읽기를 시작할 때의 활성 접속 → 있음).
    /// 목록을 읽을 때 백그라운드에서 부른다(접속은 화면 스레드에서 <see cref="ActiveConnection"/> 으로 미리 읽어 넘긴다). null 이면 업무 설정만 본다. 참이면 「반영 확인」 을 보인다.
    /// </summary>
    public Func<SqlWikiArea, Guid?, bool>? HasTeamWiki { get; set; }

    /// <summary>지금 활성 편집기 탭의 접속(화면 스레드에서 읽기마다 부른다). null 이면 접속 없음.</summary>
    public Func<Guid?>? ActiveConnection { get; set; }

    /// <summary>
    /// 설정의 지금 업무 목록(화면 스레드에서 읽기마다 부른다): 「업무 관리」 에서 바꾼 이름·홈·더하기·빼기를 다음 읽기에 보인다.
    /// null 이면 만들 때 받은 목록을 그대로 쓴다.
    /// </summary>
    public Func<IReadOnlyList<SqlWikiArea>>? AreasSource { get; set; }

    /// <summary>창이 닫힌 뒤 끝난 「다시 정리」 결과를 앱 상태줄에 알린다(글, 실패 여부). null 이면 알리지 않는다.</summary>
    public Action<string, bool>? NotifyClosed { get; set; }

    // ---- 위 막대 ----

    /// <summary>설정의 업무들. 준비 여부(<see cref="MyWikiAreaChoice.Ready"/>)는 읽을 때마다 다시 살핀다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAreas), nameof(HasNoAreas))]
    private IReadOnlyList<MyWikiAreaChoice> _areas;

    public bool HasAreas => Areas.Count > 0;

    public bool HasNoAreas => Areas.Count == 0;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "화면 바인딩은 인스턴스 속성을 본다.")]
    public string NoAreasText => WikiText.L(LibraryText.NoAreas);

    [ObservableProperty]
    private MyWikiAreaChoice? _selectedArea;

    partial void OnSelectedAreaChanged(MyWikiAreaChoice? oldValue, MyWikiAreaChoice? newValue)
    {
        if (_syncingAreas || oldValue?.Area.Id == newValue?.Area.Id)
        {
            return; // 준비 여부만 바뀐 같은 업무(또는 목록을 바꾸는 동안 콤보가 되돌려 쓴 값)
        }

        foreach (var row in _allRows)
        {
            row.IsChecked = false;
        }

        // 다른 업무의 줄로 일하지 않게 바로 비우고 새로 읽는다.
        SelectedQuery = null;
        SelectedPage = null;
        _allRows = [];
        _allPages = [];
        _moveTargets = [];
        _hasMainWiki = false;
        ApplyFilter();
        Reload();
    }

    public string Title => SelectedArea is { } a
        ? WikiText.F(LibraryText.WindowTitleArea, a.Area.Name, a.Area.SqlFolder)
        : WikiText.L(LibraryText.WindowTitle);

    /// <summary>찾기(질문·테이블·모듈, 대소문자 무시).</summary>
    [ObservableProperty]
    private string _searchText = "";

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    [ObservableProperty]
    private IReadOnlyList<MyWikiModuleChoice> _modules;

    [ObservableProperty]
    private MyWikiModuleChoice? _selectedModule;

    partial void OnSelectedModuleChanged(MyWikiModuleChoice? value)
    {
        if (!_reloading) ApplyFilter();
    }

    public IReadOnlyList<MyWikiStatusChoice> Statuses { get; }

    [ObservableProperty]
    private MyWikiStatusChoice? _selectedStatus;

    partial void OnSelectedStatusChanged(MyWikiStatusChoice? value) => ApplyFilter();

    public string ShareText => WikiText.F(LibraryText.ShareButton, CheckedCount);

    public int CheckedCount => _allRows.Count(r => r.IsChecked);

    /// <summary>「반영 확인」 을 보인다: 이어졌고 업무에 팀 위키 폴더가 있다(읽을 때 한 번 살핀 값).</summary>
    public bool CanShowRefreshMerged => RefreshMerged is not null && ReadyArea is not null && _hasMainWiki;

    // ---- 목록 ----

    /// <summary>거른 쿼리 줄. 거를 때마다 목록을 한 번에 바꾼다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QueriesTabText))]
    private IReadOnlyList<MyWikiQueryRow> _queries = [];

    /// <summary>거른 위키 페이지 줄.</summary>
    [ObservableProperty]
    private IReadOnlyList<MyWikiPageRow> _pages = [];

    public string QueriesTabText => WikiText.F(LibraryText.QueriesTab, Queries.Count);

    public string PagesTabText => WikiText.F(
        LibraryText.PagesTab, _allPages.Count, _allPages.Count(p => p.Item.Kind == WikiPageKind.Concept), _allPages.Count(p => p.Item.Kind == WikiPageKind.Table));

    /// <summary>0 = 쿼리, 1 = 위키 페이지.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsQueriesTab), nameof(IsPagesTab), nameof(HasQueryDetail), nameof(HasPageDetail), nameof(HasNoDetail))]
    private int _selectedTabIndex;

    public bool IsQueriesTab => SelectedTabIndex == 0;

    public bool IsPagesTab => SelectedTabIndex == 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQueryDetail), nameof(DetailQuestion), nameof(DetailMeta), nameof(DetailDescription), nameof(HasDetailDescription),
        nameof(DetailSql), nameof(RelatedPages), nameof(HasRelatedPages), nameof(HasNoRelatedPages), nameof(IsDetailUnreadable),
        nameof(HasNoDetail), nameof(CanOpenMoveMenu))]
    [NotifyCanExecuteChangedFor(nameof(OpenInEditorCommand), nameof(MarkReviewedCommand), nameof(ReIngestCommand), nameof(MoveCommand), nameof(DeleteCommand))]
    private MyWikiQueryRow? _selectedQuery;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPageDetail), nameof(PageTitle), nameof(HasNoDetail))]
    private MyWikiPageRow? _selectedPage;

    partial void OnSelectedPageChanged(MyWikiPageRow? value)
    {
        var generation = ++_pageGeneration;
        PageBody = "";
        if (value is null || ReadyArea is not { } area)
        {
            PageLoadTask = Task.CompletedTask;
            return;
        }

        PageLoadTask = LoadPageAsync(area, value, generation);
    }

    /// <summary>고른 위키 페이지 본문 읽기(시험이 기다린다).</summary>
    public Task PageLoadTask { get; private set; } = Task.CompletedTask;

    private async Task LoadPageAsync(SqlWikiArea area, MyWikiPageRow page, int generation)
    {
        var path = Path.Combine(area.SqlFolder, page.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        var text = await Task.Run(() =>
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return WikiText.F(LibraryText.PageUnreadable, ex.Message);
            }
        }).ConfigureAwait(true);
        if (generation == _pageGeneration)
        {
            PageBody = text;
        }
    }

    // ---- 자세히 ----

    public bool HasQueryDetail => IsQueriesTab && SelectedQuery is not null;

    public bool HasPageDetail => IsPagesTab && SelectedPage is not null;

    public bool HasNoDetail => !HasQueryDetail && !HasPageDetail;

    public string DetailQuestion => SelectedQuery?.Question ?? "";

    public string DetailMeta
    {
        get
        {
            if (SelectedQuery is not { } row || SelectedArea is not { } area) return "";
            var doc = row.Document;
            return doc is null
                ? string.Join(" · ", area.Area.Name, row.RelativePath)
                : string.Join(" · ", area.Area.Name, doc.Author, doc.Created.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), row.RelativePath);
        }
    }

    public string DetailDescription => SelectedQuery is { Document: null } ? WikiText.L(LibraryText.UnreadableNote) : SelectedQuery?.Document?.Description ?? "";

    public bool HasDetailDescription => DetailDescription.Length > 0;

    public bool IsDetailUnreadable => SelectedQuery is { Document: null };

    public string DetailSql => SelectedQuery?.Document?.Sql ?? "";

    /// <summary>쿼리의 개념·테이블에 해당하는 위키 페이지(이름 대소문자 무시).</summary>
    public IReadOnlyList<MyWikiPageRow> RelatedPages
    {
        get
        {
            if (SelectedQuery?.Document is not { } doc) return [];
            return
            [
                .. _allPages.Where(p =>
                    (p.Item.Kind == WikiPageKind.Concept && doc.Concepts.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                    || (p.Item.Kind == WikiPageKind.Table && doc.Tables.Contains(p.Name, StringComparer.OrdinalIgnoreCase))),
            ];
        }
    }

    public bool HasRelatedPages => RelatedPages.Count > 0;

    public bool HasNoRelatedPages => SelectedQuery?.Document is not null && RelatedPages.Count == 0;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "화면 바인딩은 인스턴스 속성을 본다.")]
    public string NoRelatedPagesText => WikiText.L(LibraryText.NoRelatedPages);

    /// <summary>「다른 업무로 옮기기…」 에 보일 업무(지금 업무 말고 SQL 위키가 준비된 것). 읽을 때 한 번 살핀 값.</summary>
    public IReadOnlyList<MyWikiAreaChoice> MoveTargets => _moveTargets;

    public string PageTitle => SelectedPage is { } p ? p.KindText + " · " + p.Name : "";

    /// <summary>고른 위키 페이지 본문(백그라운드에서 읽는다).</summary>
    [ObservableProperty]
    private string _pageBody = "";

    // ---- 상태줄 ----

    [ObservableProperty]
    private string _statusText = "";

    /// <summary>목록을 읽는 중.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountsText), nameof(IsWorking), nameof(CanOpenMoveMenu))]
    [NotifyCanExecuteChangedFor(nameof(MarkReviewedCommand), nameof(ReIngestCommand), nameof(MoveCommand), nameof(DeleteCommand), nameof(ShareCommand),
        nameof(RefreshMergedCommand), nameof(RefreshCommand), nameof(OpenFolderCommand))]
    private bool _isLoading;

    /// <summary>상태줄 오른쪽: 읽는 중이면 「불러오는 중…」, 아니면 「쿼리 N · 위키 페이지 M」.</summary>
    public string CountsText => IsLoading ? WikiText.L(LibraryText.Loading) : WikiText.F(LibraryText.Counts, _allRows.Count, _allPages.Count);

    /// <summary>지금(또는 마지막) 목록 읽기. 시험이 기다린다.</summary>
    public Task LoadTask { get; private set; } = Task.CompletedTask;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MarkReviewedCommand), nameof(ReIngestCommand), nameof(MoveCommand), nameof(DeleteCommand), nameof(ShareCommand),
        nameof(RefreshMergedCommand), nameof(RefreshCommand), nameof(AutoRegisterCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MarkReviewedCommand), nameof(ReIngestCommand), nameof(MoveCommand), nameof(DeleteCommand), nameof(ShareCommand),
        nameof(RefreshMergedCommand))]
    private bool _isIngesting;

    public bool IsWorking => IsBusy || IsIngesting || IsLoading;

    partial void OnIsBusyChanged(bool value)
    {
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(CanOpenMoveMenu));
    }

    partial void OnIsIngestingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsWorking));
        OnPropertyChanged(nameof(CanOpenMoveMenu));
    }

    /// <summary>「다른 업무로 옮기기…」 메뉴를 열 수 있다(고른 쿼리를 읽을 수 있고 옮길 업무가 있다).</summary>
    public bool CanOpenMoveMenu => CanMove(null);

    /// <summary>창이 닫혔다: 기다리는 파일 작업을 멈춘다. 이미 시작한 「다시 정리」 는 끝까지 하고 결과를 <see cref="NotifyClosed"/> 로 알린다.</summary>
    public void Stop() => _closing.Cancel();

    public void Dispose() => _closing.Dispose();
}
