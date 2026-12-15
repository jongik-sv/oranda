using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>자동 등록 안내 글(한국어 원문 + literals-en.json 영어).</summary>
internal static class AutoRegisterText
{
    public const string SkipExisting = "이미 있음";
    public const string SkipOverCap = "{0}건 넘음";
    public const string SkipNotQuery = "쿼리 아님";
    public const string OtherConnectionTabs = "다른 접속의 탭 {0}개는 뺐습니다";
    public const string Placeholder = "검토 필요: {0}";
    public const string Saved = "저장함";
    public const string ReadFailed = "파일을 읽지 못했습니다: {0}";
    public const string Summary = "저장 {0}건 · 건너뜀 {1}건 · 실패 {2}건";
    public const string PickTitle = "자동 등록할 SQL 파일";
    public const string SqlFiles = "SQL 파일";
}

/// <summary>열린 SQL 편집기 탭 하나(자동 등록의 출처). <paramref name="Text"/> 는 탭 글 전체, <paramref name="ConnectionId"/> 는 탭의 접속(없으면 null).</summary>
public sealed record WikiAutoRegisterTab(Guid Id, string Title, string Text, Guid? ConnectionId);

/// <summary>자동 등록에 고른 출처 하나: <c>.sql</c> 파일(경로) 또는 편집기 탭(제목).</summary>
/// <param name="Label">목록에 보일 글(파일 경로 또는 탭 제목).</param>
/// <param name="Key">같은 출처를 두 번 넣지 않게 가르는 값(파일 전체 경로 또는 탭 id).</param>
/// <param name="Count">나눈 문장 수.</param>
public sealed record WikiAutoRegisterSource(string Label, string Key, int Count);

/// <summary>자동 등록이 한 건마다 부르는 일. 앱은 <see cref="WikiRegisterFlow.CreateAutoWork"/> 를 쓴다.</summary>
public interface IWikiAutoRegisterWork
{
    /// <summary>
    /// 실행을 시작할 때 한 번: AI 를 쓰면 위키 사용 확인을 받는다. 받지 못하면 그 실행의 채우기·넣기를 하지 않고(파일은 저장) 안내 글을, 아니면 null 을 돌려준다.
    /// </summary>
    Task<string?> BeginAsync(CancellationToken ct);

    /// <summary>한 건 등록과 같은 AI 채우기. 채우지 않거나(AI 없음·허용 끔·가릴 수 없음) 실패하면 null. 취소는 예외로 낸다.</summary>
    Task<SqlFillResult?> FillAsync(string sql, string db, IReadOnlyList<string> tables, CancellationToken ct);

    /// <summary>쿼리 파일을 쓰고 기록한다(<see cref="WikiRegisterService.SaveAsync(SqlWikiArea, QueryDocument, Action{string}?, CancellationToken)"/>). 앞선 정리를 기다려야 하면 <paramref name="waiting"/> 에 알린다.</summary>
    Task<RegisterSaved> SaveAsync(QueryDocument document, Action<string>? waiting, CancellationToken ct);

    /// <summary>저장한 파일들을 한 번에 넣는다. 할 수 없으면 <see cref="WikiIngestState.Skipped"/> 와 까닭.</summary>
    Task<WikiIngestOutcome> IngestAsync(IReadOnlyList<string> relativePaths, CancellationToken ct);
}

/// <summary>자동 등록할 문장 하나. 값 점검의 기본 체크를 그대로 적용한 SQL(<see cref="BoundSql"/>)을 미리 만들어 둔다.</summary>
public sealed partial class WikiAutoRegisterItem : ObservableObject
{
    internal WikiAutoRegisterItem(string origin, string sql, bool isQuery, bool production)
    {
        Origin = origin;
        Sql = sql;
        IsQuery = isQuery;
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
    }

    /// <summary>나온 곳(파일 이름 또는 탭 제목).</summary>
    public string Origin { get; }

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

    /// <summary>건너뛰는 까닭(「이미 있음」·「50건 넘음」). 처리할 것이면 null.</summary>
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
/// 「SQL 파일로 자동 등록」 창(설계 2026-12-15 §6 여러 건). 고른 <c>.sql</c> 파일·열린 편집기 탭을 문장으로 나누고, 문장마다 AI 채우기 → 값 점검 기본 체크 적용 →
/// 「검토 대기」(<see cref="QueryStatus.PendingReview"/>)로 저장한 뒤 저장한 파일 전부를 넣기 한 번으로 정리한다. 한 번에 최대 <see cref="MaxPerRun"/>건.
/// 등록은 DB 에 아무것도 실행하지 않는다.
/// </summary>
public sealed partial class WikiAutoRegisterViewModel : ObservableObject
{
    /// <summary>한 번에 처리하는 최대 문장 수(열린 결정 6의 기본값).</summary>
    public const int MaxPerRun = 50;

    private readonly SqlWikiConfig _config;
    private readonly string _author;
    private readonly DateOnly _today;
    private readonly bool _production;
    private CancellationTokenSource? _run;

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

    /// <summary>등록하는 중(시작~넣기 끝).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(CancelCommand), nameof(AddFilesCommand), nameof(AddTabsCommand))]
    private bool _isRunning;

    /// <summary>끝에 한 번 넣는 중(멈출 수 없다).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _isIngesting;

    /// <summary>마지막 실행의 요약(저장·건너뜀·실패 수와 넣기 결과) 또는 안내.</summary>
    [ObservableProperty]
    private string _summary = "";

    public bool HasSummary => Summary.Length > 0;

    partial void OnSummaryChanged(string value) => OnPropertyChanged(nameof(HasSummary));

    /// <summary>파일들을 읽어 문장으로 나눠 더한다. 이미 더한 파일은 건너뛴다. 읽지 못한 파일은 요약에 알린다.</summary>
    public void AddFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        foreach (var path in paths)
        {
            var full = Path.GetFullPath(path);
            if (Sources.Any(s => string.Equals(s.Key, full, StringComparison.Ordinal)))
            {
                continue;
            }

            string text;
            try
            {
                text = FileEncoding.Decode(File.ReadAllBytes(full)).Text; // 편집기와 같이 UTF-8·UTF-16·CP949 를 가린다
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Note(WikiText.F(AutoRegisterText.ReadFailed, ex.Message));
                continue;
            }

            Add(full, full, Path.GetFileName(full), text);
        }

        Classify();
    }

    /// <summary>
    /// 편집기 탭들의 글 전체를 문장으로 나눠 더한다. 이미 더한 탭은 건너뛴다.
    /// 이 창의 접속(<see cref="ConnectionId"/>)과 다른 접속의 탭은 넣지 않고 요약에 그 수를 알린다: 운영 여부·값 가림·AI 허용을 이 창의 접속으로 정하기 때문이다.
    /// </summary>
    public void AddTabs(IEnumerable<WikiAutoRegisterTab> tabs)
    {
        ArgumentNullException.ThrowIfNull(tabs);
        var others = 0;
        foreach (var tab in tabs)
        {
            if (tab.ConnectionId != ConnectionId)
            {
                others++;
                continue;
            }

            var key = tab.Id.ToString("N");
            if (!Sources.Any(s => string.Equals(s.Key, key, StringComparison.Ordinal)))
            {
                Add(tab.Title, key, tab.Title, tab.Text);
            }
        }

        if (others > 0)
        {
            Note(WikiText.F(AutoRegisterText.OtherConnectionTabs, others));
        }

        Classify();
    }

    private void Add(string label, string key, string origin, string text)
    {
        var count = 0;
        foreach (var (sql, isQuery) in Statements(text))
        {
            Items.Add(new WikiAutoRegisterItem(origin, sql, isQuery, _production));
            count++;
        }

        Sources.Add(new WikiAutoRegisterSource(label, key, count));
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
    /// 건너뛸 것을 다시 가른다: 조회가 아니면 「쿼리 아님」(50건에 세지 않는다), 업무 <c>queries/**</c> 나 앞 문장에 같은 SQL(<see cref="QueryDocumentFormat.SqlKey"/>, 원래 글 또는 바인드로 바꾼 글)이 있으면 「이미 있음」,
    /// 처리할 것이 <see cref="MaxPerRun"/>건을 넘으면 「50건 넘음」. 이미 저장한 문장은 그대로 둔다.
    /// </summary>
    private void Classify()
    {
        var seen = ExistingKeys();
        var count = 0;
        foreach (var item in Items)
        {
            if (!item.IsQuery)
            {
                item.Skip = WikiText.L(AutoRegisterText.SkipNotQuery);
                continue;
            }

            var raw = QueryDocumentFormat.SqlKey(item.Sql);
            var bound = QueryDocumentFormat.SqlKey(item.BoundSql);
            if (!item.IsDone)
            {
                item.Skip = seen.Contains(raw) || seen.Contains(bound) ? WikiText.L(AutoRegisterText.SkipExisting)
                    : count >= MaxPerRun ? WikiText.F(AutoRegisterText.SkipOverCap, MaxPerRun)
                    : null;
                if (item.Skip is null)
                {
                    count++;
                }
            }

            seen.Add(raw);
            seen.Add(bound);
        }

        StartCommand.NotifyCanExecuteChanged();
    }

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

    /// <summary>
    /// 처리할 문장마다 채우기 → 「검토 대기」 저장(질문이 비면 「검토 필요: &lt;SQL 앞 40자&gt;」) → 진행 「n/m」. 다 끝나면(취소해도) 저장한 경로 전부로 넣기 한 번.
    /// 취소하면 그때 처리 중인 문장은 저장하지 않고 멈춘다. 이미 저장한 것은 남기고 넣는다(넣기는 취소하지 않는다).
    /// 시작할 때 한 번 위키 사용 확인을 받는다(<see cref="IWikiAutoRegisterWork.BeginAsync"/>): 받지 못하면 채우기·넣기 없이 저장만 하고 요약에 까닭을 남긴다.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        if (Work is not { } work || IsRunning || _blocked)
        {
            return; // 등록할 수 없는 접속이면 아무것도 저장하지 않는다
        }

        IsRunning = true;
        try
        {
            Classify();
            var pending = Items.Where(i => i.IsPending).ToList();
            var saved = new List<string>();
            var failed = 0;
            var done = 0;
            var cancelled = false;
            Progress = Format(0, pending.Count);
            Summary = "";
            string? begin = null;
            if (pending.Count > 0)
            {
                try
                {
                    begin = await work.BeginAsync(ct).ConfigureAwait(true); // 위키 사용 확인(받지 못하면 채우기·넣기 없이 저장만)
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    cancelled = true;
                }

                Summary = begin ?? "";
            }

            foreach (var item in cancelled ? new List<WikiAutoRegisterItem>() : pending)
            {
                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                SqlFillResult? fill;
                try
                {
                    fill = await work.FillAsync(item.Sql, Db, item.Tables, ct).ConfigureAwait(true);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                if (ct.IsCancellationRequested)
                {
                    cancelled = true;
                    break;
                }

                try
                {
                    // 저장은 짧다: 파일을 쓰고 기록을 마칠 때까지 취소하지 않는다(쓴 파일이 넣기에서 빠지지 않게).
                    var result = await work.SaveAsync(Build(item, fill), text => item.Status = text, CancellationToken.None).ConfigureAwait(true);
                    item.SavedPath = result.RelativePath;
                    item.Status = WikiText.L(AutoRegisterText.Saved);
                    saved.Add(result.RelativePath);
                }
                catch (Exception ex) when (ex is WikiRegisterException or IOException or UnauthorizedAccessException)
                {
                    item.Status = WikiText.F(RegisterText.SaveFailed, ex.Message);
                    failed++;
                }

                Progress = Format(++done, pending.Count);
            }

            var skipped = Items.Count(i => i.Skip is not null);
            var counts = WikiText.F(AutoRegisterText.Summary, saved.Count, skipped, failed);
            var head = cancelled ? WikiText.L(RegisterText.Cancelled) + " · " + counts : counts;
            if (saved.Count == 0)
            {
                Summary = begin is null ? head : head + "\n" + begin;
                return;
            }

            Summary = head + "\n" + WikiText.L(RegisterText.Ingesting);
            IsIngesting = true;
            var outcome = await work.IngestAsync(saved, CancellationToken.None).ConfigureAwait(true); // 창을 닫아도 저장한 것은 넣는다
            Summary = head + "\n" + outcome.State switch
            {
                WikiIngestState.Done when outcome.Message.Length > 0 => WikiText.L(RegisterText.IngestDone) + " · " + outcome.Message, // 값이 남아 뺀 파일 수 등
                WikiIngestState.Done => WikiText.L(RegisterText.IngestDone),
                WikiIngestState.Failed => WikiText.F(RegisterText.IngestFailed, outcome.Message),
                _ => outcome.Message,
            };
        }
        finally
        {
            IsIngesting = false;
            IsRunning = false;
            Classify(); // 「50건 넘음」 으로 남은 것을 다음 시작에서 처리하게 다시 가른다
        }
    }

    private static string Format(int done, int total) => done.ToString(CultureInfo.InvariantCulture) + "/" + total.ToString(CultureInfo.InvariantCulture);

    /// <summary>한 문장의 등록 문서. 채운 값이 없으면 자리 질문·설정의 첫 모듈.</summary>
    private QueryDocument Build(WikiAutoRegisterItem item, SqlFillResult? fill)
    {
        var question = string.IsNullOrWhiteSpace(fill?.Question)
            ? WikiText.F(AutoRegisterText.Placeholder, WikiAutoRegisterItem.OneLine(item.BoundSql, 40))
            : fill.Question.Trim();
        var modules = _config.Modules.Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.Trim()).ToList();
        var module = (fill?.Module is { } m ? modules.FirstOrDefault(x => string.Equals(x, m.Trim(), StringComparison.OrdinalIgnoreCase)) : null)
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
    }

    private bool CanStart() => !IsRunning && !_blocked && Work is not null && Items.Any(i => i.IsPending);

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

    private bool CanCancel() => IsRunning && !IsIngesting;

    /// <summary>멈춘다: 처리 중인 문장은 저장하지 않고, 이미 저장한 것은 넣는다.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel() => Stop();

    /// <summary>실행 중이면 멈춘다(창을 닫을 때도 부른다).</summary>
    public void Stop()
    {
        try
        {
            _run?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 이미 끝났다
        }
    }

    private bool CanAddFiles() => !IsRunning && PickFiles is not null;

    [RelayCommand(CanExecute = nameof(CanAddFiles))]
    private async Task AddFilesAsync(CancellationToken ct)
    {
        if (PickFiles is { } pick)
        {
            AddFiles(await pick(ct).ConfigureAwait(true));
        }
    }

    private bool CanAddTabs() => !IsRunning && ReadTabs is not null;

    [RelayCommand(CanExecute = nameof(CanAddTabs))]
    private void AddTabs()
    {
        if (ReadTabs is { } read)
        {
            AddTabs(read());
        }
    }
}
