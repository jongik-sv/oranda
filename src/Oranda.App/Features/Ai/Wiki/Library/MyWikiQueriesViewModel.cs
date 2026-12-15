using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.Core.Ai.Wiki.Register;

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
    public const string StatusPersonal = "개인";
    public const string StatusPending = "검토 대기";
    public const string StatusShared = "올림";
    public const string StatusMerged = "반영됨";
    public const string StatusUnreadable = "읽을 수 없음";
    public const string AreaNotFound = "{0} (찾을 수 없음)";
    public const string AreaMissingNotice = "업무 홈의 SQL 위키를 찾을 수 없습니다: {0}";
    public const string NoAreas = "SQL 위키가 없습니다. 「위키에 등록…」 이나 「업무 추가…」로 만드세요";
    public const string Counts = "쿼리 {0} · 위키 페이지 {1}";
    public const string TablesMore = "{0} 외 {1}";
    public const string KindConcept = "개념";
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
        StatusText = WikiText.L(doc?.Status switch
        {
            QueryStatus.Personal => LibraryText.StatusPersonal,
            QueryStatus.PendingReview => LibraryText.StatusPending,
            QueryStatus.Shared => LibraryText.StatusShared,
            QueryStatus.Merged => LibraryText.StatusMerged,
            _ => LibraryText.StatusUnreadable,
        });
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
    public string KindText => WikiText.L(Item.Kind == WikiPageKind.Concept ? LibraryText.KindConcept : LibraryText.KindTable);

    public string Name => Item.Name;

    public string Summary => Item.Summary;

    public string RelativePath => Item.RelativePath;
}

/// <summary>
/// 「내 위키 쿼리」 창(설계 2d, 시안 ②): 업무의 개인 SQL 위키 쿼리·위키 페이지를 보이고 거르며, 고른 쿼리를 편집기에서 열기·검토 완료·다시 정리·다른 업무로 옮기기·지우기·폴더 열기를 한다.
/// 파일을 바꾸는 일은 <see cref="WikiRegisterService"/> 가 업무 잠금 안에서 하고, 일마다 목록을 다시 읽는다(고른 줄은 경로가 남아 있으면 그대로 고른다).
/// 밖에서 파일이 바뀌면 「새로 고침」 으로 다시 읽는다(감시하지 않는다).
/// </summary>
public sealed partial class MyWikiQueriesViewModel : ObservableObject, IDisposable
{
    private readonly WikiRegisterService _service;
    private readonly string _author;
    private readonly CancellationTokenSource _closing = new();
    private List<MyWikiQueryRow> _allRows = [];
    private List<MyWikiPageRow> _allPages = [];
    private bool _reloading;
    private bool _missingNotice;

    public MyWikiQueriesViewModel(WikiRegisterService service, IReadOnlyList<SqlWikiArea> areas, SqlWikiArea? initial, string author)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(areas);
        _service = service;
        _author = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim();
        Areas = [.. areas.Select(a => new MyWikiAreaChoice(a, SqlWikiLayout.Probe(a.Home) == SqlWikiHomeState.Ready))];
        Statuses =
        [
            new(MyWikiStatusFilter.All, WikiText.L(LibraryText.All)),
            new(MyWikiStatusFilter.Personal, WikiText.L(LibraryText.StatusPersonal)),
            new(MyWikiStatusFilter.PendingReview, WikiText.L(LibraryText.StatusPending)),
            new(MyWikiStatusFilter.Shared, WikiText.L(LibraryText.StatusShared)),
            new(MyWikiStatusFilter.Merged, WikiText.L(LibraryText.StatusMerged)),
            new(MyWikiStatusFilter.Unreadable, WikiText.L(LibraryText.StatusUnreadable)),
        ];
        _selectedStatus = Statuses[0];
        _modules = [new MyWikiModuleChoice(null, WikiText.L(LibraryText.All))];
        _selectedModule = _modules[0];
        _selectedArea = Areas.FirstOrDefault(a => a.Area.Id == initial?.Id) ?? (Areas.Count > 0 ? Areas[0] : null);
        Reload();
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

    /// <summary>「다시 정리」(앱은 <see cref="WikiRegisterFlow.ReIngestAsync"/>: AI 관문을 거친다). null 이면 단추가 꺼진다.</summary>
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

    /// <summary>「팀에 올리기 (N)」: 고른 개인 쿼리와 업무로 팀 올리기를 연다(Task 6 이 채운다). null 이면 단추가 꺼진다.</summary>
    public Func<IReadOnlyList<WikiQueryItem>, SqlWikiArea, Task>? ShareToTeam
    {
        get => _shareToTeam;
        set
        {
            _shareToTeam = value;
            ShareCommand.NotifyCanExecuteChanged();
            OnPropertyChanged(nameof(CanShowShare));
        }
    }

    private Func<IReadOnlyList<WikiQueryItem>, SqlWikiArea, Task>? _shareToTeam;

    /// <summary>「반영 확인」: 팀 위키 기본 브랜치에 들어간 쿼리를 「반영됨」으로 바꾸고 바꾼 수를 돌려준다(Task 4). null 이면 단추를 숨긴다.</summary>
    public Func<SqlWikiArea, CancellationToken, Task<int>>? RefreshMerged
    {
        get => _refreshMerged;
        set
        {
            _refreshMerged = value;
            OnPropertyChanged(nameof(CanShowRefreshMerged));
            RefreshMergedCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<SqlWikiArea, CancellationToken, Task<int>>? _refreshMerged;

    /// <summary>창이 닫힌 뒤 끝난 「다시 정리」 결과를 앱 상태줄에 알린다(글, 실패 여부). null 이면 알리지 않는다.</summary>
    public Action<string, bool>? NotifyClosed { get; set; }

    // ---- 위 막대 ----

    /// <summary>설정의 업무들.</summary>
    public IReadOnlyList<MyWikiAreaChoice> Areas { get; }

    public bool HasAreas => Areas.Count > 0;

    public bool HasNoAreas => Areas.Count == 0;

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822", Justification = "화면 바인딩은 인스턴스 속성을 본다.")]
    public string NoAreasText => WikiText.L(LibraryText.NoAreas);

    [ObservableProperty]
    private MyWikiAreaChoice? _selectedArea;

    partial void OnSelectedAreaChanged(MyWikiAreaChoice? value)
    {
        foreach (var row in _allRows)
        {
            row.IsChecked = false;
        }

        SelectedQuery = null;
        SelectedPage = null;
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

    public bool CanShowShare => ShareToTeam is not null;

    public string ShareText => WikiText.F(LibraryText.ShareButton, CheckedCount);

    public int CheckedCount => _allRows.Count(r => r.IsChecked);

    public bool CanShowRefreshMerged => RefreshMerged is not null && SelectedArea is { Ready: true } a && HasMainWiki(a.Area);

    // ---- 목록 ----

    public ObservableCollection<MyWikiQueryRow> Queries { get; } = [];

    public ObservableCollection<MyWikiPageRow> Pages { get; } = [];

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
        nameof(DetailSql), nameof(RelatedPages), nameof(HasRelatedPages), nameof(HasNoRelatedPages), nameof(IsDetailUnreadable), nameof(MoveTargets),
        nameof(HasNoDetail), nameof(CanOpenMoveMenu))]
    [NotifyCanExecuteChangedFor(nameof(OpenInEditorCommand), nameof(MarkReviewedCommand), nameof(ReIngestCommand), nameof(MoveCommand), nameof(DeleteCommand))]
    private MyWikiQueryRow? _selectedQuery;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPageDetail), nameof(PageBody), nameof(PageTitle), nameof(HasNoDetail))]
    private MyWikiPageRow? _selectedPage;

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

    /// <summary>「다른 업무로 옮기기…」 에 보일 업무(지금 업무 말고 SQL 위키가 준비된 것).</summary>
    public IReadOnlyList<MyWikiAreaChoice> MoveTargets =>
        [.. Areas.Where(a => a.Area.Id != SelectedArea?.Area.Id && SqlWikiLayout.Probe(a.Area.Home) == SqlWikiHomeState.Ready)];

    public string PageTitle => SelectedPage is { } p ? p.KindText + " · " + p.Name : "";

    public string PageBody
    {
        get
        {
            if (SelectedPage is not { } page || SelectedArea is not { } area) return "";
            try
            {
                return File.ReadAllText(Path.Combine(area.Area.SqlFolder, page.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return WikiText.F(LibraryText.PageUnreadable, ex.Message);
            }
        }
    }

    // ---- 상태줄 ----

    [ObservableProperty]
    private string _statusText = "";

    public string CountsText => WikiText.F(LibraryText.Counts, _allRows.Count, _allPages.Count);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MarkReviewedCommand), nameof(ReIngestCommand), nameof(MoveCommand), nameof(DeleteCommand), nameof(ShareCommand),
        nameof(RefreshMergedCommand), nameof(RefreshCommand), nameof(AutoRegisterCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(MarkReviewedCommand), nameof(ReIngestCommand), nameof(MoveCommand), nameof(DeleteCommand), nameof(ShareCommand),
        nameof(RefreshMergedCommand))]
    private bool _isIngesting;

    public bool IsWorking => IsBusy || IsIngesting;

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

    /// <summary>지금 업무의 목록을 다시 읽는다. 고른 쿼리·페이지는 경로가 남아 있으면 그대로 고르고, 체크는 여전히 개인 쿼리면 남긴다.</summary>
    internal void Reload()
    {
        var keepQuery = SelectedQuery?.RelativePath;
        var keepPage = SelectedPage?.RelativePath;
        var keepChecks = _allRows.Where(r => r.IsChecked).Select(r => r.RelativePath).ToHashSet(StringComparer.Ordinal);
        foreach (var old in _allRows)
        {
            old.CheckedChanged = null;
        }

        if (SelectedArea is { Ready: true } area)
        {
            _allRows = [.. SqlWikiCatalog.Queries(area.Area.SqlFolder).Select(i => new MyWikiQueryRow(i))];
            _allPages = [.. SqlWikiCatalog.Pages(area.Area.SqlFolder).Select(p => new MyWikiPageRow(p))];
            if (_missingNotice) StatusText = "";
            _missingNotice = false;
        }
        else
        {
            _allRows = [];
            _allPages = [];
            _missingNotice = SelectedArea is not null;
            StatusText = SelectedArea is { } missing ? WikiText.F(LibraryText.AreaMissingNotice, missing.Area.SqlFolder) : "";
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
        SelectedPage = keepPage is null ? null : Pages.FirstOrDefault(p => p.RelativePath == keepPage);
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(CountsText));
        OnPropertyChanged(nameof(PagesTabText));
        OnPropertyChanged(nameof(CanShowRefreshMerged));
        OnPropertyChanged(nameof(MoveTargets));
        OnPropertyChanged(nameof(CanOpenMoveMenu));
        OnRowChecked();
        OpenFolderCommand.NotifyCanExecuteChanged();
    }

    private void ApplyFilter()
    {
        var search = SearchText.Trim();
        var module = SelectedModule?.Module;
        var status = SelectedStatus?.Filter ?? MyWikiStatusFilter.All;
        var keep = SelectedQuery;
        Queries.Clear();
        foreach (var row in _allRows.Where(r => (module is null || r.Module == module) && r.Matches(status) && r.Matches(search)))
        {
            Queries.Add(row);
        }

        var keepPage = SelectedPage;
        Pages.Clear();
        foreach (var page in _allPages.Where(p => search.Length == 0
            || p.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
            || p.Summary.Contains(search, StringComparison.OrdinalIgnoreCase)))
        {
            Pages.Add(page);
        }

        // 목록을 비우면 묶인 ListBox 가 고른 줄을 null 로 되돌려 쓴다: 남아 있는 줄이면 다시 고른다.
        SelectedQuery = keep is not null && Queries.Contains(keep) ? keep : null;
        SelectedPage = keepPage is not null && Pages.Contains(keepPage) ? keepPage : null;
        OnPropertyChanged(nameof(QueriesTabText));
    }

    private void OnRowChecked()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(ShareText));
        ShareCommand.NotifyCanExecuteChanged();
        ReIngestCommand.NotifyCanExecuteChanged();
    }

    private static bool HasMainWiki(SqlWikiArea area) => !string.IsNullOrWhiteSpace(SqlWikiConfigFile.Read(area)?.MainWikiFolder);

    private SqlWikiArea? ReadyArea => SelectedArea is { Ready: true } a ? a.Area : null;

    private bool CanChange => !IsBusy && !IsIngesting && ReadyArea is not null;

    // ---- 단추 ----

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private void Refresh()
    {
        Reload();
        StatusText = WikiText.L(LibraryText.Refreshed);
    }

    private bool CanRefresh() => !IsBusy;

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
        StatusText = outcome.Ok ? WikiText.F(LibraryText.Reviewed, row.Question) : WikiText.L(outcome.Message);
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
        StatusText = outcome.Ok ? WikiText.F(LibraryText.Deleted, row.Question) : WikiText.L(outcome.Message);
    });

    private bool CanDelete() => CanChange && SelectedQuery is not null;

    [RelayCommand(CanExecute = nameof(CanMove))]
    private Task MoveAsync(MyWikiAreaChoice? target) => RunAsync(async (area, ct) =>
    {
        if (target is null) return;
        var row = SelectedQuery!;
        var result = await _service.MoveAsync(area, target.Area, row.RelativePath, _author, ct).ConfigureAwait(true);
        StatusText = result.NewRelativePath is not null && result.Ok
            ? WikiText.F(LibraryText.Moved, target.Area.Name, row.Question)
            : WikiText.L(result.Message);
    });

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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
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
        Reload();
    }

    private bool CanReIngest() => ReIngest is not null && !IsBusy && !IsIngesting && ReadyArea is not null && IngestPaths().Count > 0;

    /// <summary>다시 정리할 쿼리: 체크한 쿼리가 있으면 그것, 없으면 고른 쿼리(읽을 수 있는 것만).</summary>
    private List<string> IngestPaths()
    {
        var checkedRows = _allRows.Where(r => r.IsChecked).Select(r => r.RelativePath).ToList();
        if (checkedRows.Count > 0) return checkedRows;
        return SelectedQuery is { IsReadable: true } row ? [row.RelativePath] : [];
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

    private bool CanOpenFolder() => ReadyArea is not null;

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
        var changed = await refresh(area, ct).ConfigureAwait(true);
        StatusText = WikiText.F(LibraryText.MergedChecked, changed);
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or WikiRegisterException)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }

        if (!_closing.IsCancellationRequested) Reload();
    }

    /// <summary>창이 닫혔다: 기다리는 파일 작업을 멈춘다. 이미 시작한 「다시 정리」 는 끝까지 하고 결과를 <see cref="NotifyClosed"/> 로 알린다.</summary>
    public void Stop() => _closing.Cancel();

    public void Dispose() => _closing.Dispose();
}
