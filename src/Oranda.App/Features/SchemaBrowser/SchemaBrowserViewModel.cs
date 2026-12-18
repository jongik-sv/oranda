using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.App.Shell.Composition;
using Oranda.App.Shell.Settings;
using Avalonia.Threading;
using Oranda.Core.Events;
using Oranda.Core.Extensibility;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.SchemaBrowser;

/// <summary>
/// <c>oranda.panel.schemaBrowser</c> — 스키마별 객체 트리(지연 로딩) · 필터 · 접속별 즐겨찾기 · 편집기로 이름/SELECT/열 목록 넣기 (TSK-07-02).
/// 데이터는 <see cref="IMetadataProvider"/> 만 쓴다(읽기). 편집기와는 <see cref="IEditorContext"/> 로만 닿는다.
/// </summary>
[OrandaToolPanel("oranda.panel.schemaBrowser", ToolPanelKind.Tool, DockLocation.Left, Order = 10)]
public sealed partial class SchemaBrowserViewModel : ToolPanelViewModelBase, IDisposable
{
    /// <summary>한 번에 화면에 올리는 객체 수. 1만 개짜리 범주도 이 크기씩 올려 UI 가 멈추지 않게 한다.</summary>
    public const int PageSize = 500;

    private static readonly (string Type, string Title, string English)[] Categories =
    [
        ("TABLE", "테이블", "Tables"),
        ("VIEW", "뷰", "Views"),
        ("MATERIALIZED VIEW", "머티리얼라이즈드 뷰", "Materialized views"),
        ("INDEX", "인덱스", "Indexes"),
        ("SEQUENCE", "시퀀스", "Sequences"),
        ("SYNONYM", "시노님", "Synonyms"),
        ("PROCEDURE", "프로시저", "Procedures"),
        ("FUNCTION", "함수", "Functions"),
        ("PACKAGE", "패키지", "Packages"), // 명세와 본문을 한 줄로(PKG1): 「패키지 본문」 범주는 없다
        ("TRIGGER", "트리거", "Triggers"),
        ("TYPE", "타입", "Types"), // 타입 본문도 같은 줄
        ("DATABASE LINK", "DB 링크", "Database links"),
        ("JOB", "스케줄러 잡", "Scheduler jobs"),
        ("DIRECTORY", "디렉터리", "Directories"),
        ("DOMAIN", "도메인", "Domains"),
        ("PROPERTY GRAPH", "속성 그래프", "Property graphs"),
        ("JAVA SOURCE", "Java 소스", "Java sources"),
        ("JAVA CLASS", "Java 클래스", "Java classes"),
        ("JAVA RESOURCE", "Java 리소스", "Java resources"),
    ];

    /// <summary>범주 순서에 있는 객체 유형(필터 콤보 목록). 본문(PACKAGE BODY·TYPE BODY)은 명세 범주에 묶여 따로 없다(PKG1).</summary>
    public static IReadOnlyList<string> KnownTypes { get; } = [.. Categories.Select(c => c.Type)];

    /// <summary>범주 순서의 (객체 유형, 트리 제목 — 지금 화면 언어). 저장 필터 편집의 객체 탭 줄.</summary>
    internal static IReadOnlyList<(string Type, string Title)> CategoryTitles => [.. Categories.Select(c => (c.Type, CategoryTitle(c.Type)))];

    /// <summary>범주 트리 제목(화면 언어에 맞춤). 범주 표에 없는 유형은 유형 이름 그대로.</summary>
    internal static string CategoryTitle(string type)
    {
        foreach (var c in Categories)
        {
            if (string.Equals(c.Type, type, StringComparison.Ordinal))
            {
                return LiteralTranslator.IsEnglish ? c.English : c.Title;
            }
        }

        return type;
    }

    /// <summary>「즐겨찾기」 노드 제목(화면 언어에 맞춤).</summary>
    internal static string FavoritesTitle => LiteralTranslator.IsEnglish ? "Favorites" : "즐겨찾기";

    /// <summary>범주 노드 제목: 「테이블 (557)」.</summary>
    internal static string CategoryNodeTitle(string type, int count) => $"{CategoryTitle(type)} ({count})";

    /// <summary>화면 언어가 바뀌면 이미 그린 트리의 범주·즐겨찾기 제목을 바꾼다(다시 읽지 않는다).</summary>
    private void RelabelTree()
    {
        foreach (var root in Roots)
        {
            Relabel(root);
        }

        static void Relabel(SchemaNode node)
        {
            if (node.Kind == SchemaNodeKind.Category && node.CategoryType is { } type)
            {
                node.Title = CategoryNodeTitle(type, node.Items.Count);
            }
            else if (node.Kind == SchemaNodeKind.Favorites)
            {
                node.Title = FavoritesTitle;
            }

            node.RefreshLook(); // 뱃지 툴팁도 화면 언어로

            foreach (var child in node.Children)
            {
                Relabel(child);
            }
        }
    }

    private readonly IServiceProvider? _services;
    private bool _resolved;
    private readonly List<IDisposable> _subscriptions = [];
    private bool _followingConnections;
    private IMetadataProvider? _meta;
    private ISchemaTreeProvider? _treeProvider;
    private ISchemaAdminProvider? _admin;
    private ISessionManager? _sessionManager;
    private IEditorContext? _editor;
    private ISchemaFavoriteStore _favoriteStore;
    private IReadOnlySet<string> _favorites = new HashSet<string>(StringComparer.Ordinal);
    private SchemaNode? _favoritesNode;
    private SchemaFilter _filter = new();
    private readonly Dictionary<string, HashSet<string>> _invalidByOwner = new(StringComparer.Ordinal);
    private bool _reuseInvalid;

    /// <summary>소유자별 테이블·뷰 주석(이름 → 주석). INVALID 목록과 같은 때 다시 읽는다(이름·유형 거르기만 바뀌면 그대로 쓴다).</summary>
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _commentsByOwner = new(StringComparer.Ordinal);

    /// <summary>소유자별 컬럼 이름·주석(필터 「컬럼명」·「컬럼 comment」). 무거우므로 새로 고침·접속 바뀜에서만 다시 읽는다.</summary>
    private readonly Dictionary<string, IReadOnlyList<ColumnText>> _columnsByOwner = new(StringComparer.Ordinal);
    private int _generation;
    private int _buildGeneration;
    private int _loadsInFlight;
    private CancellationTokenSource? _debounce;
    private CancellationTokenSource? _previewDelay;
    private SchemaObjectOpener? _opener;
    private bool _suppressFilterSchedule;

    /// <summary>누름 때 불러 둔 열 목록(표·뷰). 끌기 시작에서는 DB 를 부를 수 없어(await 금지) 이 캐시로 글자를 만든다.</summary>
    private readonly Dictionary<DbObjectRef, IReadOnlyList<ColumnInfo>> _dragColumns = [];

    /// <summary>시험·디자이너용: 서비스 없이 만든다(빈 트리).</summary>
    public SchemaBrowserViewModel()
    {
        _favoriteStore = new InMemorySchemaFavoriteStore();
        Types.Changed += OnTypesChanged;
    }

    /// <summary>
    /// 셸(DI)이 쓰는 생성자. 이벤트 버스만 바로 꺼내 세션 열림·닫힘을 기다리고, 나머지 서비스(메타데이터·세션 관리자·편집기)는
    /// 처음 쓸 때 꺼낸다 — 첫 프레임 전에 Oracle 어셈블리를 올리지 않기 위해서다(D-006, ui-shell.md 시작 시간).
    /// </summary>
    public SchemaBrowserViewModel(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _favoriteStore = new InMemorySchemaFavoriteStore();
        Types.Changed += OnTypesChanged;
        _languageWatched = UiText.WatchLanguage(OnLanguageChanged);
        if (services.GetService(typeof(IEventBus)) is IEventBus bus)
        {
            _subscriptions.Add(bus.Subscribe<SessionOpened>(this, e => PostToUi(() => _ = OnSessionOpenedAsync(e))));
            _subscriptions.Add(bus.Subscribe<SessionClosed>(this, e => PostToUi(() => _ = OnSessionClosedAsync(e))));
            _subscriptions.Add(bus.Subscribe<MetadataInvalidated>(this, e => PostToUi(() => _ = OnMetadataInvalidatedAsync(e))));
            _subscriptions.Add(bus.Subscribe<ObjectListRefreshed>(this, e => PostToUi(() => OnObjectListRefreshed(e))));
            _subscriptions.Add(bus.Subscribe<ObjectMarksRefreshed>(this, e => PostToUi(() => _ = OnObjectMarksRefreshedAsync(e))));
            // 편집기에서 DBMS_STATS 를 직접 돌려 성공하면 그 테이블만 새로 읽는다(결함 2026-11-22, Tuning/Stats/GatherStatsWatch).
            _subscriptions.Add(bus.Subscribe<StatementExecuted>(this, e => Oranda.App.Features.Tuning.Stats.GatherStatsWatch.OnExecuted(services, e, PostToUi)));
        }

        // 패널은 처음 보일 때 만들어진다(같은 자리의 스크립트 창 등 다른 탭 뒤에 있었으면 접속한 뒤). 그 전에 연 접속은 SessionOpened 를
        // 놓쳤으므로 지금 접속을 바로 따른다. 접속 서비스가 이미 등록돼 있을 때만 본다(GetService 는 모르는 형이면 지연 어셈블리를 훑어 Oracle 을 깨우므로 GetRegisteredOrDefault 로 본다).
        if (services.GetRegisteredOrDefault<ConnectionManager.IConnectionService>() is { ActiveSession: { } open })
        {
            ResolveServices();
            FollowConnections();
            _ = SetSessionAsync(open);
        }
    }

    /// <summary>이벤트를 UI 스레드로 넘기는 방법. 시험은 바로 실행하도록 바꾼다.</summary>
    public Action<Action> PostToUi { get; set; } = Oranda.App.Shell.UiThread.Post;

    /// <summary>지금 보여 주는 세션. 없으면 null.</summary>
    public ISession? CurrentSession { get; private set; }

    /// <summary>다른 세션으로 바꾸고 트리를 다시 만든다(편집기 탭이 바뀌었을 때 등).</summary>
    public Task SetSessionAsync(ISession? session, CancellationToken ct = default)
    {
        CurrentSession = session;
        _dragColumns.Clear();
        _properties?.ColumnStats.ClearCache();
        return LoadAsync(ct);
    }

    private async Task OnSessionOpenedAsync(SessionOpened e)
    {
        if (e.Purpose != SessionPurpose.Work)
        {
            return;
        }

        ResolveServices();
        FollowConnections();
        var session = _sessionManager?.Sessions.FirstOrDefault(s => s.Id == e.SessionId);
        // 지금 접속을 따라가면 새 접속이 지금 접속이 될 때(ActiveSessionChanged) 바꾼다: 동시 접속으로 곧 닫힐 세션을 먼저 읽지 않게.
        if (session is not null && (!_followingConnections || ReferenceEquals(ConnectionManager.SessionRouter.CurrentOf(_services), session)))
        {
            await SetSessionAsync(session); // 새 접속은 지금 접속이 된다
        }
    }

    /// <summary>
    /// 지금 접속이 바뀌면(툴바 콤보·탭 전환, CONN-06) 트리를 그 접속으로 바꾼다. 접속 서비스는 첫 작업 세션이 열린 뒤에 꺼낸다
    /// (그 전에는 Oracle 어셈블리를 깨우지 않게).
    /// </summary>
    private void FollowConnections()
    {
        if (_followingConnections || _services?.GetService(typeof(ConnectionManager.IConnectionService)) is not ConnectionManager.IConnectionService connections)
        {
            return;
        }

        _followingConnections = true;
        EventHandler handler = (_, _) => PostToUi(() =>
        {
            if (ConnectionManager.SessionRouter.CurrentOf(_services) is { } current && current.Id != CurrentSession?.Id)
            {
                _ = SetSessionAsync(current);
            }
        });
        connections.ActiveSessionChanged += handler;
        _subscriptions.Add(new Unsubscriber(() => connections.ActiveSessionChanged -= handler));
    }

    private sealed class Unsubscriber(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }

    private async Task OnSessionClosedAsync(SessionClosed e)
    {
        if (CurrentSession?.Id == e.SessionId)
        {
            ResolveServices();
            var next = ConnectionManager.SessionRouter.CurrentOf(_services);
            await SetSessionAsync(next?.Id == e.SessionId ? null : next);
        }
    }

    private async Task OnMetadataInvalidatedAsync(MetadataInvalidated e)
    {
        if (CurrentSession is { } s && string.Equals(s.DbKey, e.DbKey, StringComparison.Ordinal))
        {
            _dragColumns.Clear(); // 표 구조가 바뀌었을 수 있다.
            _properties?.ColumnStats.ClearCache(); // 통계를 다시 모았을 수 있다(새로 고침 = 다시 읽음).
            if (_ownListRefreshes > 0)
            {
                return; // 이 창이 부른 유형 새로 고침·캐시 초기화: 끝난 뒤 스스로 다시 그린다(두 번 읽지 않게)
            }

            await ApplyFilterAsync();
        }
    }

    /// <summary>뒤 갱신·초기화로 서버의 전체 목록을 다시 받았다: 「목록 기준 시각」을 바꾼다.</summary>
    private void OnObjectListRefreshed(ObjectListRefreshed e)
    {
        if (CurrentSession is { } s && string.Equals(s.DbKey, e.DbKey, StringComparison.Ordinal))
        {
            ListBaseTimeText = ListBaseTimeLabel(e.RefreshedAt);

            // 펼쳐 둔 스키마의 표식도 새 목록에 맞춘다: 낡았으면 제공자가 뒤에서 다시 읽는다(끝나면 ObjectMarksRefreshed).
            foreach (var owner in _marksByOwner.Keys.ToList())
            {
                _ = ReloadMarksAsync(s, owner);
            }
        }
    }

    /// <summary>제공자가 소유자 하나의 표식을 서버에서 다시 읽었다: 펼쳐 둔 스키마면 캐시에서 다시 읽어 붙인다(트리는 다시 짓지 않는다).</summary>
    /// <remarks>
    /// 그 소유자의 표식을 읽은 적이 없어도(<see cref="_marksByOwner"/> 에 없어도) 트리에 그 스키마의 객체가 그려져 있으면 붙인다:
    /// 스키마를 그린 적용이 표식을 읽기 전에 끝났거나(취소·실패) 다른 길로 그렸으면 알림을 버려 표식이 끝내 붙지 않았다.
    /// </remarks>
    private Task OnObjectMarksRefreshedAsync(ObjectMarksRefreshed e)
    {
        if (CurrentSession is not { } s || !string.Equals(s.DbKey, e.DbKey, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        if (!_marksByOwner.ContainsKey(e.Owner) && !ShowsObjectsOf(e.Owner))
        {
            return Task.CompletedTask; // 펼친 적 없는 스키마: 펼칠 때 캐시에서 읽는다
        }

        return ReloadMarksAsync(s, e.Owner);
    }

    /// <summary>트리에 소유자 <paramref name="owner"/> 의 객체 줄이 하나라도 그려져 있는가(스키마 아래 범주를 지었다).</summary>
    private bool ShowsObjectsOf(string owner) =>
        Roots.Any(r => r.Kind == SchemaNodeKind.Schema && string.Equals(r.Owner, owner, StringComparison.Ordinal)
            && r.Children.Any(c => c.Kind == SchemaNodeKind.Category));

    private async Task ReloadMarksAsync(ISession session, string owner)
    {
        try
        {
            await LoadMarksAsync(session, owner, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void ResolveServices()
    {
        if (_services is null || _resolved)
        {
            return;
        }

        _resolved = true;
        _meta = (IMetadataProvider?)_services.GetService(typeof(IMetadataProvider));
        _treeProvider = (ISchemaTreeProvider?)_services.GetService(typeof(ISchemaTreeProvider));
        _admin = (ISchemaAdminProvider?)_services.GetService(typeof(ISchemaAdminProvider));
        _sessionManager = (ISessionManager?)_services.GetService(typeof(ISessionManager));
        _editor = (IEditorContext?)_services.GetService(typeof(IEditorContext));
        if (_services.GetService(typeof(ISchemaFavoriteStore)) is ISchemaFavoriteStore store)
        {
            _favoriteStore = store;
        }
    }

    private readonly bool _languageWatched;

    private void OnLanguageChanged(object? sender, EventArgs e) => PostToUi(RelabelTree);

    public void Dispose()
    {
        if (_languageWatched)
        {
            UiText.UnwatchLanguage(OnLanguageChanged);
        }

        _properties?.Dispose();
        _debounce?.Cancel();
        _debounce?.Dispose();
        CancelPendingPreview();
        foreach (var d in _subscriptions)
        {
            d.Dispose();
        }
    }

    public ObservableCollection<SchemaNode> Roots { get; } = [];

    [ObservableProperty]
    private SchemaNode? _selectedNode;

    [ObservableProperty]
    private string _filterText = string.Empty;

    /// <summary>
    /// 트리에 보일 객체 유형(체크 드롭다운, TSK-14-25). 전부 또는 아무것도 안 고르면 모든 유형. 바꾸면 바로 다시 거르고 접속별로 기억한다.
    /// </summary>
    public Oranda.App.Shell.Controls.TypeChoiceSet Types { get; } = new(KnownTypes);

    [ObservableProperty]
    private bool _invalidOnly;

    [ObservableProperty]
    private bool _favoritesOnly;

    [ObservableProperty]
    private string _statusText = string.Empty;

    /// <summary>상태 줄 오른쪽 「목록 기준 시각: yyyy-MM-dd HH:mm」(로컬 시각, 객체 목록 캐시의 <c>refreshed_at</c>). 모르면 빈 글.</summary>
    [ObservableProperty]
    private string _listBaseTimeText = string.Empty;

    /// <summary>이 창이 부른 유형 새로 고침·캐시 초기화 수(그동안 <see cref="MetadataInvalidated"/> 로 다시 그리지 않는다).</summary>
    private int _ownListRefreshes;

    [ObservableProperty]
    private bool _isBusy;

    /// <summary>트리를 짓거나 노드를 읽는 중이다(패널의 진행 막대). 버려진 읽기도 끝나면 꺼진다.</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>필터 입력 뒤 자동 적용까지 기다리는 시간(ms). 0 이면 바로.</summary>
    public int DebounceMilliseconds { get; set; } = 300;

    /// <summary>한 번 누르기·방향키로 고른 뒤 미리보기를 열기까지 기다리는 시간(ms). 0 이면 바로. 그 사이 다른 노드를 고르면 앞의 것은 열지 않는다.</summary>
    public int PreviewDelayMilliseconds { get; set; } = 250;

    /// <summary>객체를 「해당 편집기」로 여는 쪽(시험은 도킹을 바꿔 넣는다).</summary>
    internal SchemaObjectOpener Opener => _opener ??= new SchemaObjectOpener(_services);

    /// <summary>시험용: 설정 「한 번 눌러 미리보기 열기」 값(기본 = 앱 설정 <c>schemaBrowser.singleClickPreview</c>).</summary>
    internal Func<bool>? SingleClickPreviewProvider { get; set; }

    /// <summary>한 번 누르기로 미리보기를 연다(설정, 기본 켬). 끄면 한 번 누르기는 속성 창만 바꾸고 두 번 누르기·Enter 로 연다.</summary>
    public bool SingleClickPreview => SingleClickPreviewProvider?.Invoke()
        ?? (_services?.GetService(typeof(SettingsService)) as SettingsService)?.Current.SchemaBrowser.SingleClickPreview
        ?? true;

    private bool? _showTableComments;

    /// <summary>
    /// 표·뷰 줄 이름 옆에 테이블 명(주석)을 보인다(패널의 「테이블 명」 체크, 기본 켬, 끄면 설정 <c>schemaBrowser.hideTableComments</c> 에 남는다).
    /// 켜면 펼쳐 둔 스키마의 주석을 읽어 다시 그리고, 끄면 숨기기만 한다.
    /// </summary>
    public bool ShowTableComments
    {
        get => _showTableComments ?? !(Settings?.Current.SchemaBrowser.HideTableComments ?? false);
        set
        {
            if (value == ShowTableComments)
            {
                return;
            }

            _showTableComments = value;
            OnPropertyChanged();
            if (Settings is { } settings)
            {
                _ = SaveShowTableCommentsAsync(settings, value);
            }

            if (value && CurrentSession is not null)
            {
                _ = ApplyFilterCoreAsync(_filter.InvalidOnly == InvalidOnly, default);
            }
        }
    }

    private SchemaSearchScope? _filterScope;

    /// <summary>이름 필터가 찾을 곳(설정 <c>schemaBrowser.filterScope</c>, 기본 이름 + 테이블 명).</summary>
    public SchemaSearchScope FilterScope => _filterScope ?? SchemaSearchScopes.Parse(Settings?.Current.SchemaBrowser.FilterScope);

    /// <summary>「찾을 곳: 이름」.</summary>
    public bool SearchNames
    {
        get => FilterScope.HasFlag(SchemaSearchScope.Name);
        set => SetFilterScope(SchemaSearchScope.Name, value);
    }

    /// <summary>「찾을 곳: 테이블 명」(테이블·뷰 주석).</summary>
    public bool SearchTableComments
    {
        get => FilterScope.HasFlag(SchemaSearchScope.TableComment);
        set => SetFilterScope(SchemaSearchScope.TableComment, value);
    }

    /// <summary>「찾을 곳: 컬럼명」.</summary>
    public bool SearchColumnNames
    {
        get => FilterScope.HasFlag(SchemaSearchScope.ColumnName);
        set => SetFilterScope(SchemaSearchScope.ColumnName, value);
    }

    /// <summary>「찾을 곳: 컬럼 comment」.</summary>
    public bool SearchColumnComments
    {
        get => FilterScope.HasFlag(SchemaSearchScope.ColumnComment);
        set => SetFilterScope(SchemaSearchScope.ColumnComment, value);
    }

    /// <summary>필터 칸 안내 글: 지금 찾을 곳을 보인다(찾을 곳은 칸 오른쪽 ▾ 메뉴에서 고르므로 빈 칸에서 바로 보이게 한다).</summary>
    public string FilterPlaceholder => FormatFilterPlaceholder(FilterScope, LiteralTranslator.IsEnglish ? LiteralTranslator.Table : null);

    /// <summary>「이름·테이블 명에서 찾기 (* 와일드카드)」. <paramref name="english"/> 가 있으면 영어 화면 글(「Search Name, Table name (* wildcard)」).</summary>
    internal static string FormatFilterPlaceholder(SchemaSearchScope scope, IReadOnlyDictionary<string, string>? english)
    {
        string T(string korean) => english is not null && english.TryGetValue(korean, out var en) ? en : korean;
        var parts = new List<string>();
        foreach (var (flag, label) in ScopeLabels)
        {
            if (scope.HasFlag(flag))
            {
                parts.Add(T(label));
            }
        }

        return english is null
            ? $"{string.Join("·", parts)}에서 찾기 (* 와일드카드)"
            : $"Search {string.Join(", ", parts)} (* wildcard)";
    }

    /// <summary>찾을 곳과 화면 이름(▾ 메뉴 항목·안내 글이 이 순서로 쓴다).</summary>
    internal static readonly (SchemaSearchScope Flag, string Label)[] ScopeLabels =
    [
        (SchemaSearchScope.Name, "이름"),
        (SchemaSearchScope.TableComment, "테이블 명"),
        (SchemaSearchScope.ColumnName, "컬럼명"),
        (SchemaSearchScope.ColumnComment, "컬럼 comment"),
    ];

    /// <summary>찾을 곳 하나가 켜졌는가(▾ 메뉴가 쓴다).</summary>
    internal bool IsSearching(SchemaSearchScope flag) => FilterScope.HasFlag(flag);

    /// <summary>찾을 곳 하나를 켜고 끈다(▾ 메뉴가 쓴다). 켜진 마지막 하나는 끄지 않는다.</summary>
    internal void SetSearching(SchemaSearchScope flag, bool on) => SetFilterScope(flag, on);

    /// <summary>찾을 곳 하나를 끌 수 있는가: 켜진 마지막 하나는 끌 수 없다(▾ 메뉴는 그 항목을 흐리게 막는다).</summary>
    internal bool CanToggleSearching(SchemaSearchScope flag) => FilterScope != flag;

    /// <summary>찾을 곳 확인란을 끌 수 있는가: 켜진 마지막 하나는 끌 수 없다(화면은 그 확인란을 흐리게 막는다).</summary>
    public bool CanToggleSearchNames => FilterScope != SchemaSearchScope.Name;

    public bool CanToggleSearchTableComments => FilterScope != SchemaSearchScope.TableComment;

    public bool CanToggleSearchColumnNames => FilterScope != SchemaSearchScope.ColumnName;

    public bool CanToggleSearchColumnComments => FilterScope != SchemaSearchScope.ColumnComment;

    /// <summary>찾을 곳 하나를 켜고 끈다. 마지막 하나는 끄지 않는다. 필터 글이 있으면 다시 거른다.</summary>
    private void SetFilterScope(SchemaSearchScope flag, bool on)
    {
        var next = on ? FilterScope | flag : FilterScope & ~flag;
        if (next == FilterScope || next == SchemaSearchScope.None)
        {
            return;
        }

        _filterScope = next;
        OnPropertyChanged(ScopePropertyName(flag));
        OnPropertyChanged(nameof(FilterScope));
        OnPropertyChanged(nameof(CanToggleSearchNames));
        OnPropertyChanged(nameof(CanToggleSearchTableComments));
        OnPropertyChanged(nameof(CanToggleSearchColumnNames));
        OnPropertyChanged(nameof(CanToggleSearchColumnComments));
        OnPropertyChanged(nameof(FilterPlaceholder));
        if (Settings is { } settings)
        {
            _ = SaveFilterScopeAsync(settings, next);
        }

        if (!string.IsNullOrWhiteSpace(FilterText) && CurrentSession is not null)
        {
            ScheduleFilter();
        }
    }

    private static string ScopePropertyName(SchemaSearchScope flag) => flag switch
    {
        SchemaSearchScope.Name => nameof(SearchNames),
        SchemaSearchScope.TableComment => nameof(SearchTableComments),
        SchemaSearchScope.ColumnName => nameof(SearchColumnNames),
        _ => nameof(SearchColumnComments),
    };

    private static async Task SaveFilterScopeAsync(SettingsService settings, SchemaSearchScope scope)
    {
        try
        {
            var text = SchemaSearchScopes.Format(scope);
            await settings.UpdateAsync(s => s with { SchemaBrowser = s.SchemaBrowser with { FilterScope = text } }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("스키마 브라우저 「찾을 곳」 선택을 저장하지 못했다: {0}", ex.Message);
        }
    }

    private static async Task SaveShowTableCommentsAsync(SettingsService settings, bool value)
    {
        try
        {
            await settings.UpdateAsync(s => s with { SchemaBrowser = s.SchemaBrowser with { HideTableComments = !value } }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning("스키마 브라우저 「테이블 명」 선택을 저장하지 못했다: {0}", ex.Message);
        }
    }

    /// <summary><c>oranda.schema.filter</c> 가 필터 입력칸으로 포커스를 옮기라고 알린다.</summary>
    public event EventHandler? FilterFocusRequested;

    /// <summary><see cref="RevealAsync(DbObjectRef, ISession?, CancellationToken)"/> 가 노드를 골랐다. View 가 그 노드를 화면에 보이고 포커스를 준다.</summary>
    public event EventHandler<SchemaNode>? RevealRequested;

    public bool HasSession => CurrentSession is not null;

    public bool IsNodeSelected => SelectedNode is { Ref: not null };

    public SchemaFilter Filter => _filter;

    /// <summary>화면에 붙은 View 가 부탁(필터 칸 포커스·필터 편집 창)을 받고 있다. 아니면 부탁해도 아무 일이 없다.</summary>
    internal bool IsOnScreen => FilterFocusRequested is not null;

    public void RequestFilterFocus() => FilterFocusRequested?.Invoke(this, EventArgs.Empty);


    /// <summary>트리 아래 속성 창(오렌지 Property 창). 고른 객체의 상세를 탭으로 보인다.</summary>
    public SchemaPropertiesViewModel Properties => _properties ??= new SchemaPropertiesViewModel(() => _meta, () => CurrentSession, () => Tuning);

    private SchemaPropertiesViewModel? _properties;

    /// <summary>열 통계 요약용 튜닝 조회. 열 노드를 처음 고를 때 꺼낸다(트리를 그릴 때는 꺼내지 않는다).</summary>
    private Oranda.Core.Tuning.ITuningService? Tuning =>
        _tuningService ??= _services?.GetService(typeof(Oranda.Core.Tuning.ITuningService)) as Oranda.Core.Tuning.ITuningService;

    private Oranda.Core.Tuning.ITuningService? _tuningService;

    partial void OnSelectedNodeChanged(SchemaNode? value)
    {
        OnPropertyChanged(nameof(IsNodeSelected));

        // 객체를 고르면 아래 속성 창에 보인다. 열 노드는 그 테이블을 그대로 두고, 스키마·범주는 비운다.
        if (value?.Kind is not (SchemaNodeKind.Column or SchemaNodeKind.Index or SchemaNodeKind.Constraint or SchemaNodeKind.Folder))
        {
            _ = Properties.ShowAsync(value?.Ref);
        }
        else if (value is { Kind: SchemaNodeKind.Column, Parent.Parent.Ref: { } table })
        {
            // 열 노드: 그 테이블의 열 통계 요약(테이블당 한 번 읽어 둔다).
            _ = Properties.ColumnStats.ShowAsync(table, value.Column?.Name ?? value.Title);
        }
        else
        {
            Properties.ColumnStats.Hide();
        }

        // 오른쪽 클릭 메뉴·단축키의 활성 조건(commands.md 2.2): 객체 노드면 schemaNodeSelected, 소스가 있는 객체면 plsqlNodeSelected.
        if (_services?.GetService(typeof(Oranda.App.Shell.ContextKeyService)) is Oranda.App.Shell.ContextKeyService keys)
        {
            keys.Set("schemaNodeSelected", value is { Ref: not null });
            keys.Set("tableNodeSelected", IsInsideTable(value));
            keys.Set("ownerNodeSelected", IsOwnerNode(value)); // 「새 테이블…」(테이블 편집기 설계 7.5)
            keys.Set("tableObjectSelected", IsTableObject(value)); // 「이 구조로 새 테이블…」
            keys.Set("recyclebinNodeSelected", value?.RecycleItem is not null); // 「Recycle Bin」 폴더 항목: 휴지통 비우기·되살리기
            keys.Set("plsqlNodeSelected", value?.Ref?.ObjectType is "PROCEDURE" or "FUNCTION" or "PACKAGE" or "PACKAGE BODY"
                or "TRIGGER" or "TYPE" or "TYPE BODY");
        }
    }
}
