using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Core.Metadata;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>자동 등록 안내 글(한국어 원문 + literals-en.json 영어).</summary>
internal static class AutoRegisterText
{
    public const string SkipExisting = "이미 있음";
    public const string SkipNotQuery = "쿼리 아님";
    public const string OtherConnectionTabs = "다른 접속의 탭 {0}개는 뺐습니다";
    public const string Placeholder = "검토 필요: {0}";
    public const string Saved = "저장함";
    public const string ReadFailed = "파일을 읽지 못했습니다: {0}";
    public const string Summary = "저장 {0}건 · 건너뜀 {1}건 · 실패 {2}건";
    public const string PickTitle = "자동 등록할 SQL 파일";
    public const string SqlFiles = "SQL 파일";
    public const string PickFolderTitle = "자동 등록할 SQL 폴더";
    public const string Reading = "파일을 읽는 중…";
    public const string FolderRead = "파일 {0}개에서 쿼리 {1}개를 찾았습니다";
    public const string FolderEmpty = "이 폴더에서 새로 읽을 SQL 파일을 찾지 못했습니다(.sql · .sqd · sql 블록이 있는 .md)";
    public const string LeftNotQuery = "쿼리가 아닌 문장 {0}개는 뺐습니다";
    public const string LeftTooLarge = "5MB 를 넘는 파일 {0}개는 뺐습니다";
    public const string LeftUnreadable = "읽지 못한 파일 {0}개는 뺐습니다";
    public const string Plan = "처리할 쿼리 {0}건 · AI 실행 약 {1}번";
    public const string PlanNoAi = "처리할 쿼리 {0}건 · AI 를 쓰지 않아 질문은 「검토 필요」 로 남습니다";
    public const string PlanNothing = "폴더나 파일을 더한 뒤 「시작」 을 누르세요";
    public const string PlanLeftover = "지난번에 정리하지 못한 쿼리 {0}건을 이어서 정리합니다";
    public const string Filling = "AI 가 채우는 중…";
    public const string FillFailed = "AI 실행 실패: {0} · 다음 「시작」 에서 다시 합니다";
    public const string StageFill = "질문을 채워 저장하는 중";
    public const string StageIngest = "개인 위키 정리 중…";
    public const string StageTables = "DB 테이블 정보를 읽는 중 {0}/{1}";
    public const string Stopping = "멈추는 중… 저장한 쿼리를 정리한 뒤 멈춥니다";
    public const string StoppedFill = "AI 실행이 잇달아 {0}번 실패해 멈췄습니다. 까닭을 푼 뒤 「시작」 을 누르면 이어서 합니다: {1}";
    public const string StoppedIngest = "개인 위키 정리가 잇달아 {0}번 실패해 멈췄습니다. 「시작」 을 누르면 이어서 합니다";
    public const string ConsentStop = "위키 사용 확인을 받지 못해 아무것도 저장하지 않았습니다. 이 업무의 SQL 위키가 위키 목록에 있는지 보고 「시작」 을 다시 누르세요";
    public const string TablesDone = "테이블 레이아웃 {0}개를 schema/ 에 썼습니다(그대로 {1}개)";
    public const string TablesMissing = "찾지 못한 이름 {0}개";
    public const string TablesFailed = "테이블 정보를 다 읽지 못했습니다: {0}";
    public const string BusyWindow = "자동 등록이 돌고 있습니다. 끝난 뒤 이 창을 닫고 「SQL 파일로 자동 등록…」 을 다시 열어 「{0}」 의 폴더를 더하세요";
    public const string TablesNoConnection = "접속 없이 연 창이라 DB 테이블 정보를 읽을 수 없습니다";
    public const string TablesNotConnected = "접속이 열려 있지 않습니다. 이 접속을 연 뒤 다시 켜세요";
}

/// <summary>열린 SQL 편집기 탭 하나(자동 등록의 출처). <paramref name="Text"/> 는 탭 글 전체, <paramref name="ConnectionId"/> 는 탭의 접속(없으면 null).</summary>
public sealed record WikiAutoRegisterTab(Guid Id, string Title, string Text, Guid? ConnectionId);

/// <summary>자동 등록에 고른 출처 하나: SQL 파일(경로), 폴더(경로) 또는 편집기 탭(제목).</summary>
/// <param name="Label">목록에 보일 글(경로 또는 탭 제목).</param>
/// <param name="Key">같은 출처를 두 번 넣지 않게 가르는 값(전체 경로 또는 탭 id).</param>
/// <param name="Count">나눈 문장 수(폴더는 쿼리 수).</param>
public sealed record WikiAutoRegisterSource(string Label, string Key, int Count);

/// <summary>채우기 한 번의 재료.</summary>
/// <param name="Sql">나눈 문장 그대로.</param>
/// <param name="Db">DB 종류.</param>
/// <param name="Tables">쓰는 테이블.</param>
/// <param name="Origin">나온 파일(폴더 기준 상대 경로)이나 편집기 탭 이름. AI 에 이름 힌트로 준다.</param>
/// <param name="Title">원본 안의 제목(마크다운 제목·작업 공간 탭 이름). 값을 가리는 접속이면 보내지 않는다.</param>
/// <param name="Note">원본 마크다운의 설명. 값을 가리는 접속이면 보내지 않는다.</param>
public sealed record WikiFillRequest(string Sql, string Db, IReadOnlyList<string> Tables, string? Origin = null, string? Title = null, string? Note = null);

/// <summary>채우기 결과. <paramref name="Error"/> 가 있으면 AI 실행이 실패했다(시간 초과·한도 등): 저장하지 않고 다음에 다시 한다. 둘 다 null 이면 채우지 않았거나 답을 읽지 못했다.</summary>
public sealed record WikiFillOutcome(SqlFillResult? Result, string? Error = null);

/// <summary>자동 등록이 부르는 일. 앱은 <see cref="WikiRegisterFlow.CreateAutoWork"/> 를 쓴다.</summary>
public interface IWikiAutoRegisterWork
{
    /// <summary>이 실행이 AI(채우기·넣기)를 쓴다.</summary>
    bool UsesAi { get; }

    /// <summary>
    /// 실행을 시작할 때 한 번: AI 를 쓰면 위키 사용 확인을 받는다. 받지 못하면 안내 글을(그 실행은 아무것도 저장하지 않는다), 아니면 null 을 돌려준다.
    /// </summary>
    Task<string?> BeginAsync(CancellationToken ct);

    /// <summary>한 건 등록과 같은 AI 채우기. 취소는 예외로, 실행 실패는 <see cref="WikiFillOutcome.Error"/> 로 낸다. 동시에 여러 번 부를 수 있다.</summary>
    Task<WikiFillOutcome> FillAsync(WikiFillRequest request, CancellationToken ct);

    /// <summary>쿼리 파일을 쓰고 기록한다(<see cref="WikiRegisterService.SaveAsync"/>). 앞선 정리를 기다려야 하면 <paramref name="waiting"/> 에 알린다.</summary>
    Task<RegisterSaved> SaveAsync(QueryDocument document, Action<string>? waiting, CancellationToken ct);

    /// <summary>저장한 파일들을 한 번에 넣는다. 할 수 없으면 <see cref="WikiIngestState.Skipped"/> 와 까닭.</summary>
    Task<WikiIngestOutcome> IngestAsync(IReadOnlyList<string> relativePaths, CancellationToken ct);

    /// <summary>앞선 실행에서 저장했지만 넣지 못한 쿼리(<see cref="PendingIngest"/>). 지금 넣을 수 없는 것은 뺀다. 파일을 읽으므로 화면 스레드 밖에서 부른다.</summary>
    IReadOnlyList<string> Leftovers();

    /// <summary>DB 에서 읽은 테이블 레이아웃을 쓰고 기록한다(<see cref="WikiRegisterService.SaveLayoutsAsync"/>).</summary>
    Task<TableLayoutWrite> SaveLayoutsAsync(IReadOnlyList<TableInfo> tables, CancellationToken ct);
}

/// <summary>자동 등록할 문장 하나. 값 점검의 기본 체크를 그대로 적용한 SQL(<see cref="BoundSql"/>)을 미리 만들어 둔다.</summary>
public sealed partial class WikiAutoRegisterItem : ObservableObject
{
    internal WikiAutoRegisterItem(string origin, string sql, bool isQuery, bool production, string? note = null, string? module = null, string? title = null)
    {
        Source = origin;
        Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim();
        Origin = Title is null ? origin : origin + " · " + Title;
        Sql = sql;
        IsQuery = isQuery;
        Note = note;
        Module = module;
        if (!isQuery)
        {
            (BoundSql, Binds, Tables) = (sql, [], []); // 저장하지 않는 문장: 값 점검을 하지 않는다(적재 스크립트의 INSERT 수만 줄)
            Preview = OneLine(sql, 120);
            return;
        }

        var chosen = SqlValueScanner.Scan(sql, production).Values.Where(v => v.CheckedByDefault && v.Bindable).ToList();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>();
        var unnamed = 0;
        foreach (var value in chosen)
        {
            var name = value.SuggestedName;
            if (!WikiRegisterViewModel.IsBindName(name) || !used.Add(name))
            {
                do
                {
                    name = "V" + (++unnamed).ToString(CultureInfo.InvariantCulture); // 따옴표 열 이름(한글 등)은 바인드 이름이 될 수 없다
                }
                while (!used.Add(name));
            }

            names.Add(name);
        }

        (BoundSql, Binds) = SqlBindRewriter.Apply(sql, chosen, names);
        Tables = WikiRegisterViewModel.TablesOf(sql);
        Preview = OneLine(BoundSql, 120);
        Key = QueryDocumentFormat.SqlKey(sql);
        BoundKey = QueryDocumentFormat.SqlKey(BoundSql);
    }

    /// <summary>나온 곳(파일 이름·폴더 기준 상대 경로·탭 제목, 작업 공간 탭·마크다운 제목은 뒤에 붙인다).</summary>
    public string Origin { get; }

    /// <summary><see cref="Origin"/> 에서 제목을 뺀 것(파일·탭 이름).</summary>
    internal string Source { get; }

    /// <summary>원본 안의 제목(마크다운 제목·작업 공간 탭 이름). 없으면 null.</summary>
    internal string? Title { get; }

    /// <summary>원본 마크다운에서 이 SQL 앞에 적힌 설명. 없으면 null.</summary>
    internal string? Note { get; }

    /// <summary>원본 폴더의 맨 위 하위 폴더 이름에서 만든 모듈. AI 가 모듈을 고르지 못했을 때 쓴다. 없으면 null.</summary>
    internal string? Module { get; }

    /// <summary>같은 SQL 을 가르는 열쇠(원래 글·바인드로 바꾼 글). 조회가 아니면 빈 글.</summary>
    internal string Key { get; } = "";

    internal string BoundKey { get; } = "";

    /// <summary>조회 문장(<c>SELECT</c>·<c>WITH</c>)이다. 아니면 「쿼리 아님」 으로 건너뛴다.</summary>
    public bool IsQuery { get; }

    /// <summary>나눈 문장 그대로(끝 <c>;</c> 없음).</summary>
    public string Sql { get; }

    /// <summary>기본 체크한 리터럴을 바인드로 바꾼 SQL(파일에 들어갈 글).</summary>
    public string BoundSql { get; }

    /// <summary>바인드 이름·타입(값 없음).</summary>
    public IReadOnlyList<QueryBind> Binds { get; }

    /// <summary>쓰는 테이블.</summary>
    public IReadOnlyList<string> Tables { get; }

    /// <summary>목록에 보일 한 줄(바꾼 SQL, 공백 하나로).</summary>
    public string Preview { get; }

    /// <summary>건너뛰는 까닭(「이미 있음」·「쿼리 아님」). 처리할 것이면 null.</summary>
    [ObservableProperty]
    private string? _skip;

    /// <summary>처리 결과(「저장함」 또는 실패 까닭). 아직이면 빈 글.</summary>
    [ObservableProperty]
    private string _status = "";

    /// <summary>저장했으면 SQL 위키 폴더 기준 상대 경로. 아니면 null.</summary>
    [ObservableProperty]
    private string? _savedPath;

    /// <summary>목록의 상태 칸: 건너뜀 까닭 또는 처리 결과.</summary>
    public string State => Skip ?? Status;

    /// <summary>이 창에서 실패한 횟수. 다음 「시작」 은 실패하지 않은 문장부터 한다(늘 실패하는 문장이 뒤를 막지 않게).</summary>
    internal int Failures { get; set; }

    internal bool IsDone => SavedPath is not null;

    internal bool IsPending => Skip is null && !IsDone;

    partial void OnSkipChanged(string? value) => OnPropertyChanged(nameof(State));

    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(State));

    /// <summary>공백을 하나로 줄인 앞 <paramref name="max"/> 글자.</summary>
    internal static string OneLine(string text, int max)
    {
        var collapsed = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var e = StringInfo.GetTextElementEnumerator(collapsed);
        var sb = new StringBuilder();
        for (var n = 0; n < max && e.MoveNext(); n++)
        {
            sb.Append(e.GetTextElement());
        }

        return sb.ToString().TrimEnd();
    }
}

/// <summary>
/// 「SQL 파일로 자동 등록」 창(설계 2026-12-15 §6 여러 건, 2026-12-16 폴더). 고른 파일·폴더·열린 편집기 탭을 문장으로 나누고, <see cref="ChunkSize"/>건씩 묶어
/// 문장마다 AI 채우기(동시에 <see cref="MaxParallel"/>개) → 값 점검 기본 체크 적용 → 「검토 대기」(<see cref="QueryStatus.PendingReview"/>) 저장 → 그 묶음을 넣기 한 번. 건수 제한은 없다.
/// 쿼리는 DB 에 실행하지 않는다. 「DB 테이블 정보 포함」 을 켜면 이미 열린 접속의 사전만 읽는다(<see cref="IWikiTableReader"/>).
/// </summary>
public sealed partial class WikiAutoRegisterViewModel : ObservableObject
{
    /// <summary>한 묶음(채우기·저장 → 넣기 한 번)의 문장 수.</summary>
    public const int ChunkSize = 10;

    /// <summary>AI 실행이 잇달아 이만큼 실패하면 멈춘다.</summary>
    public const int MaxFillErrors = 3;

    /// <summary>넣기가 잇달아 이만큼 실패하면 멈춘다.</summary>
    public const int MaxIngestErrors = 2;

    /// <summary>앞선 실행에서 남은 넣기의 한 묶음. 한 번 실패한 것들이라 작게 나눈다.</summary>
    public const int LeftoverChunkSize = 5;

    private readonly SqlWikiConfig _config;
    private readonly string _author;
    private readonly DateOnly _today;
    private readonly bool _production;
    private readonly HashSet<string> _files = new(StringComparer.Ordinal); // 이미 읽은 파일(폴더로 넣은 것 포함)
    private CancellationTokenSource? _run;
    private CancellationTokenSource? _load;
    private bool _closed;
    private int _tablesRead; // 레이아웃을 다 읽었을 때의 쿼리 수(더 늘지 않았으면 다시 읽을 것이 없다)

    public WikiAutoRegisterViewModel(SqlWikiArea area, SqlWikiConfig config, string author, DateOnly today, bool production)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(config);
        Area = area;
        _config = config;
        _author = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim();
        _today = today;
        _production = production;
        Db = string.Equals(config.Db, "tibero", StringComparison.OrdinalIgnoreCase) ? "tibero" : "oracle";
    }

    /// <summary>등록할 업무.</summary>
    public SqlWikiArea Area { get; }

    /// <summary>창 위에 보일 업무 SQL 위키 경로.</summary>
    public string AreaText => Area.Name + " · " + Area.SqlFolder;

    /// <summary>이 창의 접속(운영 여부·값 가림·AI 허용을 정한 접속). 없으면 null. 「열린 탭 더하기」 는 이 접속의 탭만 넣는다.</summary>
    public Guid? ConnectionId { get; init; }

    /// <summary>파일에 적을 DB 종류(<c>oracle</c> 또는 <c>tibero</c>).</summary>
    public string Db { get; init; }

    /// <summary>
    /// 이 창의 접속은 AI 허용이 「끔」 이라 등록할 수 없다(<see cref="RegisterText.AccessOffBlocked"/>): 「시작」 이 꺼지고 요약에 그 까닭이 늘 보이며 아무것도 저장하지 않는다.
    /// </summary>
    public bool Blocked
    {
        get => _blocked;
        init
        {
            _blocked = value;
            Summary = value ? WikiText.L(RegisterText.AccessOffBlocked) : "";
        }
    }

    private readonly bool _blocked;

    /// <summary>요약에 안내를 쓴다. 등록할 수 없는 창이면 그 까닭을 앞에 남긴다.</summary>
    private void Note(string text) =>
        Summary = _blocked ? WikiText.L(RegisterText.AccessOffBlocked) + "\n" + text : text;

    /// <summary>채우기·저장·넣기. null 이면 시작할 수 없다.</summary>
    public IWikiAutoRegisterWork? Work { get; init; }

    /// <summary>동시에 돌리는 채우기 수.</summary>
    internal int MaxParallel { get; init; } = 3;

    /// <summary>「DB 테이블 정보 포함」 의 사전 읽기. null 이면 체크가 꺼져 있다.</summary>
    public IWikiTableReader? TableReader
    {
        get => _tableReader;
        init
        {
            _tableReader = value;
            RefreshTables();
        }
    }

    private readonly IWikiTableReader? _tableReader;

    /// <summary>창을 열자마자 읽을 폴더(폴더로 새 위키를 만들었을 때). 없으면 null.</summary>
    public string? StartFolder { get; init; }

    /// <summary>「DB 테이블 정보 포함」: 목록의 쿼리가 쓰는 테이블의 컬럼·키를 DB 사전에서 읽어 <c>schema/</c> 에 쓴다.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _includeTables;

    partial void OnIncludeTablesChanged(bool value) => _tablesRead = 0; // 껐다 켜면 다시 읽는다

    /// <summary>DB 테이블 정보를 읽을 수 없는 까닭. 읽을 수 있으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanIncludeTables), nameof(HasTablesReason))]
    private string _tablesReason = "";

    public bool HasTablesReason => TablesReason.Length > 0;

    public bool CanIncludeTables => !IsRunning && _tableReader is not null && TablesReason.Length == 0;

    /// <summary>접속이 열렸는지 다시 살핀다(창이 앞으로 올 때마다). 닫혔으면 체크를 푼다.</summary>
    public void RefreshTables()
    {
        if (IsRunning)
        {
            return;
        }

        TablesReason = _tableReader?.BlockedReason(ConnectionId) ?? "";
        if (!CanIncludeTables)
        {
            IncludeTables = false;
        }
    }

    /// <summary>「폴더 더하기…」 의 폴더 고르기. null 이면 단추가 꺼진다.</summary>
    public Func<CancellationToken, Task<string?>>? PickFolder
    {
        get => _pickFolder;
        set
        {
            _pickFolder = value;
            AddFolderCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<CancellationToken, Task<string?>>? _pickFolder;

    /// <summary>「파일 더하기…」 의 파일 고르기. null 이면 단추가 꺼진다.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<string>>>? PickFiles
    {
        get => _pickFiles;
        set
        {
            _pickFiles = value;
            AddFilesCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<CancellationToken, Task<IReadOnlyList<string>>>? _pickFiles;

    /// <summary>「열린 탭 더하기」 의 탭 읽기. null 이면 단추가 꺼진다.</summary>
    public Func<IReadOnlyList<WikiAutoRegisterTab>>? ReadTabs
    {
        get => _readTabs;
        set
        {
            _readTabs = value;
            AddTabsCommand.NotifyCanExecuteChanged();
        }
    }

    private Func<IReadOnlyList<WikiAutoRegisterTab>>? _readTabs;

    /// <summary>고른 출처들.</summary>
    public ObservableCollection<WikiAutoRegisterSource> Sources { get; } = [];

    /// <summary>나눈 문장들.</summary>
    public ObservableCollection<WikiAutoRegisterItem> Items { get; } = [];

    /// <summary>진행: 「처리한 수/처리할 수」.</summary>
    [ObservableProperty]
    private string _progress = "";

    /// <summary>등록하는 중(시작~마지막 넣기 끝).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(CanIncludeTables))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(CancelCommand), nameof(AddFilesCommand), nameof(AddFolderCommand), nameof(AddTabsCommand))]
    private bool _isRunning;

    /// <summary>파일·폴더를 읽는 중.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(AddFilesCommand), nameof(AddFolderCommand), nameof(AddTabsCommand))]
    private bool _isLoading;

    public bool IsBusy => IsRunning || IsLoading;

    /// <summary>「멈추기」 를 눌러 멈추는 중(저장한 것을 넣고 멈춘다).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isStopping;

    /// <summary>지금 하는 일(「개인 위키 정리 중…」 등) 또는 시작하기 전의 할 일(「처리할 쿼리 120건 · AI 실행 약 132번」).</summary>
    [ObservableProperty]
    private string _stage = "";

    /// <summary>앞선 실행에서 넣지 못하고 남은 쿼리 수.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private int _leftover;

    /// <summary>마지막 실행의 요약(저장·건너뜀·실패 수와 넣기 결과) 또는 안내.</summary>
    [ObservableProperty]
    private string _summary = "";

    public bool HasSummary => Summary.Length > 0;

    partial void OnSummaryChanged(string value) => OnPropertyChanged(nameof(HasSummary));

    /// <summary>읽은 출처 하나. <paramref name="Notes"/> 는 요약에 알릴 것(읽지 못한 파일 등).</summary>
    private sealed record Loaded(string Label, string Key, IReadOnlyList<string> Files, IReadOnlyList<WikiAutoRegisterItem> Items, IReadOnlyList<string> Notes, bool Listed = true);

    /// <summary>업무 위키에 이미 있는 SQL 의 열쇠와, 넣지 못하고 남은 쿼리.</summary>
    private sealed record Snapshot(HashSet<string> Keys, IReadOnlyList<string> Leftovers);

    /// <summary>파일들(<c>.sql</c>·<c>.sqd</c>·<c>.md</c>)을 읽어 문장으로 나눠 더한다. 이미 더한 파일은 건너뛴다. 읽지 못한 파일은 요약에 알린다.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Apply(LoadFiles([.. paths], CancellationToken.None));
        Classify(TakeSnapshot());
    }

    /// <summary>폴더를 하위까지 찾아 그 안의 쿼리를 모두 더한다(<see cref="SqlSourceScan"/>). 이미 읽은 파일은 건너뛰고, 조회가 아닌 문장은 목록에 넣지 않고 수만 알린다.</summary>
    public Task AddFolderAsync(string folder) => LoadAsync(ct => [LoadFolder(folder, ct)]);

    /// <summary>창을 열 때 한 번: 넣지 못하고 남은 쿼리를 살피고, 있으면 <see cref="StartFolder"/> 를 읽는다.</summary>
    public Task OpenAsync() => LoadAsync(ct => StartFolder is { } folder ? [LoadFolder(folder, ct)] : []);

    /// <summary>화면 스레드 밖에서 읽고 돌아와 목록에 더한다. 창을 닫으면 버린다.</summary>
    private async Task LoadAsync(Func<CancellationToken, IReadOnlyList<Loaded>> load)
    {
        if (IsBusy || _closed)
        {
            return;
        }

        using var source = new CancellationTokenSource();
        _load = source;
        IsLoading = true;
        Stage = WikiText.L(AutoRegisterText.Reading);
        try
        {
            var (loaded, snapshot) = await Task.Run(() => (load(source.Token), TakeSnapshot()), source.Token).ConfigureAwait(true);
            if (!source.IsCancellationRequested)
            {
                Apply(loaded);
                Classify(snapshot);
            }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            // 창을 닫았다
        }
        finally
        {
            _load = null;
            IsLoading = false;
            ShowPlan();
        }
    }

    private List<Loaded> LoadFiles(IReadOnlyList<string> paths, CancellationToken ct)
    {
        var result = new List<Loaded>();
        foreach (var full in paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).Where(p => !_files.Contains(p)))
        {
            ct.ThrowIfCancellationRequested();
            string? error = null;
            IReadOnlyList<WikiSqlPart>? parts = null;
            try
            {
                parts = WikiSqlSources.Read(full);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
            }

            result.Add(parts is null
                ? new Loaded(full, full, [], [], [WikiText.F(AutoRegisterText.ReadFailed, error ?? Path.GetFileName(full))], Listed: false)
                : new Loaded(full, full, [full], [.. ItemsOf(parts, Path.GetFileName(full), null, ct)], []));
        }

        return result;
    }

    private Loaded LoadFolder(string folder, CancellationToken ct)
    {
        var scan = SqlSourceScan.Scan(folder, ct);
        var items = new List<WikiAutoRegisterItem>();
        var files = new List<string>();
        var unreadable = scan.Unreadable;
        var others = 0;
        foreach (var file in scan.Files.Where(f => !_files.Contains(f.Path)))
        {
            ct.ThrowIfCancellationRequested();
            IReadOnlyList<WikiSqlPart>? parts;
            try
            {
                parts = WikiSqlSources.Read(file.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                parts = null;
            }

            if (parts is null)
            {
                unreadable++;
                continue;
            }

            files.Add(file.Path);
            foreach (var item in ItemsOf(parts, file.RelativePath, SqlSourceScan.ModuleName(file.TopFolder), ct))
            {
                if (item.IsQuery)
                {
                    items.Add(item);
                }
                else
                {
                    others++;
                }
            }
        }

        var notes = new List<string> { files.Count == 0 ? WikiText.L(AutoRegisterText.FolderEmpty) : WikiText.F(AutoRegisterText.FolderRead, files.Count, items.Count) };
        Note(others, AutoRegisterText.LeftNotQuery);
        Note(scan.TooLarge, AutoRegisterText.LeftTooLarge);
        Note(unreadable, AutoRegisterText.LeftUnreadable);
        return new Loaded(scan.Root + Path.DirectorySeparatorChar, scan.Root, files, items, [string.Join(" · ", notes)], Listed: files.Count > 0);

        void Note(int count, string text)
        {
            if (count > 0)
            {
                notes.Add(WikiText.F(text, count));
            }
        }
    }

    private IEnumerable<WikiAutoRegisterItem> ItemsOf(IReadOnlyList<WikiSqlPart> parts, string origin, string? module, CancellationToken ct)
    {
        foreach (var part in parts)
        {
            foreach (var (sql, isQuery) in Statements(part.Text))
            {
                ct.ThrowIfCancellationRequested();
                yield return new WikiAutoRegisterItem(origin, sql, isQuery, _production, part.Note, module, part.Title);
            }
        }
    }

    private void Apply(IReadOnlyList<Loaded> loaded)
    {
        foreach (var source in loaded)
        {
            _files.UnionWith(source.Files);
            foreach (var item in source.Items)
            {
                Items.Add(item);
            }

            if (source.Listed)
            {
                var row = new WikiAutoRegisterSource(source.Label, source.Key, source.Items.Count);
                var at = Sources.ToList().FindIndex(s => string.Equals(s.Key, source.Key, StringComparison.Ordinal));
                if (at < 0)
                {
                    Sources.Add(row);
                }
                else
                {
                    Sources[at] = row with { Count = Sources[at].Count + row.Count }; // 같은 폴더를 다시 더했다: 새 파일만큼 는다
                }
            }
        }

        if (string.Join('\n', loaded.SelectMany(l => l.Notes)) is { Length: > 0 } notes)
        {
            Note(notes);
        }
    }

    /// <summary>
    /// 편집기 탭들의 글 전체를 문장으로 나눠 더한다. 이미 더한 탭은 건너뛴다.
    /// 이 창의 접속(<see cref="ConnectionId"/>)과 다른 접속의 탭은 넣지 않고 요약에 그 수를 알린다: 운영 여부·값 가림·AI 허용을 이 창의 접속으로 정하기 때문이다.
    /// </summary>
    public Task AddTabsAsync(IEnumerable<WikiAutoRegisterTab> tabs)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var all = tabs.ToList();
        var mine = all.Where(t => t.ConnectionId == ConnectionId && !Sources.Any(s => s.Key == KeyOf(t))).DistinctBy(t => t.Id).ToList();
        var others = all.Count(t => t.ConnectionId != ConnectionId);
        return LoadAsync(ct =>
        {
            var loaded = mine.Select(t => new Loaded(t.Title, KeyOf(t), [], [.. ItemsOf([new WikiSqlPart(null, null, t.Text)], t.Title, null, ct)], [])).ToList();
            if (others > 0)
            {
                loaded.Add(new Loaded("", "", [], [], [WikiText.F(AutoRegisterText.OtherConnectionTabs, others)], Listed: false));
            }

            return loaded;
        });

        static string KeyOf(WikiAutoRegisterTab tab) => tab.Id.ToString("N");
    }

    /// <summary>
    /// 글을 문장으로 나눈다. SQL*Plus 명령(<c>SET</c>·<c>PROMPT</c> 등)과 빈 문장은 뺀다. 조회인지는 분리기의 분류(주석·힌트를 건너뛴 첫 낱말)로 가른다:
    /// <c>SELECT</c>·<c>WITH</c>(괄호로 시작하는 조회 포함)만 조회, DML·DDL·PL/SQL 블록·<c>VALUES</c> 등은 아니다.
    /// </summary>
    internal static IEnumerable<(string Sql, bool IsQuery)> Statements(string text) =>
        StatementSplitter.Split(text ?? "", SplitOptions.Default)
            .Where(s => s.Kind != StatementKind.SqlPlus)
            .Select(s => (Sql: Clean(s.Text), IsQuery: s.Kind == StatementKind.Query && s.Verb is null or "SELECT" or "WITH"))
            .Where(s => s.Sql.Length > 0);

    private static string Clean(string? text)
    {
        var s = (text ?? "").Trim();
        while (s.EndsWith(';'))
        {
            s = s[..^1].TrimEnd();
        }

        return s;
    }

    /// <summary>
    /// 건너뛸 것을 다시 가른다: 조회가 아니면 「쿼리 아님」, 업무 <c>queries/**</c> 나 앞 문장에 같은 SQL(<see cref="QueryDocumentFormat.SqlKey"/>, 원래 글 또는 바인드로 바꾼 글)이 있으면 「이미 있음」.
    /// 이미 저장한 문장은 그대로 둔다.
    /// </summary>
    private void Classify(Snapshot snapshot)
    {
        var seen = snapshot.Keys;
        foreach (var item in Items)
        {
            if (!item.IsQuery)
            {
                item.Skip = WikiText.L(AutoRegisterText.SkipNotQuery);
                continue;
            }

            if (!item.IsDone)
            {
                item.Skip = seen.Contains(item.Key) || seen.Contains(item.BoundKey) ? WikiText.L(AutoRegisterText.SkipExisting) : null;
            }

            seen.Add(item.Key);
            seen.Add(item.BoundKey);
        }

        Leftover = snapshot.Leftovers.Count;
        ShowPlan();
        StartCommand.NotifyCanExecuteChanged();
    }

    /// <summary>시작하기 전에 할 일을 보인다: 처리할 쿼리 수와 AI 실행 수, 이어서 정리할 쿼리 수. 아직 아무것도 없으면 무엇을 해야 하는지.</summary>
    private void ShowPlan()
    {
        if (IsBusy)
        {
            return;
        }

        var parts = new List<string>();
        if (Items.Count(i => i.IsPending) is var pending and > 0)
        {
            parts.Add(Work is { UsesAi: true }
                ? WikiText.F(AutoRegisterText.Plan, pending, pending + ((pending + ChunkSize - 1) / ChunkSize))
                : WikiText.F(AutoRegisterText.PlanNoAi, pending));
        }

        if (Leftover > 0)
        {
            parts.Add(WikiText.F(AutoRegisterText.PlanLeftover, Leftover));
        }

        if (parts.Count == 0 && Items.Count == 0)
        {
            parts.Add(WikiText.L(AutoRegisterText.PlanNothing));
        }

        Stage = _blocked ? "" : string.Join(" · ", parts);
    }

    private Snapshot TakeSnapshot() => new(ExistingKeys(), Work is { } work && !_blocked ? work.Leftovers() : []);

    /// <summary>업무 SQL 위키의 <c>queries/**/*.md</c> 에 든 SQL 의 열쇠. 읽지 못하거나 틀린 파일은 건너뛴다.</summary>
    private HashSet<string> ExistingKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var queries = Path.Combine(Area.SqlFolder, SqlWikiLayout.QueriesFolder);
        if (!Directory.Exists(queries))
        {
            return keys;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(queries, "*.md", SearchOption.AllDirectories))
            {
                try
                {
                    if (QueryDocumentFormat.Read(File.ReadAllText(file)) is { } doc)
                    {
                        keys.Add(QueryDocumentFormat.SqlKey(doc.Sql));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 읽지 못한 파일은 견주지 않는다
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 폴더를 다 읽지 못해도 읽은 만큼으로 가른다
        }

        return keys;
    }

    /// <summary>한 번의 실행이 모으는 것.</summary>
    private sealed class Run(int total)
    {
        public int Total { get; } = total;

        public int Done { get; set; }

        public int Saved { get; set; }

        public int Failed { get; set; }

        /// <summary>끝난 순서로 잇달아 실패한 채우기 수. <see cref="MaxFillErrors"/> 가 되면 기다리던 채우기를 시작하지 않는다.</summary>
        public int Streak;

        /// <summary>마지막으로 실패한 채우기의 까닭.</summary>
        public string? FillError { get; set; }

        /// <summary>목록 순서로 잇달아 실패한 채우기·넣기 수.</summary>
        public int FillErrors { get; set; }

        public int IngestErrors { get; set; }

        /// <summary>값이 남아 AI 에 보내지 않은 쿼리 수.</summary>
        public int ValuesLeft { get; set; }

        public bool Ingested { get; set; }

        /// <summary>마지막으로 실패하거나 건너뛴 넣기의 글.</summary>
        public string? IngestNote { get; set; }

        /// <summary>스스로 멈춘 까닭(잇단 실패).</summary>
        public string? Stopped { get; set; }

        public string? Tables { get; set; }
    }

    /// <summary>
    /// 위키 사용 확인(받지 못하면 아무것도 저장하지 않고 끝낸다) → (켰으면) DB 테이블 레이아웃 → 앞선 실행에서 남은 넣기 → <see cref="ChunkSize"/>건씩 채우기·「검토 대기」 저장 → 그 묶음 넣기.
    /// 취소하면 처리 중인 문장은 저장하지 않고, 그 묶음에서 이미 저장한 것을 넣은 뒤 멈춘다(넣기는 취소하지 않는다). 묶음 사이에서도 멈춘다.
    /// AI 실행이 실패한 문장은 저장하지 않고 남긴다(다음 시작에서 다시). 실패가 잇달면 스스로 멈춘다.
    /// 이 창에서 실패했던 문장은 맨 뒤에 하고, 남은 넣기가 실패해도 새 쿼리는 이어 간다.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (Work is not { } work || IsBusy || _blocked)
        {
            return; // 등록할 수 없는 접속이면 아무것도 저장하지 않는다
        }

        IsRunning = true;
        try
        {
            var snapshot = await Task.Run(TakeSnapshot, CancellationToken.None).ConfigureAwait(true);
            Classify(snapshot);
            var pending = Items.Where(i => i.IsPending).OrderBy(i => i.Failures).ToList();
            var run = new Run(pending.Count);
            Progress = Format(0, run.Total);
            Summary = "";
            try
            {
                if ((pending.Count > 0 || snapshot.Leftovers.Count > 0) && await work.BeginAsync(ct).ConfigureAwait(true) is { } refused)
                {
                    Summary = refused; // 자리 질문으로 저장하면 다음부터 「이미 있음」 이라 채울 길이 없다
                    return;
                }

                if (HasTablesToRead && _tableReader is { } reader && !ct.IsCancellationRequested)
                {
                    run.Tables = await ReadTablesAsync(work, reader, ct).ConfigureAwait(true);
                    Summary = run.Tables;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // 아래에서 멈춘다
            }

            foreach (var paths in snapshot.Leftovers.Chunk(LeftoverChunkSize))
            {
                if (ct.IsCancellationRequested || run.Stopped is not null)
                {
                    break;
                }

                await IngestAsync(work, paths, run).ConfigureAwait(true);
            }

            if (pending.Count > 0)
            {
                (run.Stopped, run.IngestErrors) = (null, 0); // 남은 것의 실패가 새 쿼리를 막지 않는다
            }

            foreach (var chunk in pending.Chunk(ChunkSize))
            {
                if (ct.IsCancellationRequested || run.Stopped is not null)
                {
                    break;
                }

                Stage = WikiText.L(AutoRegisterText.StageFill);
                var saved = await FillAndSaveAsync(work, chunk, run, ct).ConfigureAwait(true);
                if (saved.Count > 0)
                {
                    await IngestAsync(work, saved, run).ConfigureAwait(true); // 멈췄어도(창을 닫아도) 저장한 것은 넣는다
                }
            }

            Summary = Summarize(run, ct.IsCancellationRequested);
        }
        finally
        {
            var after = await Task.Run(TakeSnapshot, CancellationToken.None).ConfigureAwait(true);
            IsRunning = false;
            IsStopping = false;
            Classify(after);
            RefreshTables();
        }
    }

    private string Summarize(Run run, bool cancelled)
    {
        var counts = WikiText.F(AutoRegisterText.Summary, run.Saved, Items.Count(i => i.Skip is not null), run.Failed);
        var ingest = new List<string>();
        if (run.Ingested)
        {
            ingest.Add(WikiText.L(RegisterText.IngestDone));
        }

        if (run.ValuesLeft > 0)
        {
            ingest.Add(WikiText.F(RegisterText.ValuesLeft, run.ValuesLeft));
        }

        if (run.IngestNote is { Length: > 0 } note)
        {
            ingest.Add(note);
        }

        return Join(cancelled ? WikiText.L(RegisterText.Cancelled) + " · " + counts : counts, run.Stopped, run.Tables, string.Join(" · ", ingest));
    }

    private static string Join(params string?[] lines) => string.Join('\n', lines.Where(l => !string.IsNullOrEmpty(l)));

    /// <summary>목록의 모든 쿼리(이미 있는 것 포함)가 쓰는 테이블을 사전에서 읽어 쓴다. 실패해도 예외를 내지 않고 까닭을 글로 돌려준다: 쿼리 등록은 이어 간다.</summary>
    private async Task<string> ReadTablesAsync(IWikiAutoRegisterWork work, IWikiTableReader reader, CancellationToken ct)
    {
        var statements = Items.Where(i => i.IsQuery).Select(i => i.Sql).ToList();
        Stage = WikiText.F(AutoRegisterText.StageTables, 0, "…");
        var progress = new Progress<(int Done, int Total)>(p =>
        {
            if (IsRunning && p.Done < p.Total)
            {
                Stage = WikiText.F(AutoRegisterText.StageTables, p.Done, p.Total);
            }
        });
        var read = await reader.ReadAsync(ConnectionId, statements, progress, ct).ConfigureAwait(true);
        var parts = new List<string>();
        try
        {
            var written = await work.SaveLayoutsAsync(read.Tables, ct).ConfigureAwait(true);
            parts.Add(WikiText.F(AutoRegisterText.TablesDone, written.Written, written.Unchanged));
            if (read.Error is null)
            {
                _tablesRead = statements.Count;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            parts.Add(WikiText.F(AutoRegisterText.TablesFailed, ex.Message));
        }

        if (read.Missing > 0)
        {
            parts.Add(WikiText.F(AutoRegisterText.TablesMissing, read.Missing));
        }

        if (read.Error is { } error)
        {
            parts.Add(WikiText.F(AutoRegisterText.TablesFailed, error));
        }

        return string.Join(" · ", parts);
    }

    private async Task IngestAsync(IWikiAutoRegisterWork work, IReadOnlyList<string> paths, Run run)
    {
        Stage = WikiText.L(IsStopping ? AutoRegisterText.Stopping : AutoRegisterText.StageIngest);
        var outcome = await work.IngestAsync(paths, CancellationToken.None).ConfigureAwait(true);
        run.ValuesLeft += outcome.Left;
        switch (outcome.State)
        {
            case WikiIngestState.Done:
                run.Ingested = true;
                run.IngestErrors = 0;
                break;
            case WikiIngestState.Failed:
                run.IngestNote = WikiText.F(RegisterText.IngestFailed, outcome.Message);
                if (++run.IngestErrors >= MaxIngestErrors)
                {
                    run.Stopped = WikiText.F(AutoRegisterText.StoppedIngest, MaxIngestErrors);
                }

                break;
            default:
                run.IngestNote = outcome.Message.Length > 0 ? outcome.Message : run.IngestNote;
                break;
        }
    }

    /// <summary>한 묶음을 채우고(동시에 <see cref="MaxParallel"/>개) 목록 순서대로 저장한다. 저장한 상대 경로를 돌려준다.</summary>
    private async Task<List<string>> FillAndSaveAsync(IWikiAutoRegisterWork work, WikiAutoRegisterItem[] chunk, Run run, CancellationToken ct)
    {
        var saved = new List<string>();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var slots = new SemaphoreSlim(Math.Max(1, MaxParallel));
        var fills = chunk.Select(item => FillOneAsync(work, item, run, slots, linked.Token)).ToArray();
        try
        {
            for (var i = 0; i < chunk.Length; i++)
            {
                var fill = await fills[i].ConfigureAwait(true);
                if (ct.IsCancellationRequested)
                {
                    break; // 멈췄다: 처리 중인 문장은 저장하지 않는다
                }

                if (fill is null)
                {
                    run.Stopped = WikiText.F(AutoRegisterText.StoppedFill, MaxFillErrors, run.FillError ?? ""); // 앞선 채우기가 잇달아 실패해 시작하지 않았다
                    break;
                }

                var item = chunk[i];
                if (fill.Error is { } error)
                {
                    item.Status = WikiText.F(AutoRegisterText.FillFailed, error);
                    item.Failures++;
                    run.Failed++;
                    Progress = Format(++run.Done, run.Total);
                    if (++run.FillErrors >= MaxFillErrors)
                    {
                        run.Stopped = WikiText.F(AutoRegisterText.StoppedFill, MaxFillErrors, error);
                        break;
                    }

                    continue;
                }

                run.FillErrors = 0;
                try
                {
                    // 저장은 짧다: 파일을 쓰고 기록을 마칠 때까지 취소하지 않는다(쓴 파일이 넣기에서 빠지지 않게).
                    var result = await work.SaveAsync(Build(item, fill.Result), text => item.Status = text, CancellationToken.None).ConfigureAwait(true);
                    item.SavedPath = result.RelativePath;
                    item.Status = WikiText.L(AutoRegisterText.Saved);
                    saved.Add(result.RelativePath);
                    run.Saved++;
                }
                catch (Exception ex) when (ex is WikiRegisterException or IOException or UnauthorizedAccessException)
                {
                    item.Status = WikiText.F(RegisterText.SaveFailed, ex.Message);
                    item.Failures++;
                    run.Failed++;
                }

                Progress = Format(++run.Done, run.Total);
            }
        }
        finally
        {
            await linked.CancelAsync().ConfigureAwait(true);
            await Task.WhenAll(fills).ConfigureAwait(true); // 채우기는 예외를 내지 않는다(취소는 null)
            foreach (var item in chunk.Where(i => !i.IsDone && i.Status == WikiText.L(AutoRegisterText.Filling)))
            {
                item.Status = "";
            }
        }

        return saved;
    }

    /// <summary>차례를 기다려 한 문장을 채운다. 멈췄거나 앞선 채우기가 잇달아 실패해 시작하지 않았으면 null.</summary>
    private async Task<WikiFillOutcome?> FillOneAsync(IWikiAutoRegisterWork work, WikiAutoRegisterItem item, Run run, SemaphoreSlim slots, CancellationToken ct)
    {
        try
        {
            await slots.WaitAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        try
        {
            if (Volatile.Read(ref run.Streak) >= MaxFillErrors)
            {
                return null;
            }

            item.Status = work.UsesAi ? WikiText.L(AutoRegisterText.Filling) : "";
            var outcome = await work.FillAsync(new WikiFillRequest(item.Sql, Db, item.Tables, item.Source, item.Title, item.Note), ct).ConfigureAwait(true);
            if (outcome.Error is { } error)
            {
                run.FillError = error;
                Interlocked.Increment(ref run.Streak);
            }
            else
            {
                Volatile.Write(ref run.Streak, 0);
            }

            return outcome;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            slots.Release();
        }
    }

    private static string Format(int done, int total) => done.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture);

    /// <summary>한 문장의 등록 문서. 채운 값이 없으면 자리 질문. 모듈은 AI 가 고른 것, 원본 폴더 이름과 같은 것, 설정의 첫 모듈 순.</summary>
    private QueryDocument Build(WikiAutoRegisterItem item, SqlFillResult? fill)
    {
        var question = string.IsNullOrWhiteSpace(fill?.Question)
            ? WikiText.F(AutoRegisterText.Placeholder, WikiAutoRegisterItem.OneLine(item.BoundSql, 40))
            : fill.Question.Trim();
        var modules = _config.Modules.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();
        var module = Known(fill?.Module)
            ?? Known(item.Module)
            ?? modules.FirstOrDefault()
            ?? SqlWikiLayout.DefaultModule;
        var concepts = fill is null
            ? []
            : fill.Concepts.Concat(fill.NewConcepts).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        return new QueryDocument(
            question,
            string.IsNullOrWhiteSpace(fill?.Description) ? null : fill.Description.Trim(),
            module,
            item.Tables,
            item.Binds,
            concepts,
            _author,
            _today,
            "editor",
            Db,
            QueryStatus.PendingReview,
            item.BoundSql);

        string? Known(string? name) => name is null ? null : modules.FirstOrDefault(x => string.Equals(x, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private bool CanStart() => !IsBusy && !_blocked && Work is not null
        && (Leftover > 0 || Items.Any(i => i.IsPending) || HasTablesToRead);

    /// <summary>아직 레이아웃을 읽지 않은 쿼리가 있다(이어서 시작할 때마다 사전을 처음부터 읽지 않는다).</summary>
    private bool HasTablesToRead => IncludeTables && Items.Count(i => i.IsQuery) > _tablesRead;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        using var run = new CancellationTokenSource();
        _run = run;
        try
        {
            await RunAsync(run.Token).ConfigureAwait(true);
        }
        finally
        {
            _run = null;
        }
    }

    private bool CanCancel() => IsRunning && !IsStopping;

    /// <summary>멈춘다: 처리 중인 문장은 저장하지 않고, 이미 저장한 것은 넣은 뒤 멈춘다(정리 중이면 그 정리까지 마친다).</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        IsStopping = true;
        Stage = WikiText.L(AutoRegisterText.Stopping);
        Cancel(_run);
    }

    /// <summary>창을 닫을 때: 읽기를 버리고, 실행 중이면 멈춘다.</summary>
    public void Stop()
    {
        _closed = true;
        Cancel(_load);
        Cancel(_run);
    }

    private static void Cancel(CancellationTokenSource? source)
    {
        try
        {
            source?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 이미 끝났다
        }
    }

    private bool CanAddFiles() => !IsBusy && PickFiles is not null;

    [RelayCommand(CanExecute = nameof(CanAddFiles))]
    private async Task AddFilesAsync(CancellationToken ct)
    {
        if (PickFiles is { } pick && await pick(ct).ConfigureAwait(true) is { Count: > 0 } paths)
        {
            await LoadAsync(loadCt => LoadFiles(paths, loadCt)).ConfigureAwait(true);
        }
    }

    private bool CanAddFolder() => !IsBusy && PickFolder is not null;

    [RelayCommand(CanExecute = nameof(CanAddFolder))]
    private async Task AddFolderAsync(CancellationToken ct)
    {
        if (PickFolder is { } pick && await pick(ct).ConfigureAwait(true) is { Length: > 0 } folder)
        {
            await AddFolderAsync(folder).ConfigureAwait(true);
        }
    }

    private bool CanAddTabs() => !IsBusy && ReadTabs is not null;

    [RelayCommand(CanExecute = nameof(CanAddTabs))]
    private Task AddTabsAsync() => ReadTabs is { } read ? AddTabsAsync(read()) : Task.CompletedTask;
}
