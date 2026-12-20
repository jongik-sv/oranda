using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.ObjectDetail;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.SchemaBrowser;
using Oranda.App.Shell;
using Oranda.Core.Execution;
using Oranda.Core.Metadata;
using Oranda.Core.Schema;
using Oranda.Core.Sessions;
using Oranda.Language.Errors;
using Oranda.Core.Shell;
using Oranda.Core.Grid;

namespace Oranda.App.Features.DbTools;

/// <summary>
/// <c>oranda.panel.objectSearch</c> — 객체 검색(이름·유형·크기·생성일·변경일, 참조 관계), 소스 본문 검색(줄 번호까지), 열 이름 검색과
/// INVALID 일괄 컴파일·휴지통 Purge/Flashback(TSK-07-04).
/// 읽기는 <see cref="ISchemaAdminProvider"/>, 상태를 바꾸는 문장(컴파일·Purge·Flashback)은 반드시 <see cref="IExecutionService"/> 로 보낸다
/// (정책 관문·위험 명령 확인·읽기 전용 접속 차단은 그쪽 몫). 서비스는 처음 쓸 때 꺼낸다.
/// </summary>
[OrandaToolPanel("oranda.panel.objectSearch", ToolPanelKind.Document, DockLocation.Document)]
public sealed partial class ObjectSearchViewModel : ToolPanelViewModelBase
{
    /// <summary>한 번에 컴파일을 되풀이하는 최대 횟수(의존 순서 때문에 한 번에 안 되는 객체가 있다).</summary>
    internal const int MaxCompilePasses = 3;

    public static IReadOnlyList<string> SearchableTypes { get; } =
    [
        "TABLE", "VIEW", "MATERIALIZED VIEW", "INDEX", "SEQUENCE", "SYNONYM", "PROCEDURE", "FUNCTION", "PACKAGE", "PACKAGE BODY",
        "TYPE", "TYPE BODY", "TRIGGER", "DATABASE LINK",
        // Java 객체는 유형으로 고를 때만 찾는다(빈 유형 검색에는 들지 않는다 — SYS 쪽 Java 클래스는 수만 개, TSK-14-22).
        "JAVA SOURCE", "JAVA CLASS", "JAVA RESOURCE",
    ];

    /// <summary>소스·열 검색 한 번에 보이는 최대 줄 수. 더 있으면 상태 줄에 알린다.</summary>
    public const int MaxHits = 1000;

    /// <summary>소스 검색 유형(PL/SQL 편집기로 열 수 있는 것).</summary>
    public static IReadOnlyList<string> SourceTypes { get; } =
    [
        "PACKAGE", "PACKAGE BODY", "PROCEDURE", "FUNCTION", "TRIGGER", "TYPE", "TYPE BODY",
    ];

    private readonly IServiceProvider? _services;
    private ISchemaAdminProvider? _admin;
    private IExecutionService? _exec;
    private readonly ISchemaStatements? _statements;
    private int _generation;
    private CancellationTokenSource? _searchCts;
    private int _sourceGeneration;
    private int _columnGeneration;

    public ObjectSearchViewModel()
    {
    }

    public ObjectSearchViewModel(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>시험용: 서비스를 직접 넣는다.</summary>
    internal ObjectSearchViewModel(ISchemaAdminProvider admin, IExecutionService exec, ISchemaStatements? statements = null)
    {
        _admin = admin;
        _exec = exec;
        _statements = statements;
    }

    /// <summary>시험용: INVALID Java 객체(JAVA SOURCE·JAVA CLASS)를 묻는 메타데이터 제공자(기본 = 서비스의 <see cref="IMetadataProvider"/>).</summary>
    internal IMetadataProvider? Metadata { get; set; }

    public ISession? Session { get; set; }

    /// <summary>검색 결과. 새 결과는 목록째 바꿔 끼운다(한 줄씩 넣으면 줄마다 목록이 다시 그려져 느린 PC 에서 화면이 출렁인다).</summary>
    public ObservableCollection<ObjectSearchItem> Results { get; private set; } = [];

    public ObservableCollection<CompileResultItem> CompileResults { get; } = [];

    public ObservableCollection<RecycleBinRow> RecycleBin { get; } = [];

    public ObservableCollection<SourceSearchItem> SourceHits { get; } = [];

    public ObservableCollection<ColumnSearchItem> ColumnHits { get; } = [];

    /// <summary>시험용: 소스 줄 열기(세션, 객체, 서버 줄 번호). 기본 = <c>oranda.plsql.openSource</c> 처리기.</summary>
    internal Func<ISession, DbObjectRef, int, CancellationToken, Task>? OpenSourceAt { get; set; }

    /// <summary>시험용: 객체 상세 열기. 기본 = <c>oranda.schema.openDetail</c> 처리기.</summary>
    internal Func<ISession, DbObjectRef, CancellationToken, Task>? OpenDetail { get; set; }

    [ObservableProperty]
    private string _owner = string.Empty;

    /// <summary>이름 조건(<c>*</c>·<c>%</c> 와일드카드, 없으면 「포함」).</summary>
    [ObservableProperty]
    private string _nameText = string.Empty;

    /// <summary>찾을 객체 유형(체크 드롭다운, TSK-14-25). 전부 또는 아무것도 안 고르면 모든 유형(Java 는 빠진다).</summary>
    public Oranda.App.Shell.Controls.TypeChoiceSet Types { get; } = new(SearchableTypes);

    [ObservableProperty]
    private bool _invalidOnly;

    [ObservableProperty]
    private DateTime? _createdAfter;

    [ObservableProperty]
    private DateTime? _modifiedAfter;

    [ObservableProperty]
    private decimal? _minSizeKb;

    [ObservableProperty]
    private decimal? _maxSizeKb;

    [ObservableProperty]
    private ObjectSearchItem? _selectedResult;

    [ObservableProperty]
    private string _referencesText = string.Empty;

    [ObservableProperty]
    private RecycleBinRow? _selectedRecycle;

    /// <summary>휴지통 항목을 되살릴 때 새 이름(비우면 원래 이름).</summary>
    [ObservableProperty]
    private string _flashbackName = string.Empty;

    /// <summary>소스에서 찾을 글자(정규식 모드면 Oracle 정규식).</summary>
    [ObservableProperty]
    private string _sourceText = string.Empty;

    [ObservableProperty]
    private bool _sourceMatchCase;

    [ObservableProperty]
    private bool _sourceWholeWord;

    [ObservableProperty]
    private bool _sourceRegex;

    /// <summary>빈 문자열 = 소스 유형 모두.</summary>
    [ObservableProperty]
    private string? _sourceTypeFilter;

    [ObservableProperty]
    private SourceSearchItem? _selectedSourceHit;

    /// <summary>열 이름 조건(<c>*</c>·<c>%</c> 와일드카드, 없으면 「포함」, 대소문자 무시).</summary>
    [ObservableProperty]
    private string _columnNameText = string.Empty;

    [ObservableProperty]
    private ColumnSearchItem? _selectedColumnHit;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    public bool CanChange => Session is { Profile.ReadOnly: false };

    partial void OnSelectedResultChanged(ObjectSearchItem? value)
    {
        ReferencesText = string.Empty;
        if (value is not null && Session is not null)
        {
            _ = LoadReferencesAsync(value);
        }
    }

    /// <summary>접속을 정하고 스키마 기본값을 채운다.</summary>
    public void Attach(ISession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Session = session;
        if (string.IsNullOrWhiteSpace(Owner))
        {
            Owner = DbToolsSupport.DefaultOwner(session) ?? string.Empty;
        }

        OnPropertyChanged(nameof(CanChange));
    }

    public ObjectSearchQuery BuildQuery() => new()
    {
        Owner = string.IsNullOrWhiteSpace(Owner) ? null : Owner.Trim().ToUpperInvariant(),
        ObjectTypes = Types.SelectedTypes,
        NamePattern = SchemaFilter.ToLikePattern(NameText),
        InvalidOnly = InvalidOnly,
        CreatedAfter = CreatedAfter?.Date,
        ModifiedAfter = ModifiedAfter?.Date,
        MinSizeBytes = MinSizeKb is { } min ? (long)(min * 1024) : null,
        MaxSizeBytes = MaxSizeKb is { } max ? (long)(max * 1024) : null,
    };

    public async Task SearchAsync(CancellationToken ct = default)
    {
        if (Session is not { } session || ResolveAdmin() is not { } admin)
        {
            StatusText = Session is null ? "접속이 없다" : "검색 제공자가 없다";
            return;
        }

        var gen = Interlocked.Increment(ref _generation);
        // 앞 검색이 아직 서버에서 도는 중이면 취소하고 이 검색만 남긴다(느린 서버에서 검색이 겹쳐 쌓이지 않게).
        _searchCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _searchCts = cts;
        IsBusy = true;
        try
        {
            var rows = await admin.SearchObjectsAsync(session, BuildQuery(), cts.Token);
            if (gen != _generation)
            {
                return;
            }

            Results = [.. rows.Select(r => new ObjectSearchItem(r))];
            OnPropertyChanged(nameof(Results));

            StatusText = rows.Count == 0 ? "조건에 맞는 객체가 없다" : $"{rows.Count}개 찾음";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText = "검색하지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
        finally
        {
            if (ReferenceEquals(_searchCts, cts))
            {
                _searchCts = null;
                cts.Dispose(); // 뒤 검색에 밀려난 것은 건드리지 않는다(뒤 검색이 취소를 부를 수 있다)
            }

            if (gen == _generation)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>선택한 객체의 참조 관계(쓰는 것·쓰이는 곳)를 읽는다.</summary>
    public async Task LoadReferencesAsync(ObjectSearchItem item, CancellationToken ct = default)
    {
        if (Session is not { } session || ResolveAdmin() is not { } admin)
        {
            return;
        }

        try
        {
            var refs = await admin.GetReferencesAsync(session, item.Ref, ct);
            if (!ReferenceEquals(SelectedResult, item))
            {
                return;
            }

            var sb = new StringBuilder();
            foreach (var (title, used) in new[] { ("이 객체가 쓰는 것", false), ("이 객체를 쓰는 것", true) })
            {
                sb.AppendLine(title);
                var list = refs.Where(r => r.IsUsedBy == used).ToList();
                if (list.Count == 0)
                {
                    sb.AppendLine("  (없음)");
                }

                foreach (var r in list)
                {
                    sb.Append("  ").Append(r.Ref.ObjectType).Append(' ').Append(r.Ref.Owner).Append('.').AppendLine(r.Ref.Name);
                }
            }

            ReferencesText = sb.ToString().TrimEnd();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReferencesText = "참조 관계를 읽지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
    }

    public SourceSearchQuery BuildSourceQuery() => new()
    {
        Owner = NormalizeOwner(),
        ObjectTypes = string.IsNullOrWhiteSpace(SourceTypeFilter) ? [] : [SourceTypeFilter.Trim()],
        Text = SourceText,
        MatchCase = SourceMatchCase,
        WholeWord = SourceWholeWord,
        UseRegex = SourceRegex,
        Limit = MaxHits,
    };

    /// <summary>PL/SQL 소스 본문을 줄 단위로 찾는다. 정규식이 틀리면 서버가 알려 준 까닭을 상태 줄에 보인다.</summary>
    public async Task SearchSourceAsync(CancellationToken ct = default)
    {
        if (Session is not { } session || ResolveAdmin() is not { } admin)
        {
            StatusText = Session is null ? "접속이 없다" : "검색 제공자가 없다";
            return;
        }

        if (string.IsNullOrWhiteSpace(SourceText))
        {
            StatusText = "찾을 글자를 넣으세요";
            return;
        }

        var gen = Interlocked.Increment(ref _sourceGeneration);
        IsBusy = true;
        try
        {
            var hits = await admin.SearchSourceAsync(session, BuildSourceQuery(), ct);
            if (gen != _sourceGeneration)
            {
                return;
            }

            SourceHits.Clear();
            foreach (var h in hits.Rows)
            {
                SourceHits.Add(new SourceSearchItem(h));
            }

            var objects = hits.Rows.Select(h => h.Ref).Distinct().Count();
            StatusText = hits.Rows.Count == 0
                ? "맞는 소스 줄이 없다"
                : hits.Capped
                    ? $"처음 {MaxHits}줄만 보인다({objects}개 객체) — 더 있다. 스키마·유형·검색어로 좁히세요"
                    : $"{hits.Rows.Count}줄 찾음({objects}개 객체)";
        }
        catch (OperationCanceledException)
        {
        }
        catch (SearchPatternException ex)
        {
            if (gen == _sourceGeneration)
            {
                SourceHits.Clear();
                StatusText = ex.Message;
            }
        }
        catch (Exception ex)
        {
            StatusText = "소스를 검색하지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
        finally
        {
            if (gen == _sourceGeneration)
            {
                IsBusy = false;
            }
        }
    }

    public ColumnSearchQuery BuildColumnQuery() => new()
    {
        Owner = NormalizeOwner(),
        NamePattern = SchemaFilter.ToLikePattern(ColumnNameText),
        Limit = MaxHits,
    };

    /// <summary>테이블·뷰의 열을 이름으로 찾는다(대소문자 무시).</summary>
    public async Task SearchColumnsAsync(CancellationToken ct = default)
    {
        if (Session is not { } session || ResolveAdmin() is not { } admin)
        {
            StatusText = Session is null ? "접속이 없다" : "검색 제공자가 없다";
            return;
        }

        if (string.IsNullOrWhiteSpace(ColumnNameText))
        {
            StatusText = "찾을 열 이름을 넣으세요";
            return;
        }

        var gen = Interlocked.Increment(ref _columnGeneration);
        IsBusy = true;
        try
        {
            var hits = await admin.SearchColumnsAsync(session, BuildColumnQuery(), ct);
            if (gen != _columnGeneration)
            {
                return;
            }

            ColumnHits.Clear();
            foreach (var h in hits.Rows)
            {
                ColumnHits.Add(new ColumnSearchItem(h));
            }

            var tables = hits.Rows.Select(h => h.Table).Distinct().Count();
            StatusText = hits.Rows.Count == 0
                ? "맞는 열이 없다"
                : hits.Capped
                    ? $"처음 {MaxHits}개 열만 보인다({tables}개 테이블·뷰) — 더 있다. 스키마·이름으로 좁히세요"
                    : $"{hits.Rows.Count}개 열 찾음({tables}개 테이블·뷰)";
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText = "열을 검색하지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
        finally
        {
            if (gen == _columnGeneration)
            {
                IsBusy = false;
            }
        }
    }

    /// <summary>소스 검색 결과 줄을 PL/SQL 편집기에서 그 줄로 연다. 항목을 안 주면 선택 항목.</summary>
    public async Task OpenSourceHitAsync(SourceSearchItem? item = null, CancellationToken ct = default)
    {
        item ??= SelectedSourceHit;
        if (item is null || Session is not { } session)
        {
            return;
        }

        try
        {
            await (OpenSourceAt ?? OpenSourceWithCommand)(session, item.Ref, item.Line, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText = "소스를 열지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
    }

    /// <summary>열 검색 결과 줄의 테이블·뷰 객체 상세를 연다. 항목을 안 주면 선택 항목.</summary>
    public async Task OpenColumnHitAsync(ColumnSearchItem? item = null, CancellationToken ct = default)
    {
        item ??= SelectedColumnHit;
        if (item is null || Session is not { } session)
        {
            return;
        }

        try
        {
            await (OpenDetail ?? OpenDetailWithCommand)(session, item.Table, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusText = "객체 상세를 열지 못했다: " + ex.Message.ReplaceLineEndings(" ");
        }
    }

    // 스키마 브라우저 선택과 상관없이 연다(두 명령의 사용 조건은 스키마 브라우저 노드 선택이라 명령 등록부를 거치지 않는다). 세션은 이 검색의 세션.
    // PL/SQL 편집기 기능이 꺼져 있으면 처리기가 읽기 전용 SQL 탭으로 열고(D-007) 안내는 이 창 상태 줄에 쓴다.
    private Task OpenSourceWithCommand(ISession session, DbObjectRef target, int line, CancellationToken ct)
        => _services is null
            ? Task.CompletedTask
            : new PlsqlEditorCommandHandler(_services) { SessionProvider = () => session, Notify = message => StatusText = message }
                .ExecuteAsync(new CommandContext("oranda.plsql.openSource", AnyKeys.Instance, new PlsqlSourceLocation(target, line)), ct);

    private Task OpenDetailWithCommand(ISession session, DbObjectRef target, CancellationToken ct)
        => _services is null
            ? Task.CompletedTask
            : new ObjectDetailCommandHandler(_services) { SessionProvider = () => session }
                .ExecuteAsync(new CommandContext("oranda.schema.openDetail", AnyKeys.Instance, target), ct);

    private string? NormalizeOwner() => string.IsNullOrWhiteSpace(Owner) ? null : Owner.Trim().ToUpperInvariant();

    /// <summary>세션의 DBMS 용 객체 관리 문장 만들기. 선택기가 없거나 그 DBMS 용 구현이 없으면 null(기능을 쓸 수 없다).</summary>
    private ISchemaStatements? ResolveStatements()
        => _statements ?? DbmsServices.For<ISchemaStatements>(_services, Session);

    private string NoStatementsText => Session is { } s ? $"이 DBMS({s.Profile.Dbms}) 용 객체 관리 구현이 없다" : "접속이 없다";

    private ISchemaAdminProvider? ResolveAdmin()
        => _admin ??= (ISchemaAdminProvider?)_services?.GetService(typeof(ISchemaAdminProvider));

    private IExecutionService? ResolveExec()
        => _exec ??= (IExecutionService?)_services?.GetService(typeof(IExecutionService));

    /// <summary>모든 문맥 키 식을 참으로 보는 키(명령 처리기를 직접 부를 때).</summary>
    private sealed class AnyKeys : IContextKeys
    {
        public static readonly AnyKeys Instance = new();

        public bool Evaluate(string? expression) => true;
    }
}
