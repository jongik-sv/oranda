using System.ComponentModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.Ai.Wiki.Team;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Library;

/// <summary>「내 위키 쿼리」 창의 글(한국어 원문, 영어는 <c>literals-en.json</c>). 묶은 글은 번역기가 바꾸지 않으므로 <see cref="WikiText.L"/>·<see cref="WikiText.F"/> 로 만든다.</summary>
internal static class LibraryText
{
    public const string WindowTitle = "내 위키 쿼리";
    public const string WindowTitleArea = "내 위키 쿼리 — 업무: {0} {1}";
    public const string QueriesTab = "쿼리 {0}";
    public const string PagesTab = "위키 페이지 {0} (개념 {1} · 테이블 {2})";
    public const string ShareButton = "팀에 올리기 ({0})";
    public const string All = "전체";
    public const string StatusPending = "검토 대기";
    public const string StatusMerged = "반영됨";
    public const string StatusUnreadable = "읽을 수 없음";
    public const string AreaNotFound = "{0} (찾을 수 없음)";
    public const string AreaMissingNotice = "업무 홈의 SQL 위키를 찾을 수 없습니다: {0}";
    public const string NoAreas = "SQL 위키가 없습니다. 「위키에 등록…」 이나 「업무 추가…」로 만드세요";
    public const string Counts = "쿼리 {0} · 위키 페이지 {1}";
    public const string TablesMore = "{0} 외 {1}";
    public const string KindTable = "테이블";
    public const string UnreadableNote = "형식이 틀려 읽을 수 없는 파일입니다. 폴더를 열어 고치거나 지우세요.";
    public const string NoRelatedPages = "관련 위키 페이지가 아직 없습니다";
    public const string ConfirmDelete = "「{0}」 쿼리를 지울까요? 개인 위키 기록(git)에는 남습니다.";
    public const string Reviewed = "검토 완료: {0}";
    public const string Deleted = "지웠습니다: {0}";
    public const string Moved = "「{0}」 업무로 옮겼습니다: {1}";
    public const string Opened = "편집기에서 열었습니다: {0}";
    public const string OpenFailed = "열지 못했습니다: {0}";
    public const string Refreshed = "다시 읽었습니다";
    public const string MergedChecked = "반영 확인: {0}건을 「반영됨」으로 바꿨습니다";
    public const string CheckingMerged = "팀 위키에 반영됐는지 확인하는 중…";
    public const string PageUnreadable = "페이지를 읽지 못했습니다: {0}";
    public const string Loading = "불러오는 중…";
    public const string LoadFailed = "목록을 읽지 못했습니다: {0}";
    public const string RegenerateSelected = "고른 쿼리 {0}건 다시 생성";
    public const string RegeneratePending = "목록의 검토 대기 {0}건 다시 생성";
    public const string RegenerateShortSkipped = "검토 대기 중 코드 {0}줄 이하인 {1}건은 빼고 다시 생성합니다. 그 쿼리는 하나씩 골라 다시 생성할 수 있습니다.";
    public const string ConfirmRegenerate = "사람이 검토한 쿼리 {0}건이 들어 있습니다. 질문·설명·개념을 AI 가 새로 쓰고 「검토 대기」 로 돌아갑니다. 다시 생성할까요?";
    public const string Regenerating = "다시 생성하는 중… {0}/{1}";
    public const string RegenerateTidying = "다시 생성한 쿼리를 정리하는 중… {0}/{1}";
    public const string RegenerateDone = "다시 생성 {0}건 · 실패 {1}건";
    public const string RegenerateStopped = "멈췄습니다";
}

/// <summary>
/// 「내 위키 쿼리」 창의 짧은 글. 영어 표 열쇠는 앞머리를 붙인 이 창 전용 글이다(「개인」·「올림」 같은 짧은 열쇠는 다른 화면의 같은 글까지 바꾼다).
/// axaml 은 <c>{x:Static}</c> 으로 묶는다(창을 만들 때의 언어).
/// </summary>
public static class LibraryLabels
{
    /// <summary>영어 표 열쇠(시험이 모두 표에 있는지 본다).</summary>
    internal static readonly string[] Keys = [PersonalKey, SharedKey, ConceptKey, QuestionKey, RegisteredKey];

    private const string PersonalKey = "내 위키 쿼리 · 개인";
    private const string SharedKey = "내 위키 쿼리 · 올림";
    private const string ConceptKey = "내 위키 쿼리 · 개념";
    private const string QuestionKey = "내 위키 쿼리 · 질문";
    private const string RegisteredKey = "내 위키 쿼리 · 등록일";

    /// <summary>상태 「개인」.</summary>
    public static string StatusPersonal => WikiText.Pick("개인", PersonalKey);

    /// <summary>상태 「올림」.</summary>
    public static string StatusShared => WikiText.Pick("올림", SharedKey);

    /// <summary>위키 페이지 종류 「개념」.</summary>
    public static string KindConcept => WikiText.Pick("개념", ConceptKey);

    /// <summary>목록 머리 「질문」.</summary>
    public static string Question => WikiText.Pick("질문", QuestionKey);

    /// <summary>목록 머리 「등록일」.</summary>
    public static string Registered => WikiText.Pick("등록일", RegisteredKey);
}

/// <summary>상태 거르기.</summary>
public enum MyWikiStatusFilter
{
    All,
    Personal,
    PendingReview,
    Shared,
    Merged,
    Unreadable,
}

/// <summary>업무 고르기 한 줄. 폴더가 없으면 이름 뒤에 「(찾을 수 없음)」.</summary>
public sealed record MyWikiAreaChoice(SqlWikiArea Area, bool Ready)
{
    public string Label => Ready ? Area.Name : WikiText.F(LibraryText.AreaNotFound, Area.Name);
}

/// <summary>모듈 거르기 한 줄. <see cref="Module"/> 이 null 이면 「전체」.</summary>
public sealed record MyWikiModuleChoice(string? Module, string Label);

/// <summary>상태 거르기 한 줄.</summary>
public sealed record MyWikiStatusChoice(MyWikiStatusFilter Filter, string Label);

/// <summary>쿼리 목록 한 줄. 체크는 「개인」(읽을 수 있는) 쿼리에서만 켤 수 있다(검토 대기·올림·반영됨은 팀에 올릴 수 없다).</summary>
public sealed partial class MyWikiQueryRow : ObservableObject
{
    internal MyWikiQueryRow(WikiQueryItem item)
    {
        Item = item;
        var doc = item.Document;
        Question = doc?.Question ?? Path.GetFileName(item.RelativePath);
        Module = item.Module;
        TablesText = doc is null || doc.Tables.Count == 0 ? ""
            : doc.Tables.Count == 1 ? doc.Tables[0]
            : WikiText.F(LibraryText.TablesMore, doc.Tables[0], doc.Tables.Count - 1);
        CreatedText = doc is not null
            ? doc.Created.ToString("MM-dd", CultureInfo.InvariantCulture)
            : item.Modified == DateTime.MinValue ? "" : item.Modified.ToString("MM-dd", CultureInfo.InvariantCulture);
        StatusText = doc?.Status switch
        {
            QueryStatus.Personal => LibraryLabels.StatusPersonal,
            QueryStatus.PendingReview => WikiText.L(LibraryText.StatusPending),
            QueryStatus.Shared => LibraryLabels.StatusShared,
            QueryStatus.Merged => WikiText.L(LibraryText.StatusMerged),
            _ => WikiText.L(LibraryText.StatusUnreadable),
        };
    }

    public WikiQueryItem Item { get; }

    public string RelativePath => Item.RelativePath;

    public QueryDocument? Document => Item.Document;

    public string Question { get; }

    public string Module { get; }

    /// <summary>첫 테이블 + 「외 n」.</summary>
    public string TablesText { get; }

    /// <summary>등록일 MM-dd(읽을 수 없으면 파일 수정일).</summary>
    public string CreatedText { get; }

    public string StatusText { get; }

    public bool IsReadable => Document is not null;

    public bool IsPersonal => Document?.Status == QueryStatus.Personal;

    public bool IsPending => Document?.Status == QueryStatus.PendingReview;

    public bool IsShared => Document?.Status == QueryStatus.Shared;

    public bool IsMerged => Document?.Status == QueryStatus.Merged;

    public bool IsUnreadable => Document is null;

    /// <summary>체크 상자를 켤 수 있다(개인 쿼리만).</summary>
    public bool CanCheck => IsPersonal;

    /// <summary>팀에 올릴 쿼리로 골랐다. 고를 수 없는 줄은 늘 false.</summary>
    [ObservableProperty]
    private bool _isChecked;

    internal Action? CheckedChanged { get; set; }

    partial void OnIsCheckedChanged(bool value)
    {
        if (value && !CanCheck)
        {
            IsChecked = false;
            return;
        }

        CheckedChanged?.Invoke();
    }

    internal bool Matches(string search) =>
        search.Length == 0
        || Question.Contains(search, StringComparison.OrdinalIgnoreCase)
        || Module.Contains(search, StringComparison.OrdinalIgnoreCase)
        || (Document?.Tables.Any(t => t.Contains(search, StringComparison.OrdinalIgnoreCase)) ?? false);

    internal bool Matches(MyWikiStatusFilter filter) => filter switch
    {
        MyWikiStatusFilter.Personal => IsPersonal,
        MyWikiStatusFilter.PendingReview => IsPending,
        MyWikiStatusFilter.Shared => IsShared,
        MyWikiStatusFilter.Merged => IsMerged,
        MyWikiStatusFilter.Unreadable => IsUnreadable,
        _ => true,
    };
}

/// <summary>위키 페이지(개념·테이블) 한 줄.</summary>
public sealed record MyWikiPageRow(WikiPageItem Item)
{
    public string KindText => Item.Kind == WikiPageKind.Concept ? LibraryLabels.KindConcept : WikiText.L(LibraryText.KindTable);

    public string Name => Item.Name;

    public string Summary => Item.Summary;

    public string RelativePath => Item.RelativePath;
}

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

    // ---- 읽기 ----

    /// <summary>백그라운드에서 읽은 한 벌.</summary>
    internal sealed record Snapshot(
        IReadOnlyList<WikiQueryItem> Queries, IReadOnlyList<WikiPageItem> Pages, IReadOnlyDictionary<Guid, bool> Ready, bool HasMainWiki);

    /// <summary>
    /// 지금 업무의 목록을 다시 읽는다(기다리지 않는다, <see cref="LoadTask"/>). 업무 목록(<see cref="AreasSource"/>)과 업무 폴더 준비 여부도 다시 살핀다.
    /// 고른 쿼리·페이지는 경로가 남아 있으면 그대로 고르고, 체크는 여전히 개인 쿼리면 남긴다. 읽는 동안 업무가 바뀌면 그 결과는 버린다.
    /// 고른 업무가 설정에서 빠졌으면 첫 업무를 고른다.
    /// </summary>
    internal Task<bool> Reload()
    {
        var load = ReloadAsync();
        LoadTask = load;
        return load;
    }

    /// <summary>목록 읽기(백그라운드에서 부른다). 시험은 던지는 읽기를 넣는다.</summary>
    internal Func<IReadOnlyList<SqlWikiArea>, SqlWikiArea?, Snapshot> ReadList { get; set; } = Read;

    /// <summary>읽고 반영했으면 true. 늦은 결과·실패면 false(실패 글은 상태줄에, 던지지 않는다).</summary>
    private async Task<bool> ReloadAsync()
    {
        var generation = ++_generation;

        // 설정·접속은 화면 스레드에서 지금 값을 읽어 백그라운드에 넘긴다.
        var fresh = AreasSource?.Invoke();
        List<SqlWikiArea> areas = fresh is null ? [.. Areas.Select(a => a.Area)] : [.. fresh];
        var selectedId = SelectedArea?.Area.Id;
        var selected = areas.FirstOrDefault(a => a.Id == selectedId) ?? (fresh is null ? SelectedArea?.Area : areas.FirstOrDefault());
        var connection = ActiveConnection?.Invoke();
        var read = ReadList;
        var hasTeamWiki = HasTeamWiki;
        IsLoading = true;
        Snapshot snapshot;
        try
        {
            snapshot = await Task.Run(() =>
            {
                var s = read(areas, selected);
                return s.HasMainWiki || hasTeamWiki is null || selected is null || !s.Ready.GetValueOrDefault(selected.Id)
                    ? s
                    : s with { HasMainWiki = hasTeamWiki(selected, connection) }; // 업무 설정에 팀 위키가 없어도 지금 접속의 주 위키·붙인 팀 위키로 반영 확인을 한다
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (generation == _generation && !_closing.IsCancellationRequested)
            {
                StatusText = WikiText.F(LibraryText.LoadFailed, ex.Message);
            }

            return false;
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }

        if (generation != _generation || _closing.IsCancellationRequested)
        {
            return false; // 업무가 바뀌었거나 다시 읽기가 뒤따랐다
        }

        Apply(snapshot, areas, selected);
        return true;
    }

    private static Snapshot Read(IReadOnlyList<SqlWikiArea> areas, SqlWikiArea? selected)
    {
        var ready = areas.ToDictionary(a => a.Id, a => SqlWikiLayout.Probe(a.Home) == SqlWikiHomeState.Ready);
        if (selected is null || !ready.GetValueOrDefault(selected.Id))
        {
            return new Snapshot([], [], ready, false);
        }

        return new Snapshot(
            SqlWikiCatalog.Queries(selected.SqlFolder),
            SqlWikiCatalog.Pages(selected.SqlFolder),
            ready,
            !string.IsNullOrWhiteSpace(SqlWikiConfigFile.Read(selected)?.MainWikiFolder));
    }

    private void Apply(Snapshot snapshot, IReadOnlyList<SqlWikiArea> areas, SqlWikiArea? selected)
    {
        var sameArea = SelectedArea?.Area.Id == selected?.Id;
        SyncAreas(areas, snapshot.Ready, selected);
        var keepQuery = sameArea ? SelectedQuery?.RelativePath : null; // 고른 업무가 빠져 다른 업무를 읽었으면 고른 것·체크를 넘기지 않는다
        var keepPage = sameArea ? SelectedPage?.RelativePath : null;
        var keepChecks = sameArea ? _allRows.Where(r => r.IsChecked).Select(r => r.RelativePath).ToHashSet(StringComparer.Ordinal) : [];
        foreach (var old in _allRows)
        {
            old.CheckedChanged = null;
        }

        _allRows = [.. snapshot.Queries.Select(i => new MyWikiQueryRow(i))];
        _allPages = [.. snapshot.Pages.Select(p => new MyWikiPageRow(p))];
        _hasMainWiki = snapshot.HasMainWiki;
        _moveTargets = [.. Areas.Where(a => a.Ready && a.Area.Id != SelectedArea?.Area.Id)];
        if (SelectedArea is { Ready: false } missing)
        {
            _missingNotice = true;
            StatusText = WikiText.F(LibraryText.AreaMissingNotice, missing.Area.SqlFolder);
        }
        else if (_missingNotice)
        {
            _missingNotice = false;
            StatusText = "";
        }

        foreach (var row in _allRows)
        {
            if (row.CanCheck && keepChecks.Contains(row.RelativePath)) row.IsChecked = true;
            row.CheckedChanged = OnRowChecked;
        }

        _reloading = true;
        try
        {
            var current = SelectedModule?.Module;
            Modules =
            [
                new MyWikiModuleChoice(null, WikiText.L(LibraryText.All)),
                .. _allRows.Select(r => r.Module).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(m => new MyWikiModuleChoice(m, m)),
            ];
            SelectedModule = Modules.FirstOrDefault(m => m.Module == current) ?? Modules[0];
        }
        finally
        {
            _reloading = false;
        }

        ApplyFilter();
        SelectedQuery = keepQuery is null ? null : Queries.FirstOrDefault(r => r.RelativePath == keepQuery);
        if (SelectedPage?.RelativePath != keepPage)
        {
            SelectedPage = keepPage is null ? null : Pages.FirstOrDefault(p => p.RelativePath == keepPage);
        }

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CountsText));
        OnPropertyChanged(nameof(PagesTabText));
        OnPropertyChanged(nameof(CanShowRefreshMerged));
        OnPropertyChanged(nameof(MoveTargets));
        OnPropertyChanged(nameof(CanOpenMoveMenu));
        OnRowChecked();
        OpenFolderCommand.NotifyCanExecuteChanged();
        MoveCommand.NotifyCanExecuteChanged();
        RefreshMergedCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 업무 목록(이름·홈·더하기·빼기)이나 준비 여부가 바뀌었으면 업무 목록을 새 값으로 바꾸고 읽은 업무를 고른다(콤보가 잠시 되돌려 쓰는 값은 무시한다).
    /// </summary>
    private void SyncAreas(IReadOnlyList<SqlWikiArea> areas, IReadOnlyDictionary<Guid, bool> ready, SqlWikiArea? selected)
    {
        List<MyWikiAreaChoice> next = [.. areas.Select(a => new MyWikiAreaChoice(a, ready.GetValueOrDefault(a.Id)))];
        var chosen = next.FirstOrDefault(a => a.Area.Id == selected?.Id);
        if (next.SequenceEqual(Areas) && Equals(SelectedArea, chosen))
        {
            return;
        }

        _syncingAreas = true;
        try
        {
            Areas = next;
            SelectedArea = chosen;
        }
        finally
        {
            _syncingAreas = false;
        }
    }

    /// <summary>
    /// 찾기·모듈·상태로 거른다. 목록은 한 번에 바꾸고, 걸러져 안 보이게 된 줄의 체크는 지운다(보이지 않는 줄을 올리거나 정리하지 않게).
    /// </summary>
    private void ApplyFilter()
    {
        var search = SearchText.Trim();
        var module = SelectedModule?.Module;
        var status = SelectedStatus?.Filter ?? MyWikiStatusFilter.All;
        var keep = SelectedQuery;
        var keepPage = SelectedPage;
        List<MyWikiQueryRow> shown = [.. _allRows.Where(r => (module is null || r.Module == module) && r.Matches(status) && r.Matches(search))];
        foreach (var hidden in _allRows.Where(r => r.IsChecked).Except(shown))
        {
            hidden.IsChecked = false;
        }

        Queries = shown;
        Pages = [.. _allPages.Where(p => search.Length == 0
            || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || p.Summary.Contains(search, StringComparison.OrdinalIgnoreCase))];

        // 목록을 바꾸면 묶인 ListBox 가 고른 줄을 null 로 되돌려 쓴다: 남아 있는 줄이면 다시 고른다.
        SelectedQuery = keep is not null && Queries.Contains(keep) ? keep : null;
        var page = keepPage is not null && Pages.Contains(keepPage) ? keepPage : null;
        if (!ReferenceEquals(SelectedPage, page))
        {
            SelectedPage = page;
        }
    }

    private void OnRowChecked()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(ShareText));
        ShareCommand.NotifyCanExecuteChanged();
        ReIngestCommand.NotifyCanExecuteChanged();
        NotifyRegenerate();
    }

    private SqlWikiArea? ReadyArea => SelectedArea is { Ready: true } a ? a.Area : null;

    private bool CanChange => !IsBusy && !IsIngesting && !IsLoading && ReadyArea is not null;

    /// <summary>창이 상태줄에 보일 실패로 바꾸는 예외(파일·git·등록 서비스). 다시 정리와 파일 작업이 같은 목록을 쓴다.</summary>
    private static bool IsExpected(Exception ex) => ex is IOException or UnauthorizedAccessException or InvalidOperationException or WikiRegisterException;

    // ---- 단추 ----

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (await Reload().ConfigureAwait(true) && !_missingNotice) StatusText = WikiText.L(LibraryText.Refreshed);
    }

    private bool CanRefresh() => !IsBusy && !IsLoading;

    [RelayCommand(CanExecute = nameof(CanOpenInEditor))]
    private void OpenInEditor()
    {
        if (SelectedQuery is not { Document: { } doc } || OpenSql is not { } open) return;
        StatusText = open(doc.Question, doc.Sql)
            ? WikiText.F(LibraryText.Opened, doc.Question)
            : WikiText.F(LibraryText.OpenFailed, doc.Question);
    }

    private bool CanOpenInEditor() => OpenSql is not null && SelectedQuery is { IsReadable: true };

    [RelayCommand(CanExecute = nameof(CanMarkReviewed))]
    private Task MarkReviewedAsync() => RunAsync(async (area, ct) =>
    {
        var row = SelectedQuery!;
        var outcome = await _service.MarkReviewedAsync(area, row.RelativePath, _author, ct).ConfigureAwait(true);
        StatusText = outcome.Ok ? Noted(WikiText.F(LibraryText.Reviewed, row.Question), outcome.Note) : WikiText.L(outcome.Message);
    });

    private bool CanMarkReviewed() => CanChange && SelectedQuery is { IsPending: true };

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteAsync() => RunAsync(async (area, ct) =>
    {
        var row = SelectedQuery!;
        if (Confirm is not { } confirm || !await confirm(WikiText.F(LibraryText.ConfirmDelete, row.Question)).ConfigureAwait(true))
        {
            return;
        }

        var outcome = await _service.DeleteAsync(area, row.RelativePath, _author, ct).ConfigureAwait(true);
        StatusText = outcome.Ok ? Noted(WikiText.F(LibraryText.Deleted, row.Question), outcome.Note) : WikiText.L(outcome.Message);
    });

    private bool CanDelete() => CanChange && SelectedQuery is not null;

    [RelayCommand(CanExecute = nameof(CanMove))]
    private Task MoveAsync(MyWikiAreaChoice? target) => RunAsync(async (area, ct) =>
    {
        if (target is null) return;
        var row = SelectedQuery!;
        var result = await _service.MoveAsync(area, target.Area, row.RelativePath, _author, ct).ConfigureAwait(true);
        StatusText = result.NewRelativePath is not null && result.Ok
            ? Noted(WikiText.F(LibraryText.Moved, target.Area.Name, row.Question), result.Note)
            : WikiText.L(result.Message);
    });

    /// <summary>성공 글 뒤에 기록 안내(git 없음 등)를 정보로 붙인다. 안내가 없으면 그대로.</summary>
    private static string Noted(string done, string? note) => string.IsNullOrEmpty(note) ? done : done + " · " + note;

    private bool CanMove(MyWikiAreaChoice? target) => CanChange && SelectedQuery is { IsReadable: true } && (target is null ? MoveTargets.Count > 0 : target.Area.Id != ReadyArea?.Id);

    [RelayCommand(CanExecute = nameof(CanReIngest))]
    private async Task ReIngestAsync()
    {
        if (ReadyArea is not { } area || ReIngest is not { } reIngest) return;
        var paths = IngestPaths();
        if (paths.Count == 0) return;
        IsIngesting = true;
        StatusText = WikiText.L(RegisterText.Ingesting);
        WikiIngestOutcome outcome;
        try
        {
            outcome = await reIngest(area, paths, new UiProgress(this), CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            outcome = new WikiIngestOutcome(WikiIngestState.Failed, ex.Message);
        }
        finally
        {
            IsIngesting = false;
        }

        var text = IngestText(outcome);
        if (_closing.IsCancellationRequested)
        {
            NotifyClosed?.Invoke(text, outcome.State == WikiIngestState.Failed);
            return;
        }

        StatusText = text;
        await Reload().ConfigureAwait(true);
    }

    private bool CanReIngest() => ReIngest is not null && !IsBusy && !IsIngesting && !IsLoading && ReadyArea is not null && IngestPaths().Count > 0;

    /// <summary>다시 정리할 쿼리: 체크한 쿼리가 있으면 그것, 없으면 고른 쿼리(읽을 수 있는 것만).</summary>
    private List<string> IngestPaths()
    {
        var checkedRows = _allRows.Where(r => r.IsChecked).Select(r => r.RelativePath).ToList();
        if (checkedRows.Count > 0) return checkedRows;
        return SelectedQuery is { IsReadable: true } row ? [row.RelativePath] : [];
    }

    // ---- 다시 생성 ----

    private CancellationTokenSource? _regenerating;

    /// <summary>체크한 쿼리(없으면 고른 쿼리) 가운데 다시 생성할 수 있는 것.</summary>
    private List<MyWikiQueryRow> RegenerateTargets()
    {
        var picked = _allRows.Where(r => r.IsChecked).ToList();
        return [.. (picked.Count > 0 ? picked : SelectedQuery is { } row ? [row] : []).Where(r => WikiRegisterFlow.CanRegenerate(r.Document))];
    }

    /// <summary>
    /// 한꺼번에 다시 생성할 때 건너뛰는 짧은 쿼리의 코드 줄 상한(<see cref="SqlCodeLines.ShortMax"/>, 사용자 결정 2026-12-17·18: 자동 등록과 같다).
    /// 고른 쿼리를 다시 생성하는 것은 막지 않는다. 시험은 0 으로 둬 짧은 SQL 로도 확인한다.
    /// </summary>
    internal int ShortMax { get; set; } = SqlCodeLines.ShortMax;

    /// <summary>지금 목록에 보이는(찾기·모듈·상태로 거른) 「검토 대기」 쿼리 가운데 짧은 쿼리(코드 <see cref="ShortMax"/> 줄 이하)를 뺀 것.</summary>
    private List<MyWikiQueryRow> PendingTargets() => [.. Queries.Where(r => r.IsPending && !IsShort(r))];

    /// <summary>목록의 검토 대기 가운데 짧아서 한꺼번에 다시 생성하지 않는 쿼리 수.</summary>
    private int ShortPendingCount() => Queries.Count(r => r.IsPending && IsShort(r));

    private bool IsShort(MyWikiQueryRow row) => row.Document is { } doc && SqlCodeLines.Count(doc.Sql) <= ShortMax;

    /// <summary>한꺼번에 다시 생성할 때 빼는 짧은 쿼리 안내. 없으면 빈 글.</summary>
    public string RegenerateShortText => ShortPendingCount() is var count and > 0 ? WikiText.F(LibraryText.RegenerateShortSkipped, ShortMax, count) : string.Empty;

    public bool HasRegenerateShortText => RegenerateShortText.Length > 0;

    public string RegenerateSelectedText => WikiText.F(LibraryText.RegenerateSelected, RegenerateTargets().Count);

    public string RegeneratePendingText => WikiText.F(LibraryText.RegeneratePending, PendingTargets().Count);

    /// <summary>「다시 생성…」 의 고르기를 열 수 있다.</summary>
    public bool CanOpenRegenerate => Regenerate is not null && CanChange && (RegenerateTargets().Count > 0 || PendingTargets().Count > 0);

    private bool CanRegenerateSelected() => Regenerate is not null && CanChange && Model.IsValid && RegenerateTargets().Count > 0;

    private bool CanRegeneratePending() => Regenerate is not null && CanChange && Model.IsValid && PendingTargets().Count > 0;

    [RelayCommand(CanExecute = nameof(CanRegenerateSelected))]
    private Task RegenerateSelectedAsync() => RegenerateAsync(RegenerateTargets());

    [RelayCommand(CanExecute = nameof(CanRegeneratePending))]
    private Task RegeneratePendingAsync() => RegenerateAsync(PendingTargets());

    /// <summary>다시 생성을 멈춘다: 처리 중인 쿼리는 그대로 두고, 이미 쓴 것은 정리한 뒤 멈춘다.</summary>
    [RelayCommand(CanExecute = nameof(IsRegenerating))]
    private void StopRegenerate() => _regenerating?.Cancel();

    /// <summary>다시 생성하는 중(「멈추기」 를 보인다).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopRegenerateCommand))]
    private bool _isRegenerating;

    /// <summary>고른 줄·목록·바쁨이 바뀌면 다시 생성 단추의 글과 켜짐을 다시 살핀다.</summary>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(SelectedQuery) or nameof(Queries) or nameof(IsLoading) or nameof(IsBusy) or nameof(IsIngesting))
        {
            NotifyRegenerate();
        }
    }

    private void NotifyRegenerate()
    {
        OnPropertyChanged(nameof(RegenerateSelectedText));
        OnPropertyChanged(nameof(RegeneratePendingText));
        OnPropertyChanged(nameof(RegenerateShortText));
        OnPropertyChanged(nameof(HasRegenerateShortText));
        OnPropertyChanged(nameof(CanOpenRegenerate));
        RegenerateSelectedCommand.NotifyCanExecuteChanged();
        RegeneratePendingCommand.NotifyCanExecuteChanged();
    }

    private async Task RegenerateAsync(List<MyWikiQueryRow> rows)
    {
        if (rows.Count == 0 || ReadyArea is not { } area || Regenerate is not { } regenerate)
        {
            return;
        }

        if (rows.Count(r => r.IsPersonal) is var reviewed and > 0
            && (Confirm is not { } confirm || !await confirm(WikiText.F(LibraryText.ConfirmRegenerate, reviewed)).ConfigureAwait(true)))
        {
            return;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token); // 창을 닫으면 멈춘다
        _regenerating = stop;
        IsIngesting = true;
        IsRegenerating = true;
        WikiRegenerateOutcome outcome;
        try
        {
            await Model.SaveAsync(CancellationToken.None).ConfigureAwait(true);
            outcome = await regenerate(area, [.. rows.Select(r => r.RelativePath)], new StepProgress(this), stop.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            outcome = new WikiRegenerateOutcome(0, 0, null) { Stopped = true };
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            outcome = new WikiRegenerateOutcome(0, 0, ex.Message);
        }
        finally
        {
            _regenerating = null;
            IsRegenerating = false;
            IsIngesting = false;
        }

        var text = RegenerateText(outcome);
        if (_closing.IsCancellationRequested)
        {
            NotifyClosed?.Invoke(text, outcome.Failed > 0);
            return;
        }

        StatusText = text;
        await Reload().ConfigureAwait(true);
    }

    private static string RegenerateText(WikiRegenerateOutcome outcome) => string.Join(" · ", new[]
    {
        outcome.Stopped ? WikiText.L(LibraryText.RegenerateStopped) : null,
        outcome.Done + outcome.Failed > 0 || outcome.Note is null ? WikiText.F(LibraryText.RegenerateDone, outcome.Done, outcome.Failed) : null,
        outcome.Left > 0 ? WikiText.F(RegisterText.ValuesLeft, outcome.Left) : null,
        outcome.Note,
    }.Where(t => !string.IsNullOrEmpty(t)));

    /// <summary>다시 생성의 진행을 화면 스레드에서 상태줄에 쓴다. 끝난 뒤 늦게 온 것은 버린다.</summary>
    private sealed class StepProgress(MyWikiQueriesViewModel owner) : IProgress<WikiRegenerateStep>
    {
        public void Report(WikiRegenerateStep value)
        {
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);

            void Apply()
            {
                if (owner.IsRegenerating)
                {
                    owner.StatusText = WikiText.F(value.Ingesting ? LibraryText.RegenerateTidying : LibraryText.Regenerating, value.Current, value.Total);
                }
            }
        }
    }

    private static string IngestText(WikiIngestOutcome outcome) => outcome.State switch
    {
        WikiIngestState.Running => WikiText.L(RegisterText.Ingesting),
        WikiIngestState.Done => WikiText.L(RegisterText.IngestDone),
        WikiIngestState.Failed => WikiText.F(RegisterText.IngestFailed, outcome.Message),
        _ => outcome.Message,
    };

    /// <summary>진행 알림을 화면 스레드에서 상태줄에 쓴다. 정리가 끝난 뒤 늦게 온 알림은 버린다.</summary>
    private sealed class UiProgress(MyWikiQueriesViewModel owner) : IProgress<WikiIngestOutcome>
    {
        public void Report(WikiIngestOutcome value)
        {
            if (value.State != WikiIngestState.Running) return; // 끝 결과는 돌려받은 값으로 쓴다
            if (Dispatcher.UIThread.CheckAccess()) Apply();
            else Dispatcher.UIThread.Post(Apply);

            void Apply()
            {
                if (owner.IsIngesting) owner.StatusText = WikiText.L(RegisterText.Ingesting);
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private void OpenFolder()
    {
        if (ReadyArea is not { } area || OpenPath is not { } open) return;
        var folder = SelectedQuery is { } row
            ? Path.GetDirectoryName(Path.Combine(area.SqlFolder, row.RelativePath.Replace('/', Path.DirectorySeparatorChar)))!
            : area.SqlFolder;
        if (!open(folder)) StatusText = WikiText.F(LibraryText.OpenFailed, folder);
    }

    private bool CanOpenFolder() => !IsLoading && ReadyArea is not null; // 첫 읽기 전에는 업무 폴더가 있는지 모른다

    [RelayCommand(CanExecute = nameof(CanAutoRegister))]
    private Task AutoRegisterAsync() => OpenAutoRegister?.Invoke() ?? Task.CompletedTask;

    private bool CanAutoRegister() => OpenAutoRegister is not null && !IsBusy;

    [RelayCommand(CanExecute = nameof(CanShare))]
    private Task ShareAsync() => RunAsync(async (area, _) =>
    {
        var picked = _allRows.Where(r => r.IsChecked && r.CanCheck).Select(r => r.Item).ToList();
        if (picked.Count == 0 || ShareToTeam is not { } share) return;
        await share(picked, area).ConfigureAwait(true);
    });

    private bool CanShare() => ShareToTeam is not null && CheckedCount > 0 && CanChange;

    [RelayCommand(CanExecute = nameof(CanRefreshMerged))]
    private Task RefreshMergedAsync() => RunAsync(async (area, ct) =>
    {
        if (RefreshMerged is not { } refresh) return;
        StatusText = WikiText.L(LibraryText.CheckingMerged);
        var check = await refresh(area, ct).ConfigureAwait(true);
        StatusText = Noted(WikiText.F(LibraryText.MergedChecked, check.Changed), check.Note);
    });

    private bool CanRefreshMerged() => RefreshMerged is not null && CanChange;

    /// <summary>파일을 바꾸는 일 하나: 그동안 단추를 끄고, 끝나면 목록을 다시 읽는다. 실패 글은 상태줄에.</summary>
    private async Task RunAsync(Func<SqlWikiArea, CancellationToken, Task> work)
    {
        if (IsBusy || ReadyArea is not { } area) return;
        IsBusy = true;
        try
        {
            await work(area, _closing.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_closing.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }

        if (!_closing.IsCancellationRequested) await Reload().ConfigureAwait(true);
    }

    /// <summary>창이 닫혔다: 기다리는 파일 작업을 멈춘다. 이미 시작한 「다시 정리」 는 끝까지 하고 결과를 <see cref="NotifyClosed"/> 로 알린다.</summary>
    public void Stop() => _closing.Cancel();

    public void Dispose() => _closing.Dispose();
}
