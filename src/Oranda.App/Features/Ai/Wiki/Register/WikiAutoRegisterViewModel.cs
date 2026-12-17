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
    public const string SkipReviewed = "이미 있음 · 검토함";
    public const string SkipGone = "원본에서 없어짐 · 위키에는 남아 있음";
    public const string PlanChanged = "바뀜";
    public const string PlanRegenerate = "다시 생성";
    public const string Updated = "바뀐 내용으로 고침";
    public const string Regenerated = "다시 생성함";
    public const string SkipNotQuery = "쿼리 아님";
    public const string SkipShort = "{0}줄 이하 · 분석 안 함";
    public const string OtherConnectionTabs = "다른 접속의 탭 {0}개는 뺐습니다";
    public const string Placeholder = "검토 필요: {0}";
    public const string Saved = "저장함";
    public const string ReadFailed = "파일을 읽지 못했습니다: {0}";
    public const string Summary = "저장 {0}건 · 건너뜀 {1}건 · 실패 {2}건";
    public const string SummaryKinds = "저장한 것 가운데 바뀐 쿼리 {0}건 · 다시 생성 {1}건";
    public const string GoneNote = "원본에서 없어진 쿼리 {0}건은 위키에 남아 있습니다. 필요 없으면 「내 위키 쿼리」 에서 지우세요";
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
    public const string PlanKinds = "새 쿼리 {0} · 바뀜 {1} · 다시 생성 {2}";
    public const string PlanOrigins = "원본 위치를 적을 쿼리 {0}건";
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
/// <param name="Previous">SQL 이 바뀌기 전에 등록한 질문·설명. 바뀐 쿼리를 고칠 때만.</param>
public sealed record WikiFillRequest(string Sql, string Db, IReadOnlyList<string> Tables, string? Origin = null, string? Title = null, string? Note = null, string? Previous = null);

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

    /// <summary>쿼리 파일을 쓰고 기록한다(<see cref="WikiRegisterService.SaveAsync"/>). 앞선 정리를 기다려야 하면 <paramref name="waiting"/> 에 알린다. <paramref name="origin"/> 은 원본 문장(파일이 아니면 null).</summary>
    Task<RegisterSaved> SaveAsync(QueryDocument document, QueryOrigin? origin, Action<string>? waiting, CancellationToken ct);

    /// <summary>등록된 쿼리를 제자리에서 고쳐 쓰고 기록한다(<see cref="WikiRegisterService.UpdateAsync"/>).</summary>
    Task<RegisterSaved> UpdateAsync(string relativePath, Func<QueryDocument, QueryDocument> change, string verb, QueryOrigin? origin, Action<string>? waiting, CancellationToken ct);

    /// <summary>이미 등록된 쿼리의 원본과 원본 폴더를 적는다(<see cref="WikiRegisterService.RecordOriginsAsync"/>). AI 를 쓰지 않는다.</summary>
    Task<WikiFileOutcome> RecordSourcesAsync(IReadOnlyDictionary<string, QueryOrigin> origins, IReadOnlyCollection<string> folders, CancellationToken ct);

    /// <summary>저장한 파일들을 한 번에 넣는다. 할 수 없으면 <see cref="WikiIngestState.Skipped"/> 와 까닭.</summary>
    Task<WikiIngestOutcome> IngestAsync(IReadOnlyList<string> relativePaths, CancellationToken ct);

    /// <summary>앞선 실행에서 저장했지만 넣지 못한 쿼리(<see cref="PendingIngest"/>). 지금 넣을 수 없는 것은 뺀다. 파일을 읽으므로 화면 스레드 밖에서 부른다.</summary>
    IReadOnlyList<string> Leftovers();

    /// <summary>DB 에서 읽은 테이블 레이아웃을 쓰고 기록한다(<see cref="WikiRegisterService.SaveLayoutsAsync"/>).</summary>
    Task<TableLayoutWrite> SaveLayoutsAsync(IReadOnlyList<TableInfo> tables, CancellationToken ct);
}

/// <summary>자동 등록이 문장 하나에 할 일.</summary>
internal enum WikiAutoRegisterAction
{
    /// <summary>새 파일로 등록한다.</summary>
    Register,

    /// <summary>원본이 바뀌었다: 등록된 파일을 고친다.</summary>
    Update,

    /// <summary>SQL 은 그대로 두고 질문·설명·개념만 새로 쓴다.</summary>
    Regenerate,
}

/// <summary>자동 등록할 문장 하나. 값 점검의 기본 체크를 그대로 적용한 SQL(<see cref="BoundSql"/>)을 미리 만들어 둔다.</summary>
public sealed partial class WikiAutoRegisterItem : ObservableObject
{
    internal WikiAutoRegisterItem(string origin, string sql, bool isQuery, bool production, string? note = null, string? module = null, string? title = null, string? file = null)
    {
        FilePath = file;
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

    /// <summary>원본 파일의 전체 경로. 편집기 탭이면 null.</summary>
    internal string? FilePath { get; }

    /// <summary>이 문장을 넣은 출처(<see cref="WikiAutoRegisterSource.Key"/>).</summary>
    internal string SourceKey { get; set; } = "";

    /// <summary>원본에서 없어진 등록 쿼리를 알리는 줄이다(처리하지 않는다).</summary>
    internal bool IsGone { get; init; }

    /// <summary>할 일. <see cref="WikiAutoRegisterAction.Register"/> 가 아니면 <see cref="Target"/> 을 고친다.</summary>
    internal WikiAutoRegisterAction Action { get; private set; }

    /// <summary>고칠 등록 쿼리. 새로 등록할 것이면 null.</summary>
    internal RegisteredQuery? Target { get; private set; }

    internal void Assign(WikiAutoRegisterAction action, RegisteredQuery? target, string plan)
    {
        (Action, Target, Plan) = (action, target, plan);
        Skip = null;
    }

    /// <summary>이 문장의 원본 기록. 파일에서 온 것이 아니면 null.</summary>
    internal QueryOrigin? ToOrigin() => FilePath is { } file ? QueryOrigin.Of(file, Title, Key) : null;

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

    /// <summary>시작하면 할 일(「바뀜」·「다시 생성」). 새 쿼리면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(State))]
    private string _plan = "";

    /// <summary>저장했으면 SQL 위키 폴더 기준 상대 경로. 아니면 null.</summary>
    [ObservableProperty]
    private string? _savedPath;

    /// <summary>목록의 상태 칸: 건너뜀 까닭, 처리 결과, 할 일 차례.</summary>
    public string State => Skip ?? (Status.Length > 0 ? Status : Plan);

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
    private readonly Dictionary<string, DateTime> _files = new(StringComparer.Ordinal); // 이미 읽은 파일(폴더로 넣은 것 포함, QueryOrigin.Normal 경로) → 읽은 때의 수정 시각
    private readonly List<string> _folders = []; // 이 창에서 읽은 폴더
    private readonly Dictionary<string, QueryOrigin> _origins = new(StringComparer.Ordinal); // 시작할 때 원본을 적을 등록 쿼리
    private Snapshot? _snapshot;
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

    /// <summary>채우기·정리에 쓸 모델(목록에서 고르거나 직접 적는다). 「시작」 을 누를 때 저장한다.</summary>
    public WikiModelChoice Model
    {
        get => _model;
        init
        {
            _model = value ?? throw new ArgumentNullException(nameof(value));
            _model.PropertyChanged += (_, _) => StartCommand.NotifyCanExecuteChanged();
        }
    }

    private readonly WikiModelChoice _model = new(null, null);

    /// <summary>이 창이 AI 를 쓴다(모델 고르기·다시 생성을 보인다).</summary>
    public bool UsesAi => !_blocked && Work is { UsesAi: true };

    public bool CanEditOptions => !IsRunning;

    /// <summary>「이미 있는 쿼리도 다시 생성」: 「검토 대기」 인 같은 쿼리의 질문·설명·개념을 AI 가 새로 쓴다. 사람이 검토한 쿼리는 그대로 둔다.</summary>
    [ObservableProperty]
    private bool _regenerate;

    partial void OnRegenerateChanged(bool value)
    {
        if (value)
        {
            foreach (var item in Items.Where(i => i.IsDone))
            {
                (item.SavedPath, item.Status) = (null, ""); // 이 창에서 방금 저장한 것도 다시 생성할 수 있다
            }
        }

        if (_snapshot is { } snapshot)
        {
            Classify(snapshot);
        }
    }

    /// <summary>동시에 돌리는 채우기 수.</summary>
    internal int MaxParallel { get; init; } = 3;

    /// <summary>코드가 이 줄 수 이하인 쿼리는 분석하지 않는다(<see cref="SqlCodeLines.ShortMax"/>). 시험은 0 으로 끈다.</summary>
    internal int ShortMax { get; set; } = SqlCodeLines.ShortMax;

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
    [NotifyPropertyChangedFor(nameof(IsBusy), nameof(CanIncludeTables), nameof(CanEditOptions))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(CancelCommand), nameof(AddFilesCommand), nameof(AddFolderCommand), nameof(AddTabsCommand), nameof(ReadAgainCommand))]
    private bool _isRunning;

    /// <summary>파일·폴더를 읽는 중.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(AddFilesCommand), nameof(AddFolderCommand), nameof(AddTabsCommand), nameof(ReadAgainCommand))]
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
    private sealed record Loaded(string Label, string Key, IReadOnlyList<ReadFile> Files, IReadOnlyList<WikiAutoRegisterItem> Items, IReadOnlyList<string> Notes, bool Listed = true)
    {
        /// <summary>하위까지 읽은 폴더. 폴더로 읽은 것이 아니면 null.</summary>
        public string? Folder { get; init; }
    }

    /// <summary>읽은 파일과 그때의 수정 시각.</summary>
    private sealed record ReadFile(string Path, DateTime Modified);

    /// <summary>화면 스레드 밖에서 읽은 업무 위키의 지금 모습.</summary>
    /// <param name="Registered">등록된 쿼리.</param>
    /// <param name="Missing">등록된 쿼리의 원본 파일 가운데 지금 없는 것.</param>
    /// <param name="Folders">전에 등록한 원본 폴더 가운데 지금 있는 것.</param>
    /// <param name="Leftovers">넣지 못하고 남은 쿼리.</param>
    private sealed record Snapshot(IReadOnlyList<RegisteredQuery> Registered, IReadOnlySet<string> Missing, IReadOnlyList<string> Folders, IReadOnlyList<string> Leftovers);

    /// <summary>파일들(<c>.sql</c>·<c>.sqd</c>·<c>.md</c>)을 읽어 문장으로 나눠 더한다. 이미 더한 파일은 건너뛴다. 읽지 못한 파일은 요약에 알린다.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        Apply(LoadFiles([.. paths], CancellationToken.None));
        Classify(TakeSnapshot());
    }

    /// <summary>
    /// 폴더를 하위까지 찾아 그 안의 쿼리를 모두 더한다(<see cref="SqlSourceScan"/>). 이미 읽은 파일은 그 뒤에 바뀐 것만 다시 읽고, 조회가 아닌 문장은 목록에 넣지 않고 수만 알린다.
    /// </summary>
    public Task AddFolderAsync(string folder) => LoadAsync(ct => [LoadFolder(folder, ct)]);

    /// <summary>창을 열 때 한 번: 넣지 못하고 남은 쿼리를 살피고, 있으면 <see cref="StartFolder"/> 를 읽는다.</summary>
    public Task OpenAsync() => LoadAsync(ct => StartFolder is { } folder ? [LoadFolder(folder, ct)] : []);

    /// <summary>전에 등록한 폴더들을 다시 읽어 더해지거나 바뀌거나 없어진 쿼리를 찾는다. 다른 폴더 안의 폴더는 따로 읽지 않는다.</summary>
    [RelayCommand(CanExecute = nameof(CanReadAgain))]
    private Task ReadAgainAsync()
    {
        // 한글 이름은 같은 폴더라도 풀어 쓴 경로(macOS 파인더)와 모아 쓴 경로(적어 둔 것)가 따로 올 수 있다.
        var all = _folders.Concat(_snapshot?.Folders ?? []).DistinctBy(QueryOrigin.Normal, StringComparer.Ordinal).ToList();
        var roots = all.Where(f => !all.Any(other => other != f && IsUnder(QueryOrigin.Normal(f), QueryOrigin.Normal(other)))).ToList();
        return LoadAsync(ct => [.. roots.Select(f => LoadFolder(f, ct))]);
    }

    private bool CanReadAgain() => !IsBusy && (_snapshot is { Folders.Count: > 0 } || _folders.Count > 0);

    private static bool IsUnder(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal);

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
        foreach (var full in paths.Select(Path.GetFullPath).Distinct(StringComparer.Ordinal).Where(p => !IsRead(p)))
        {
            ct.ThrowIfCancellationRequested();
            string? error = null;
            var modified = File.GetLastWriteTimeUtc(full);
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
                : new Loaded(full, full, [new ReadFile(full, modified)], [.. ItemsOf(parts, Path.GetFileName(full), null, full, ct)], []));
        }

        return result;
    }

    /// <summary>이미 읽었고 그 뒤에 바뀌지 않은 파일이다.</summary>
    private bool IsRead(string path) => _files.TryGetValue(QueryOrigin.Normal(path), out var modified) && modified == File.GetLastWriteTimeUtc(path);

    private Loaded LoadFolder(string folder, CancellationToken ct)
    {
        var scan = SqlSourceScan.Scan(folder, ct);
        var items = new List<WikiAutoRegisterItem>();
        var files = new List<ReadFile>();
        var unreadable = scan.Unreadable;
        var others = 0;
        foreach (var file in scan.Files.Where(f => !IsRead(f.Path)))
        {
            ct.ThrowIfCancellationRequested();
            var modified = File.GetLastWriteTimeUtc(file.Path);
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

            files.Add(new ReadFile(file.Path, modified));
            foreach (var item in ItemsOf(parts, file.RelativePath, SqlSourceScan.ModuleName(file.TopFolder), file.Path, ct))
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
        return new Loaded(scan.Root + Path.DirectorySeparatorChar, scan.Root, files, items, [string.Join(" · ", notes)], Listed: files.Count > 0) { Folder = scan.Files.Count > 0 ? scan.Root : null };

        void Note(int count, string text)
        {
            if (count > 0)
            {
                notes.Add(WikiText.F(text, count));
            }
        }
    }

    private IEnumerable<WikiAutoRegisterItem> ItemsOf(IReadOnlyList<WikiSqlPart> parts, string origin, string? module, string? file, CancellationToken ct)
    {
        foreach (var part in parts)
        {
            foreach (var (sql, isQuery) in Statements(part.Text))
            {
                ct.ThrowIfCancellationRequested();
                yield return new WikiAutoRegisterItem(origin, sql, isQuery, _production, part.Note, module, part.Title, file);
            }
        }
    }

    private void Apply(IReadOnlyList<Loaded> loaded)
    {
        foreach (var source in loaded)
        {
            var key = QueryOrigin.Normal(source.Key);

            // 다시 읽은 파일의 옛 문장은 새 문장으로 바꾼다.
            var again = source.Files.Select(f => QueryOrigin.Normal(f.Path)).Where(_files.ContainsKey).ToHashSet(StringComparer.Ordinal);
            if (again.Count > 0)
            {
                Remove(i => i.FilePath is { } file && again.Contains(QueryOrigin.Normal(file)));
            }

            foreach (var file in source.Files)
            {
                _files[QueryOrigin.Normal(file.Path)] = file.Modified;
            }

            if (source.Folder is { } folder && !_folders.Any(f => QueryOrigin.Normal(f) == QueryOrigin.Normal(folder)))
            {
                _folders.Add(folder);
            }

            foreach (var item in source.Items)
            {
                item.SourceKey = key;
                Items.Add(item);
            }

            if (source.Listed && !Sources.Any(s => string.Equals(s.Key, key, StringComparison.Ordinal)))
            {
                Sources.Add(new WikiAutoRegisterSource(source.Label, key, 0));
            }
        }

        var counts = Items.CountBy(i => i.SourceKey).ToDictionary(StringComparer.Ordinal);
        for (var i = 0; i < Sources.Count; i++)
        {
            if (counts.GetValueOrDefault(Sources[i].Key) is var count && count != Sources[i].Count)
            {
                Sources[i] = Sources[i] with { Count = count };
            }
        }

        if (string.Join('\n', loaded.SelectMany(l => l.Notes)) is { Length: > 0 } notes)
        {
            Note(notes);
        }
    }

    private void Remove(Func<WikiAutoRegisterItem, bool> match)
    {
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (match(Items[i]))
            {
                Items.RemoveAt(i);
            }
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
            var loaded = mine.Select(t => new Loaded(t.Title, KeyOf(t), [], [.. ItemsOf([new WikiSqlPart(null, null, t.Text)], t.Title, null, null, ct)], [])).ToList();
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
    /// 할 일을 다시 가른다(<see cref="QuerySourceMatch"/>). 조회가 아니면 「쿼리 아님」, 코드가 10줄 이하면 「10줄 이하 · 분석 안 함」, 업무 위키나 앞 문장에 같은 SQL 이 있으면 「이미 있음」
    /// (「이미 있는 쿼리도 다시 생성」 을 켰고 「검토 대기」 면 다시 생성), 등록한 뒤 원본이 바뀐 문장은 「바뀜」. 원본에서 없어진 등록 쿼리는 목록 끝에 알리기만 한다.
    /// 이미 저장한 문장은 그대로 둔다.
    /// </summary>
    private void Classify(Snapshot snapshot)
    {
        _snapshot = snapshot;
        _origins.Clear();
        Remove(i => i.IsGone);
        foreach (var item in Items.Where(i => !i.IsQuery))
        {
            item.Skip = WikiText.L(AutoRegisterText.SkipNotQuery);
        }

        var queries = Items.Where(i => i.IsQuery).ToList();
        var compared = QuerySourceMatch.Compare(
            [.. queries.Select(i => new SourceQuery(i.FilePath, i.Title, i.Key, i.BoundKey))],
            snapshot.Registered,
            _files.Keys,
            file => snapshot.Missing.Contains(file) && _folders.Any(f => IsUnder(file, QueryOrigin.Normal(f))));
        for (var i = 0; i < queries.Count; i++)
        {
            if (!queries[i].IsDone)
            {
                Classify(queries[i], compared.Items[i], snapshot);
            }
        }

        foreach (var gone in compared.Gone)
        {
            Items.Add(new WikiAutoRegisterItem(ShortPath(gone.Origin!.File), gone.Document.Question, isQuery: false, _production, title: gone.Origin.Title)
            {
                IsGone = true,
                Skip = WikiText.L(AutoRegisterText.SkipGone),
            });
        }

        Leftover = snapshot.Leftovers.Count;
        ShowPlan();
        StartCommand.NotifyCanExecuteChanged();
        ReadAgainCommand.NotifyCanExecuteChanged();
    }

    /// <summary>이 창에서 읽은 폴더 안의 파일이면 그 폴더 기준 경로, 아니면 전체 경로.</summary>
    private string ShortPath(string file) =>
        _folders.Select(QueryOrigin.Normal).Where(f => IsUnder(file, f)).MinBy(f => f.Length) is { } folder ? Path.GetRelativePath(folder, file).Replace('\\', '/') : file;

    private void Classify(WikiAutoRegisterItem item, SourceQueryMatch match, Snapshot snapshot)
    {
        switch (match)
        {
            case { State: SourceQueryState.Changed } when IsShort(item):
                item.Skip = ShortText;
                break;
            case { State: SourceQueryState.Changed, Registered: { } old }:
                item.Assign(WikiAutoRegisterAction.Update, old, WikiText.L(AutoRegisterText.PlanChanged));
                break;
            case { State: SourceQueryState.Same, Registered: { } old }:
                // 원본을 모르거나(옛 판에서 등록) 원본 파일이 옮겨졌다: 다음에 바뀐 것을 알아보게 지금 자리를 적는다.
                if (item.ToOrigin() is { } origin && (old.Origin is null || (old.Origin.File != origin.File && snapshot.Missing.Contains(old.Origin.File))))
                {
                    _origins[old.RelativePath] = origin;
                }

                if (Regenerate && old.Document.Status == QueryStatus.PendingReview && IsShort(item))
                {
                    item.Skip = ShortText;
                }
                else if (Regenerate && old.Document.Status == QueryStatus.PendingReview)
                {
                    item.Assign(WikiAutoRegisterAction.Regenerate, old, WikiText.L(AutoRegisterText.PlanRegenerate));
                }
                else
                {
                    item.Skip = WikiText.L(Regenerate ? AutoRegisterText.SkipReviewed : AutoRegisterText.SkipExisting);
                }

                break;
            case { State: SourceQueryState.Repeated }:
                item.Skip = WikiText.L(AutoRegisterText.SkipExisting);
                break;
            case var _ when IsShort(item): // 새 쿼리
                item.Skip = ShortText;
                break;
            default:
                item.Assign(WikiAutoRegisterAction.Register, null, "");
                break;
        }
    }

    /// <summary>코드가 <see cref="ShortMax"/> 줄 이하인 짧은 쿼리는 AI 로 분석하지 않는다(새로 등록·바뀜·다시 생성 모두). 원본 위치를 적는 일은 AI 를 쓰지 않으므로 그대로 한다.</summary>
    private bool IsShort(WikiAutoRegisterItem item) => SqlCodeLines.Count(item.Sql) <= ShortMax;

    private string ShortText => WikiText.F(AutoRegisterText.SkipShort, ShortMax);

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
            var updates = Items.Count(i => i.IsPending && i.Action == WikiAutoRegisterAction.Update);
            var regenerates = Items.Count(i => i.IsPending && i.Action == WikiAutoRegisterAction.Regenerate);
            if (updates + regenerates > 0)
            {
                parts.Add(WikiText.F(AutoRegisterText.PlanKinds, pending - updates - regenerates, updates, regenerates));
            }
        }
        else if (_origins.Count > 0)
        {
            parts.Add(WikiText.F(AutoRegisterText.PlanOrigins, _origins.Count));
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

    /// <summary>업무 위키의 지금 모습을 읽는다(화면 스레드 밖에서). 읽지 못하거나 틀린 파일은 건너뛴다.</summary>
    private Snapshot TakeSnapshot()
    {
        var book = QueryOrigins.Read(Area.SqlFolder);
        List<RegisteredQuery> registered =
        [
            .. SqlWikiCatalog.Queries(Area.SqlFolder).Where(q => q.Document is not null).OrderBy(q => q.RelativePath, StringComparer.Ordinal)
                .Select(q => new RegisteredQuery(q.RelativePath, q.Document!, book.Queries.GetValueOrDefault(q.RelativePath))),
        ];
        var missing = registered.Select(r => r.Origin?.File).OfType<string>().Distinct(StringComparer.Ordinal).Where(f => !File.Exists(f)).ToHashSet(StringComparer.Ordinal);
        return new Snapshot(registered, missing, [.. book.Folders.Where(Directory.Exists)], Work is { } work && !_blocked ? work.Leftovers() : []);
    }

    /// <summary>한 번의 실행이 모으는 것.</summary>
    private sealed class Run(int total)
    {
        public int Total { get; } = total;

        public int Done { get; set; }

        public int Saved { get; set; }

        /// <summary><see cref="Saved"/> 가운데 바뀐 쿼리를 고친 수와 다시 생성한 수.</summary>
        public int Updated { get; set; }

        public int Regenerated { get; set; }

        /// <summary>원본 위치를 적지 못한 까닭.</summary>
        public string? OriginNote { get; set; }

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

                if ((_origins.Count > 0 || _folders.Count > 0) && !ct.IsCancellationRequested
                    && await work.RecordSourcesAsync(new Dictionary<string, QueryOrigin>(_origins, StringComparer.Ordinal), [.. _folders], ct).ConfigureAwait(true) is { Ok: false } failed)
                {
                    run.OriginNote = failed.Message; // 쿼리 등록은 이어 간다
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
            if (Regenerate && !Items.Any(i => i.IsPending && i.Action == WikiAutoRegisterAction.Regenerate))
            {
                Regenerate = false; // 다 했다: 한 번 더 하려면 다시 켠다
            }

            RefreshTables();
        }
    }

    private string Summarize(Run run, bool cancelled)
    {
        var counts = WikiText.F(AutoRegisterText.Summary, run.Saved, Items.Count(i => i.Skip is not null && !i.IsGone), run.Failed);
        var kinds = run.Updated + run.Regenerated > 0 ? WikiText.F(AutoRegisterText.SummaryKinds, run.Updated, run.Regenerated) : null;
        var gone = Items.Count(i => i.IsGone) is var left and > 0 ? WikiText.F(AutoRegisterText.GoneNote, left) : null;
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

        return Join(cancelled ? WikiText.L(RegisterText.Cancelled) + " · " + counts : counts, kinds, gone, run.Stopped, run.OriginNote, run.Tables, string.Join(" · ", ingest));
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
                if (item.Action == WikiAutoRegisterAction.Regenerate && string.IsNullOrWhiteSpace(fill.Result?.Question))
                {
                    item.Status = WikiText.L(RegisterText.FillFailed); // 새 글이 없으면 있던 글을 그대로 둔다
                    item.Failures++;
                    run.Failed++;
                    Progress = Format(++run.Done, run.Total);
                    continue;
                }

                try
                {
                    // 저장은 짧다: 파일을 쓰고 기록을 마칠 때까지 취소하지 않는다(쓴 파일이 넣기에서 빠지지 않게).
                    var result = await SaveAsync(work, item, fill.Result, run).ConfigureAwait(true);
                    item.SavedPath = result.RelativePath;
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

    /// <summary>할 일대로 저장한다: 새 파일, 바뀐 내용으로 고치기, 질문·설명만 새로 쓰기.</summary>
    private async Task<RegisterSaved> SaveAsync(IWikiAutoRegisterWork work, WikiAutoRegisterItem item, SqlFillResult? fill, Run run)
    {
        void Waiting(string text) => item.Status = text;
        RegisterSaved saved;
        switch (item)
        {
            case { Action: WikiAutoRegisterAction.Update, Target: { } old }:
                saved = await work.UpdateAsync(old.RelativePath, current => Update(current, item, fill), "update", item.ToOrigin(), Waiting, CancellationToken.None).ConfigureAwait(true);
                run.Updated++;
                item.Status = WikiText.L(AutoRegisterText.Updated);
                return saved;
            case { Action: WikiAutoRegisterAction.Regenerate, Target: { } old }:
                // AI 가 쓰는 사이 사람이 검토했으면 그 글을 그대로 둔다.
                saved = await work.UpdateAsync(old.RelativePath, current => current.Status == QueryStatus.PendingReview ? Rewrite(current, fill!) : current, "regenerate", item.ToOrigin(), Waiting, CancellationToken.None).ConfigureAwait(true);
                run.Regenerated++;
                item.Status = WikiText.L(AutoRegisterText.Regenerated);
                return saved;
            default:
                saved = await work.SaveAsync(Build(item, fill), item.ToOrigin(), Waiting, CancellationToken.None).ConfigureAwait(true);
                item.Status = WikiText.L(AutoRegisterText.Saved);
                return saved;
        }
    }

    /// <summary>원본이 바뀐 쿼리: SQL·바인드·테이블을 새것으로, 질문·설명·개념은 AI 가 쓴 것으로(없으면 있던 것). 사람이 다시 보도록 「검토 대기」 로 돌리고 팀에 올린 표시를 지운다(올린 것은 옛 SQL 이다).</summary>
    private static QueryDocument Update(QueryDocument current, WikiAutoRegisterItem item, SqlFillResult? fill) =>
        (string.IsNullOrWhiteSpace(fill?.Question) ? current : Rewrite(current, fill)) with
        {
            Sql = item.BoundSql,
            Binds = item.Binds,
            Tables = item.Tables,
            Status = QueryStatus.PendingReview,
            TeamPath = null,
        };

    /// <summary>질문·설명·개념만 AI 가 새로 쓴 것으로 바꾼다. SQL·작성자·등록일은 그대로, 상태는 「검토 대기」.</summary>
    internal static QueryDocument Rewrite(QueryDocument current, SqlFillResult fill) => current with
    {
        Question = fill.Question!.Trim(),
        Description = string.IsNullOrWhiteSpace(fill.Description) ? null : fill.Description.Trim(),
        Concepts = ConceptsOf(fill),
        Status = QueryStatus.PendingReview,
    };

    private static List<string> ConceptsOf(SqlFillResult fill) =>
        [.. fill.Concepts.Concat(fill.NewConcepts).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>바뀐 쿼리를 채울 때 AI 에 보일 앞의 질문·설명. 자리 질문(「검토 필요: …」)이면 null.</summary>
    private static string? PreviousOf(WikiAutoRegisterItem item) =>
        item is { Action: WikiAutoRegisterAction.Update, Target.Document: var old } && !IsPlaceholder(old.Question)
            ? string.IsNullOrWhiteSpace(old.Description) ? old.Question : old.Question + " · " + old.Description
            : null;

    private static bool IsPlaceholder(string question) =>
        new[] { AutoRegisterText.Placeholder, WikiText.L(AutoRegisterText.Placeholder) }.Any(p => question.StartsWith(p.Replace("{0}", "", StringComparison.Ordinal), StringComparison.Ordinal));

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
            var outcome = await work.FillAsync(new WikiFillRequest(item.Sql, Db, item.Tables, item.Source, item.Title, item.Note, PreviousOf(item)), ct).ConfigureAwait(true);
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
            : ConceptsOf(fill);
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

    private bool CanStart() => !IsBusy && !_blocked && Work is not null && (!UsesAi || Model.IsValid)
        && (Leftover > 0 || Items.Any(i => i.IsPending) || HasTablesToRead || _origins.Count > 0);

    /// <summary>아직 레이아웃을 읽지 않은 쿼리가 있다(이어서 시작할 때마다 사전을 처음부터 읽지 않는다).</summary>
    private bool HasTablesToRead => IncludeTables && Items.Count(i => i.IsQuery) > _tablesRead;

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        using var run = new CancellationTokenSource();
        _run = run;
        try
        {
            if (UsesAi)
            {
                await Model.SaveAsync(CancellationToken.None).ConfigureAwait(true);
            }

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
