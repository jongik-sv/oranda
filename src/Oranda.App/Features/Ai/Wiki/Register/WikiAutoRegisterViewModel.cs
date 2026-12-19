using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Wiki.Register;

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
}
