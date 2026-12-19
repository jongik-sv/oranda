using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>
/// SQL 위키 준비 창 모델(설계 2026-12-15 §3, 시안 ⓪-1·⓪-2). 1쪽: 「있는 위키 연결」 또는 「새로 만들기」. 2쪽: 새 위키(또는 빠진 설정)의 설정.
/// 끝내기에서 파일을 만들고(<see cref="SqlWikiScaffold"/>) 새로 만든 위키면 git 기록을 시작한다(<see cref="ILocalGit.InitAsync"/>, 이미 <c>.git</c> 이 있으면 건너뜀, 연결한 위키에는 하지 않음).
/// 설정 저장은 하지 않는다: 결과(<see cref="Result"/>)를 받은 <see cref="WikiRegisterFlow"/> 가 한다.
/// git 이 실패하면 창 안에 경고를 보이고 창을 열어 둔다. 그때 단추는 「닫기」 가 되어 결과를 그대로 돌려준다.
/// </summary>
public sealed partial class SqlWikiSetupViewModel : ObservableObject
{
    /// <summary>업무 이름 최대 길이. 위키 항목 이름 「&lt;업무&gt; · SQL」 이 <see cref="WikiNames.MaxLength"/> 를 넘지 않게 한다.</summary>
    public const int MaxAreaNameLength = 40;

    private static readonly int[] TimeoutPresetMinutes = [3, 5, 10, 20, 30];

    private readonly SqlWikiSetupRequest _request;
    private readonly AiWikiSettings _wiki;
    private readonly IWikiDialogs _folders;
    private readonly ILocalGit _git;
    private readonly string _wikiRoot;
    private bool _homeEdited;
    private bool _settingHome;
    private SqlWikiHomeState _connectState = SqlWikiHomeState.Missing;
    private Guid? _connectAreaId;
    private SqlSourceFolder? _source;
    private CancellationTokenSource? _sourceScan;
    private CancellationTokenSource? _connectProbe;
    private CancellationTokenSource? _fill;
    private string? _sourceAreaName; // 원본 폴더가 채운 이름·모듈: 사용자가 고치지 않았으면 다른 폴더를 고를 때 바꾼다
    private string? _sourceModules;

    public SqlWikiSetupViewModel(SqlWikiSetupRequest request, AiWikiSettings wiki, IWikiDialogs folders, ILocalGit git, string? userProfile = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(git);
        _request = request;
        _defaultForConnection = request.DefaultForConnection;
        _wiki = wiki;
        _folders = folders;
        _git = git;
        _wikiRoot = Path.Combine(userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "wiki");
        _home = _wikiRoot;
        _db = string.Equals(request.Db, "tibero", StringComparison.OrdinalIgnoreCase) ? "tibero" : "oracle";

        MainWikiOptions = [new SqlWikiMainWikiOption(null, WikiText.L(SetupText.NoMainWiki), null),
            .. wiki.Entries.Select(e => new SqlWikiMainWikiOption(e.Id, e.Name + " · " + e.Folder, e.Folder))];
        _selectedMainWiki = MainWikiOptions[0];

        var seconds = TimeoutPresetMinutes.Select(m => m * 60).Append(AiWikiSettings.DefaultTimeoutSeconds).Distinct().Order();
        TimeoutOptions = [.. seconds.Select(s => new SqlWikiTimeoutOption(s, s == AiWikiSettings.DefaultTimeoutSeconds
            ? WikiText.F(SetupText.TimeoutDefault, WikiText.Timeout(s))
            : WikiText.Timeout(s)))];
        _selectedTimeout = TimeoutOptions.First(o => o.Seconds == AiWikiSettings.DefaultTimeoutSeconds);
        _sourceStatus = request.SourceBlocked ?? string.Empty;
        Recompute();
        if (request.SourceFolder is { } source)
        {
            SourceReady = UseSourceAsync(source);
        }
    }

    /// <summary>처음에 받은 원본 폴더를 살피는 일(시험이 기다린다).</summary>
    internal Task SourceReady { get; private set; } = Task.CompletedTask;

    // ---- 1쪽 ---------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsConnectMode), nameof(IsCreateMode), nameof(NextText))]
    private SqlWikiSetupMode _mode = SqlWikiSetupMode.Create;

    public bool IsConnectMode
    {
        get => Mode == SqlWikiSetupMode.Connect;
        set { if (value) Mode = SqlWikiSetupMode.Connect; }
    }

    public bool IsCreateMode
    {
        get => Mode == SqlWikiSetupMode.Create;
        set { if (value) Mode = SqlWikiSetupMode.Create; }
    }

    /// <summary>새로 만들 업무 이름.</summary>
    [ObservableProperty]
    private string _areaName = string.Empty;

    /// <summary>새로 만들 업무 홈. 사용자가 고치기 전까지 <c>~/wiki/&lt;업무 이름&gt;</c> 을 따른다.</summary>
    [ObservableProperty]
    private string _home;

    /// <summary>연결할 업무 홈(고른 폴더가 <c>SQL</c> 이면 그 위 폴더). 아직 안 골랐으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextText))]
    private string? _connectFolder;

    /// <summary>연결할 폴더를 살핀 결과(「SQL 위키 찾음 · 쿼리 12 · 개념 5」). 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasConnectStatus))]
    private string _connectStatus = string.Empty;

    public bool HasConnectStatus => ConnectStatus.Length > 0;

    /// <summary>「이 접속의 기본 업무로 쓰기」.</summary>
    [ObservableProperty]
    private bool _defaultForConnection = true;

    /// <summary>접속이 있을 때만 「이 접속의 기본 업무로 쓰기」 를 보인다.</summary>
    public bool HasConnection => _request.ConnectionId is not null;

    public string DefaultForConnectionText => string.IsNullOrWhiteSpace(_request.ConnectionName)
        ? WikiText.L(SetupText.DefaultForThis)
        : WikiText.F(SetupText.DefaultFor, _request.ConnectionName);

    /// <summary>만들어지는 SQL 위키 폴더(「…/SQL/」).</summary>
    public string PreviewFolder => Path.Combine(Home, SqlWikiLayout.FolderName) + Path.DirectorySeparatorChar;

    /// <summary>만들(새로 만들기) 또는 빠져서 만들(연결) 파일들(상대 경로, <c>/</c> 구분).</summary>
    public IReadOnlyList<string> PreviewFiles
    {
        get
        {
            var planned = SqlWikiScaffold.PlannedFiles(BuildSetup());
            if (Mode == SqlWikiSetupMode.Create || ConnectFolder is not { } home)
            {
                return planned;
            }

            var sql = Path.Combine(home, SqlWikiLayout.FolderName);
            return [.. planned.Where(rel => !File.Exists(Path.Combine(sql, rel.Replace('/', Path.DirectorySeparatorChar))))];
        }
    }

    /// <summary>1쪽 미리 보기 글: 맨 위 파일·폴더와 로컬 git.</summary>
    public string PreviewText
    {
        get
        {
            var top = SqlWikiScaffold.PlannedFiles(BuildSetup())
                .Select(rel => rel.Contains('/', StringComparison.Ordinal) ? rel[..(rel.IndexOf('/', StringComparison.Ordinal) + 1)] : rel)
                .Where(name => !name.StartsWith('.'))
                .Distinct(StringComparer.Ordinal);
            return string.Join("  ", top) + "\n" + WikiText.L(SetupText.LocalGit);
        }
    }

    // ---- 쪽 ----------------------------------------------------------------------------------

    /// <summary>지금 쪽(1 = 준비, 2 = 설정).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPage1), nameof(IsPage2), nameof(PageTitle), nameof(SettingsHeading), nameof(FinishText))]
    private int _page = 1;

    public bool IsPage1 => Page == 1;

    public bool IsPage2 => Page == 2;

    public string PageTitle => WikiText.L(Page == 1 ? SetupText.Page1Title : SetupText.Page2Title);

    public string SettingsHeading => WikiText.F(SetupText.SettingsHeading, ResolveAreaName());

    public string NextText => WikiText.L(Result is not null ? SetupText.Close
        : Mode == SqlWikiSetupMode.Connect && _connectState == SqlWikiHomeState.Ready ? SetupText.Connect
        : SetupText.NextSettings);

    public string FinishText => WikiText.L(Result is not null ? SetupText.Close
        : Mode == SqlWikiSetupMode.Connect ? SetupText.FinishMissing
        : SetupText.FinishCreate);

    // ---- 2쪽 ---------------------------------------------------------------------------------

    /// <summary>질문 방식(기본 ① 스킬).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSkillMode), nameof(IsIndexMode))]
    private WikiMode _questionMode = WikiMode.Skill;

    public bool IsSkillMode
    {
        get => QuestionMode == WikiMode.Skill;
        set { if (value) QuestionMode = WikiMode.Skill; }
    }

    public bool IsIndexMode
    {
        get => QuestionMode == WikiMode.Index;
        set { if (value) QuestionMode = WikiMode.Index; }
    }

    /// <summary>DB 종류(<c>oracle</c> 또는 <c>tibero</c>). 기본은 요청의 DB.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOracle), nameof(IsTibero))]
    private string _db;

    public bool IsOracle
    {
        get => Db == "oracle";
        set { if (value) Db = "oracle"; }
    }

    public bool IsTibero
    {
        get => Db == "tibero";
        set { if (value) Db = "tibero"; }
    }

    /// <summary>모듈 이름들(쉼표·공백으로 나눔). 비면 <see cref="SqlWikiLayout.DefaultModule"/> 하나.</summary>
    [ObservableProperty]
    private string _modulesText = string.Empty;

    public IReadOnlyList<SqlWikiMainWikiOption> MainWikiOptions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MainWikiId), nameof(FillHint), nameof(HasFillHint))]
    [NotifyCanExecuteChangedFor(nameof(FillFromMainCommand))]
    private SqlWikiMainWikiOption _selectedMainWiki;

    partial void OnSelectedMainWikiChanged(SqlWikiMainWikiOption value)
    {
        _fill?.Cancel();
        FillStatus = string.Empty;
    }

    /// <summary>참고할 팀 위키(<see cref="AiWikiSettings.Entries"/> 중 하나). 없으면 null.</summary>
    public Guid? MainWikiId
    {
        get => SelectedMainWiki.Id;
        set => SelectedMainWiki = MainWikiOptions.FirstOrDefault(o => o.Id == value) ?? MainWikiOptions[0];
    }

    public IReadOnlyList<SqlWikiTimeoutOption> TimeoutOptions { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeoutSeconds))]
    private SqlWikiTimeoutOption _selectedTimeout;

    /// <summary>AI 실행 제한 시간(초). 기본 <see cref="AiWikiSettings.DefaultTimeoutSeconds"/>.</summary>
    public int TimeoutSeconds
    {
        get => SelectedTimeout.Seconds;
        set => SelectedTimeout = TimeoutOptions.FirstOrDefault(o => o.Seconds == value) ?? SelectedTimeout;
    }

    /// <summary>업무 규칙(자유 글). CLAUDE.md·AGENTS.md 의 「업무 규칙」 절로 들어간다.</summary>
    [ObservableProperty]
    private string _rules = string.Empty;

    // ---- 상태 --------------------------------------------------------------------------------

    /// <summary>지금 쪽에서 다음(또는 끝내기)으로 갈 수 있다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(NextCommand), nameof(FinishCommand))]
    private bool _canNext;

    /// <summary>막는 까닭. 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = string.Empty;

    public bool HasError => Error.Length > 0;

    /// <summary>막지 않는 경고(git 실패). 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string _warning = string.Empty;

    public bool HasWarning => Warning.Length > 0;

    /// <summary>끝낸 결과. 끝내기 전이면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NextText), nameof(FinishText))]
    [NotifyCanExecuteChangedFor(nameof(BackCommand), nameof(NextCommand), nameof(FinishCommand), nameof(FillFromMainCommand))]
    private SqlWikiSetupResult? _result;

    /// <summary>창이 닫을 때 쓰는 결과(취소면 null).</summary>
    public event EventHandler<SqlWikiSetupResult?>? CloseRequested;

    partial void OnModeChanged(SqlWikiSetupMode value) => Recompute();

    partial void OnAreaNameChanged(string value)
    {
        FollowAreaName();
        OnPropertyChanged(nameof(SettingsHeading));
        Recompute();
    }

    /// <summary>사용자가 고치지 않은 업무 홈을 업무 이름에 맞춘다. 원본 SQL 폴더와 겹치면 번호를 붙여 비킨다.</summary>
    private void FollowAreaName()
    {
        if (_homeEdited)
        {
            return;
        }

        var wanted = Path.Combine(_wikiRoot, WikiNames.Clean(AreaName) ?? string.Empty);
        var home = wanted;
        for (var n = 2; n < 10 && OverlapsSource(home); n++)
        {
            home = $"{wanted} {n}";
        }

        _settingHome = true;
        Home = home;
        _settingHome = false;
    }

    /// <summary>그 업무 홈에 만들 위키 폴더가 원본 SQL 폴더와 같거나 한쪽이 다른 쪽 안이다: 원본에 쓰게 되므로 막는다.</summary>
    private bool OverlapsSource(string home)
    {
        try
        {
            return SourceFolder is { } source && WikiNames.Overlaps(Path.Combine(home, SqlWikiLayout.FolderName), source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false; // 쓸 수 없는 경로는 만들 때 까닭이 나온다
        }
    }

    partial void OnHomeChanged(string value)
    {
        if (!_settingHome)
        {
            _homeEdited = true;
        }

        OnPropertyChanged(nameof(PreviewFolder));
        Recompute();
    }

    partial void OnConnectFolderChanged(string? value)
    {
        _connectState = value is null ? SqlWikiHomeState.Missing : SqlWikiLayout.Probe(value);
        ConnectStatus = value is null ? string.Empty : _connectState switch
        {
            SqlWikiHomeState.Ready => WikiText.F(SetupText.Found, CountMarkdown(value, SqlWikiLayout.QueriesFolder), CountMarkdown(value, SqlWikiLayout.ConceptsFolder)),
            SqlWikiHomeState.Partial => WikiText.L(SetupText.FoundPartial),
            _ => string.Empty,
        };
        OnPropertyChanged(nameof(NextText));
        OnPropertyChanged(nameof(SettingsHeading));
        Recompute();
    }

    partial void OnModulesTextChanged(string value) => Recompute();

    partial void OnPageChanged(int value) => Recompute();
}
