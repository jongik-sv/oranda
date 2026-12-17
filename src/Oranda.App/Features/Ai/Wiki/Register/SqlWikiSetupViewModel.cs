using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>SQL 위키 준비 창이 코드에서 만드는 글(한국어 원문 + literals-en.json 영어).</summary>
internal static class SetupText
{
    public const string Page1Title = "위키에 등록 — SQL 위키 준비 (1/2)";
    public const string Page2Title = "위키에 등록 — SQL 위키 준비 (2/2 설정)";
    public const string SettingsHeading = "{0} SQL 위키 설정";
    public const string DefaultFor = "이 접속({0})의 기본 업무로 쓰기";
    public const string DefaultForThis = "이 접속의 기본 업무로 쓰기";
    public const string NextSettings = "다음: 설정";
    public const string Connect = "연결";
    public const string FinishCreate = "만들고 등록 계속";
    public const string FinishMissing = "빠진 설정 만들기";
    public const string Close = "닫기";
    public const string NameTooLong = "업무 이름은 {0}자까지 적을 수 있습니다.";
    public const string NameBadChars = "업무 이름에 폴더 이름으로 쓸 수 없는 글자가 있습니다.";
    public const string NameTaken = "같은 이름의 업무가 이미 있습니다. 다른 이름을 적으세요.";
    public const string HomePickTitle = "업무 홈 고르기…";
    public const string HomeEmpty = "업무 홈을 고르세요.";
    public const string HomeNotRooted = "업무 홈은 전체 경로로 적으세요.";
    public const string AlreadyWiki = "이미 SQL 위키가 있습니다. 「있는 위키 연결」을 고르세요.";
    public const string NotFound = "이 폴더에서 SQL 위키를 찾지 못했습니다. 업무 홈이나 그 안의 SQL 폴더를 고르거나 「새로 만들기」를 고르세요.";
    public const string Found = "SQL 위키 찾음 · 쿼리 {0} · 개념 {1}";
    public const string FoundPartial = "SQL 폴더 찾음 · 설정 파일이 없어 빠진 설정을 만듭니다";
    public const string ModuleBad = "모듈 이름은 40자까지, 글자·숫자·-·_ 만 쓸 수 있습니다: {0}";
    public const string CreateFailed = "SQL 위키를 만들지 못했습니다: {0}";
    public const string GitFailed = "SQL 위키는 만들었지만 git 기록을 시작하지 못했습니다: {0}";
    public const string TimeoutDefault = "{0} (기본)";
    public const string NoMainWiki = "없음 (SQL 위키만)";
    public const string LocalGit = "+ 로컬 git (원격 없음)";
    public const string SourcePickTitle = "SQL 파일이 있는 폴더";
    public const string SourceScanning = "SQL 파일을 찾는 중…";
    public const string SourceFound = "SQL 파일 {0}개를 찾았습니다. 만든 뒤 자동 등록 창에서 이 파일들을 읽습니다(원본은 고치지 않음).";
    public const string SourceOverlap = "SQL 파일 폴더와 새 위키 폴더가 겹칩니다. 원본을 건드리지 않게 다른 업무 홈을 고르세요.";
    public const string SourceNone = "이 폴더에서 SQL 파일을 찾지 못했습니다(.sql · .sqd · sql 블록이 있는 .md)";
    public const string SourceFromConnect = "고른 폴더는 위키가 아니라 SQL 파일 폴더라서 「새로 만들기」 로 바꿨습니다.";
    public const string FillNeedsMain = "주 위키를 고르면 모듈·업무 규칙을 채울 수 있습니다.";
    public const string Filling = "AI 가 주 위키를 읽는 중…";
    public const string FillDone = "모듈 {0}개 · 업무 규칙 {1}개를 더했습니다. 확인하고 고칠 것만 고치세요.";
    public const string FillNothing = "주 위키에서 더 채울 것을 찾지 못했습니다.";
    public const string FillRefused = "위키 사용 확인을 받지 못해 채우지 않았습니다.";
    public const string FillNoFolder = "주 위키 폴더를 찾을 수 없습니다.";
    public const string FillError = "주 위키에서 채우지 못했습니다: {0}";
}

/// <summary>2쪽 「주 위키 (팀)」 고르기 한 줄. <see cref="Id"/> 가 null 이면 없음.</summary>
public sealed record SqlWikiMainWikiOption(Guid? Id, string Label, string? Folder);

/// <summary>2쪽 「시간 제한」 고르기 한 줄.</summary>
public sealed record SqlWikiTimeoutOption(int Seconds, string Label);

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

    // ---- 원본 SQL 폴더(새로 만들기) ---------------------------------------------------------------

    /// <summary>새 위키에 넣을 SQL 파일이 있는 폴더(읽기만 한다). 고르지 않았으면 null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    private string? _sourceFolder;

    public bool HasSource => SourceFolder is not null;

    partial void OnSourceFolderChanged(string? value)
    {
        FollowAreaName(); // 기본 업무 홈이 원본과 겹치면 비킨다
        Recompute();
    }

    /// <summary>찾은 SQL 파일 수 등. 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSourceStatus))]
    private string _sourceStatus = string.Empty;

    public bool HasSourceStatus => SourceStatus.Length > 0;

    /// <summary>원본 폴더를 정한다: 뒤에서 SQL 파일을 찾아 수를 보이고, 비어 있는 업무 이름(폴더 이름)과 모듈(맨 위 하위 폴더 이름)을 채운다.</summary>
    internal async Task UseSourceAsync(string folder, bool fromConnect = false)
    {
        _sourceScan?.Cancel();
        using var scan = new CancellationTokenSource();
        _sourceScan = scan;
        _source = null;
        Mode = SqlWikiSetupMode.Create;
        SourceFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        SourceStatus = WikiText.L(SetupText.SourceScanning);
        if (string.IsNullOrWhiteSpace(AreaName) || AreaName == _sourceAreaName)
        {
            AreaName = _sourceAreaName = AreaNameFrom(SourceFolder);
        }

        SqlSourceFolder found;
        try
        {
            found = await Task.Run(() => SqlSourceScan.Scan(SourceFolder, scan.Token), scan.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // 다른 폴더를 골랐거나 지웠다
        }

        if (_sourceScan != scan)
        {
            return;
        }

        _sourceScan = null;
        _source = found;
        var status = found.Files.Count == 0 ? WikiText.L(SetupText.SourceNone) : WikiText.F(SetupText.SourceFound, found.Files.Count);
        SourceStatus = fromConnect ? WikiText.L(SetupText.SourceFromConnect) + " " + status : status;
        if (string.IsNullOrWhiteSpace(ModulesText) || ModulesText == _sourceModules)
        {
            ModulesText = _sourceModules = string.Join(", ", SqlSourceScan.Modules(found.Files));
        }
    }

    /// <summary>
    /// 폴더 이름으로 만든 업무 이름: 끝의 「SQL」 은 떼고(이름이 SQL 뿐이면 그 위 폴더 이름), 쓸 수 없는 글자를 빼고 길이를 맞추며, 있는 업무와 겹치면 번호를 붙인다.
    /// </summary>
    private string AreaNameFrom(string folder)
    {
        var raw = TrimSql(WikiNames.FolderName(folder));
        if (raw.Length == 0 && Path.GetDirectoryName(folder) is { Length: > 0 } parent)
        {
            raw = TrimSql(WikiNames.FolderName(parent));
        }

        var name = WikiNames.Clean(string.Concat(raw.Where(c => !Path.GetInvalidFileNameChars().Contains(c) && c is not ('/' or '\\' or ':')))) ?? string.Empty;
        if (name.Length > MaxAreaNameLength - 4)
        {
            name = name[..(MaxAreaNameLength - 4)].TrimEnd(); // 번호 자리
        }

        var wanted = name;
        for (var n = 2; name.Length > 0 && _wiki.Areas.Any(a => string.Equals(a.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            name = $"{wanted} {n}";
        }

        return name;

        static string TrimSql(string text)
        {
            var trimmed = text.EndsWith("SQL", StringComparison.OrdinalIgnoreCase) ? text[..^3].TrimEnd(' ', '-', '_', '.') : text;
            return trimmed.Length > 0 && trimmed.Length == text.Length - 3 && char.IsAsciiLetter(trimmed[^1]) ? text : trimmed; // MySQL 처럼 낱말의 일부면 그대로
        }
    }

    private bool CanBrowseSource() => _request.SourceBlocked is null;

    /// <summary>원본 폴더 찾아보기.</summary>
    [RelayCommand(CanExecute = nameof(CanBrowseSource))]
    private async Task BrowseSourceAsync()
    {
        if (await _folders.PickFolderAsync(CancellationToken.None, WikiText.L(SetupText.SourcePickTitle)).ConfigureAwait(true) is { Length: > 0 } picked)
        {
            await UseSourceAsync(picked).ConfigureAwait(true);
        }
    }

    /// <summary>원본 폴더를 쓰지 않는다(빈 위키로 시작).</summary>
    [RelayCommand]
    private void ClearSource()
    {
        _sourceScan?.Cancel();
        _sourceScan = null;
        _source = null;
        SourceFolder = null;
        SourceStatus = string.Empty;
    }

    /// <summary>
    /// 「있는 위키 연결」 로 고른 폴더가 위키가 아니라 SQL 파일 폴더인가: 홈 아래 <c>SQL</c> 폴더가 없거나, 있어도 위키의 표지(규칙 파일·목차·스킬·위키 폴더)가 하나도 없고 대상 파일이 있다.
    /// 이런 폴더에는 규칙 파일·스킬을 쓰지 않고 새 위키의 원본으로 삼는다. 표지가 있으면 지금처럼 빠진 설정만 만든다.
    /// </summary>
    private static bool IsSourceOnly(string picked, string home, CancellationToken ct)
    {
        string[] marks = [SqlWikiLayout.IndexFile, "CLAUDE.md", "AGENTS.md", ".claude", ".agents", SqlWikiLayout.QueriesFolder, SqlWikiLayout.ConceptsFolder, SqlWikiLayout.TablesFolder];
        var sql = Path.Combine(home, SqlWikiLayout.FolderName);
        return SqlWikiLayout.Probe(home) switch
        {
            SqlWikiHomeState.NoSqlWiki => true,
            SqlWikiHomeState.Partial => !marks.Any(m => Path.Exists(Path.Combine(sql, m))),
            _ => false,
        } && SqlSourceScan.HasAny(picked, ct);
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

    // ---- 주 위키에서 채우기 --------------------------------------------------------------------------

    /// <summary>주 위키를 읽는 중.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FillHint), nameof(HasFillHint))]
    [NotifyCanExecuteChangedFor(nameof(FillFromMainCommand), nameof(CancelFillCommand))]
    private bool _isFilling;

    /// <summary>마지막 채우기의 결과 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FillHint), nameof(HasFillHint))]
    private string _fillStatus = string.Empty;

    /// <summary>단추 아래 글: 쓸 수 없는 까닭, 읽는 중, 마지막 결과 순.</summary>
    public string FillHint => _request.FillFromMain is null || _request.FillBlocked is not null ? _request.FillBlocked ?? string.Empty
        : SelectedMainWiki.Id is null ? WikiText.L(SetupText.FillNeedsMain)
        : IsFilling ? WikiText.L(SetupText.Filling)
        : FillStatus;

    public bool HasFillHint => FillHint.Length > 0;

    private bool CanFillFromMain() => !IsFilling && Result is null && _request is { FillFromMain: not null, FillBlocked: null } && SelectedMainWiki.Id is not null;

    /// <summary>
    /// 「주 위키에서 채우기」: 주 위키를 AI 로 읽어 모듈·업무 규칙을 채운다(접속이 없으면 DB 도). 적어 둔 글은 지우지 않고 없는 것만 뒤에 더한다.
    /// 질문 방식·시간 제한은 건드리지 않는다.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanFillFromMain))]
    private async Task FillFromMainAsync()
    {
        if (_request.FillFromMain is not { } fill || SelectedMainWiki.Id is not { } wiki)
        {
            return;
        }

        using var run = new CancellationTokenSource();
        _fill = run;
        IsFilling = true;
        FillStatus = string.Empty;
        try
        {
            var folders = _source is null ? [] : SqlSourceScan.Modules(_source.Files);
            var outcome = await fill(wiki, new SqlSetupInput(ResolveAreaName(), SplitModules(ModulesText), folders), run.Token).ConfigureAwait(true);
            if (!run.IsCancellationRequested)
            {
                FillStatus = outcome.Result is { } values ? Merge(values) : outcome.Error ?? string.Empty;
            }
        }
        catch (OperationCanceledException) when (run.IsCancellationRequested)
        {
            // 멈췄거나 창을 닫았다
        }
        finally
        {
            _fill = null;
            IsFilling = false;
        }
    }

    private bool CanCancelFill() => IsFilling;

    [RelayCommand(CanExecute = nameof(CanCancelFill))]
    private void CancelFill() => _fill?.Cancel();

    /// <summary>창을 닫을 때: 뒤에서 돌던 폴더 찾기와 채우기를 멈춘다.</summary>
    public void StopWork()
    {
        _sourceScan?.Cancel();
        _sourceScan = null;
        _connectProbe?.Cancel();
        _fill?.Cancel();
    }

    /// <summary>받은 값 가운데 없는 것만 더하고 알릴 글을 돌려준다.</summary>
    private string Merge(SqlSetupResult values)
    {
        var modules = SplitModules(ModulesText);
        var newModules = values.Modules.Where(m => !modules.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        if (newModules.Count > 0)
        {
            ModulesText = string.Join(", ", modules.Concat(newModules));
        }

        var newRules = values.Rules.Where(r => !Rules.Contains(r, StringComparison.Ordinal)).ToList();
        if (newRules.Count > 0)
        {
            var kept = Rules.TrimEnd();
            Rules = (kept.Length == 0 ? "" : kept + "\n") + string.Join('\n', newRules.Select(r => "- " + r));
        }

        if (!HasConnection && values.Db is { } db)
        {
            Db = db; // 접속이 있으면 그 접속의 DB 가 맞다
        }

        return newModules.Count + newRules.Count == 0 ? WikiText.L(SetupText.FillNothing) : WikiText.F(SetupText.FillDone, newModules.Count, newRules.Count);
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

    // ---- 명령 --------------------------------------------------------------------------------

    /// <summary>「새로 만들기」 의 업무 홈 찾아보기.</summary>
    [RelayCommand]
    private async Task BrowseHomeAsync()
    {
        if (await _folders.PickFolderAsync(CancellationToken.None, WikiText.L(SetupText.HomePickTitle)).ConfigureAwait(true) is { Length: > 0 } picked)
        {
            Mode = SqlWikiSetupMode.Create;
            Home = picked;
        }
    }

    /// <summary>「있는 위키 연결」 의 찾아보기: 고른 폴더가 <c>SQL</c> 이면 그 위가 업무 홈, 아니면 고른 폴더가 업무 홈.</summary>
    [RelayCommand]
    private async Task BrowseConnectAsync()
    {
        if (await _folders.PickFolderAsync(CancellationToken.None, WikiText.L(SetupText.HomePickTitle)).ConfigureAwait(true) is not { Length: > 0 } picked)
        {
            return;
        }

        var home = ResolveHome(picked);
        bool sourceOnly;
        _connectProbe?.Cancel();
        using var probe = new CancellationTokenSource();
        _connectProbe = probe;
        try
        {
            sourceOnly = await Task.Run(() => IsSourceOnly(picked, home, probe.Token), probe.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return; // 창을 닫았거나 다른 폴더를 골랐다
        }
        finally
        {
            if (_connectProbe == probe)
            {
                _connectProbe = null;
            }
        }

        if (sourceOnly && _request.SourceBlocked is { } blocked)
        {
            Mode = SqlWikiSetupMode.Connect; // 연결하면 빠진 설정을 원본 폴더 안에 쓰게 된다: 까닭만 보인다
            ConnectFolder = null;
            ConnectStatus = blocked;
            return;
        }

        if (sourceOnly)
        {
            await UseSourceAsync(picked, fromConnect: true).ConfigureAwait(true); // 위키가 아니라 SQL 파일 폴더다
            return;
        }

        Mode = SqlWikiSetupMode.Connect;
        ConnectFolder = home;
    }

    private bool CanGoNext() => CanNext || Result is not null;

    /// <summary>1쪽 「다음」: 새로 만들기·빠진 설정이면 2쪽, 쓸 수 있는 위키 연결이면 바로 끝낸다.</summary>
    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task NextAsync()
    {
        if (Result is not null)
        {
            CloseRequested?.Invoke(this, Result);
            return;
        }

        if (!CanNext || Page != 1)
        {
            return;
        }

        if (Mode == SqlWikiSetupMode.Connect && _connectState == SqlWikiHomeState.Ready)
        {
            await FinishCoreAsync().ConfigureAwait(true);
            return;
        }

        Page = 2;
    }

    private bool CanGoBack() => Result is null;

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void Back()
    {
        Page = 1;
    }

    /// <summary>2쪽 끝내기: 파일 만들기 → git 시작 → 결과. git 실패 뒤에는 「닫기」.</summary>
    [RelayCommand(CanExecute = nameof(CanGoNext))]
    private async Task FinishAsync()
    {
        if (Result is not null)
        {
            CloseRequested?.Invoke(this, Result);
            return;
        }

        if (CanNext && Page == 2)
        {
            await FinishCoreAsync().ConfigureAwait(true);
        }
    }

    /// <summary>취소. 이미 파일을 만들었으면(git 경고로 열려 있음) 결과를 그대로 돌려준다.</summary>
    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, Result);

    private async Task FinishCoreAsync()
    {
        _fill?.Cancel(); // 채우는 중에 끝내면 지금 적힌 값으로 만든다
        var connecting = Mode == SqlWikiSetupMode.Connect;
        var home = connecting ? ConnectFolder! : Path.GetFullPath(Home.Trim());
        var area = connecting ? ConnectArea(home) : new SqlWikiArea(Guid.NewGuid(), WikiNames.Clean(AreaName)!, home);
        var sql = area.SqlFolder;
        var ready = connecting && _connectState == SqlWikiHomeState.Ready;
        var setup = BuildSetup() with { AreaName = area.Name, Home = home };

        IReadOnlyList<string> created;
        try
        {
            created = ready ? []
                : connecting ? await Task.Run(() => SqlWikiScaffold.CreateMissing(sql, setup)).ConfigureAwait(true)
                : await Task.Run(() => SqlWikiScaffold.Create(setup)).ConfigureAwait(true);
        }
        catch (SqlWikiScaffoldException)
        {
            Error = WikiText.L(SetupText.AlreadyWiki);
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Error = WikiText.F(SetupText.CreateFailed, ex.Message);
            return;
        }

        // git 은 새로 만든 위키에만 시작한다. 있는 위키를 연결할 때는(빠진 설정만 만들 때도) git 을 저절로 만들지 않는다:
        // 연결한 폴더가 다른 저장소 안에 있을 수 있다. .git 이 없는 위키는 등록 파일만 쓰고 기록·AI 정리를 건너뛴다.
        if (!connecting && !Directory.Exists(Path.Combine(sql, ".git")) && !File.Exists(Path.Combine(sql, ".git")))
        {
            var outcome = await _git.InitAsync(sql, CancellationToken.None).ConfigureAwait(true);
            if (!outcome.Ok)
            {
                Warning = WikiText.F(SetupText.GitFailed, WikiText.L(outcome.Message));
            }
        }

        // 만든 사람이 사용자다: 새로 만들었거나, ① 스킬이고 그 SKILL.md 를 이번에 이 창이 썼을 때만 확인한 것으로 저장한다.
        // 빠진 설정만 만든 연결의 ② index.md 는 Oranda 가 만든 위키가 아니므로 첫 질문 때 확인 창을 띄운다.
        var consented = !connecting
            || (QuestionMode == WikiMode.Skill && created.Contains(".claude/skills/sql/SKILL.md", StringComparer.Ordinal));
        Result = new SqlWikiSetupResult(area, DefaultForConnection, created, QuestionMode, consented)
        {
            IsNew = !connecting,
            SourceFolder = !connecting && _source is not { Files.Count: 0 } ? SourceFolder : null, // 아직 찾는 중이면 그대로 넘긴다(자동 등록 창이 다시 찾는다)
        };
        if (!HasWarning)
        {
            CloseRequested?.Invoke(this, Result);
        }
    }

    // ---- 검사 --------------------------------------------------------------------------------

    private void Recompute()
    {
        var error = Page == 1 ? Page1Error(out var ok) : Page2Error(out ok);
        Error = error;
        CanNext = ok;
    }

    private string Page1Error(out bool ok)
    {
        ok = false;
        if (Mode == SqlWikiSetupMode.Connect)
        {
            if (ConnectFolder is null)
            {
                return string.Empty;
            }

            if (_connectState is SqlWikiHomeState.Ready or SqlWikiHomeState.Partial)
            {
                ok = true;
                return string.Empty;
            }

            return WikiText.L(SetupText.NotFound);
        }

        if (WikiNames.Clean(AreaName) is not { } name)
        {
            return string.Empty;
        }

        if (name.Length > MaxAreaNameLength)
        {
            return WikiText.F(SetupText.NameTooLong, MaxAreaNameLength);
        }

        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal) || name is "." or "..")
        {
            return WikiText.L(SetupText.NameBadChars);
        }

        if (_wiki.Areas.Any(a => string.Equals(a.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)))
        {
            return WikiText.L(SetupText.NameTaken);
        }

        if (string.IsNullOrWhiteSpace(Home))
        {
            return WikiText.L(SetupText.HomeEmpty);
        }

        if (!Path.IsPathFullyQualified(Home.Trim()))
        {
            return WikiText.L(SetupText.HomeNotRooted);
        }

        if (OverlapsSource(Home.Trim()))
        {
            return WikiText.L(SetupText.SourceOverlap); // 「이미 위키」 보다 먼저: 「있는 위키 연결」 로 가도 다시 이리로 온다
        }

        var state = SqlWikiLayout.Probe(Home.Trim());
        if (state == SqlWikiHomeState.Ready || (state == SqlWikiHomeState.Partial && HasEntries(Path.Combine(Home.Trim(), SqlWikiLayout.FolderName))))
        {
            return WikiText.L(SetupText.AlreadyWiki);
        }

        ok = true;
        return string.Empty;
    }

    private string Page2Error(out bool ok)
    {
        var bad = SplitModules(ModulesText).FirstOrDefault(m => !SqlWikiLayout.IsModuleName(m)); // 설정 파일을 읽을 때와 같은 규칙(맞지 않는 모듈은 읽을 때 빠진다)
        ok = bad is null;
        return bad is null ? string.Empty : WikiText.F(SetupText.ModuleBad, bad);
    }

    // ---- 도움 --------------------------------------------------------------------------------

    private SqlWikiSetup BuildSetup() => new(
        ResolveAreaName(),
        Mode == SqlWikiSetupMode.Connect && ConnectFolder is { } connect ? connect : Home,
        WikiAgentKind.ClaudeCode, // 실행 AI 는 늘 Claude Code(지금 위키 실행은 Codex 스킬을 고를 수 없다, 조정 결정 2026-12-15). 스킬은 두 AI 용으로 다 만든다.
        QuestionMode,
        Db,
        SplitModules(ModulesText),
        SelectedMainWiki.Folder,
        TimeoutSeconds,
        string.IsNullOrWhiteSpace(Rules) ? null : Rules.Trim());

    private string ResolveAreaName() =>
        Mode == SqlWikiSetupMode.Connect && ConnectFolder is { } home ? ConnectArea(home).Name : WikiNames.Clean(AreaName) ?? string.Empty;

    /// <summary>
    /// 연결할 업무: 같은 홈의 업무가 이미 있으면 그 id·이름. 아니면 <c>oranda-wiki.json</c> 의 업무 이름(없으면 폴더 이름)으로 새 업무를 만들고,
    /// 다른 업무와 이름이 겹치면 뒤에 번호를 붙인다.
    /// </summary>
    private SqlWikiArea ConnectArea(string home)
    {
        if (_wiki.Areas.FirstOrDefault(a => WikiNames.SameFolder(a.Home, home)) is { } known)
        {
            return known with { Home = home };
        }

        var wanted = ReadConfigArea(home) ?? WikiNames.FolderName(home);
        if (wanted.Length > MaxAreaNameLength)
        {
            wanted = wanted[..MaxAreaNameLength].TrimEnd();
        }

        var name = wanted;
        for (var n = 2; _wiki.Areas.Any(a => string.Equals(a.Name.Trim(), name, StringComparison.OrdinalIgnoreCase)); n++)
        {
            name = $"{wanted} ({n})";
        }

        _connectAreaId ??= Guid.NewGuid();
        return new SqlWikiArea(_connectAreaId.Value, name, home);
    }

    private static string? ReadConfigArea(string home)
    {
        try
        {
            var path = Path.Combine(home, SqlWikiLayout.FolderName, SqlWikiLayout.ConfigFile);
            return File.Exists(path) && SqlWikiConfig.Read(File.ReadAllText(path)) is { } config ? WikiNames.Clean(config.Area) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string ResolveHome(string picked) => SqlWikiLayout.ResolveHome(picked);

    private static IReadOnlyList<string> SplitModules(string text) =>
        [.. text.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    private static bool HasEntries(string folder)
    {
        try
        {
            return Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static int CountMarkdown(string home, string folder)
    {
        try
        {
            var path = Path.Combine(home, SqlWikiLayout.FolderName, folder);
            return Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.md", SearchOption.AllDirectories).Count() : 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }
}
