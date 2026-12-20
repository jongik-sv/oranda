using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.ObjectDetail;

/// <summary>
/// <c>oranda.panel.objectDetail</c> — 객체 상세 탭(열·제약·인덱스·파티션·권한·의존·통계·크기)과 DDL 보기(TSK-07-03),
/// 표·뷰의 「데이터」 탭(<see cref="ObjectDataViewModel"/>).
/// 상세는 <see cref="IMetadataProvider"/> 만 쓴다. 서비스는 처음 쓸 때 꺼낸다(시작 경로에서 Oracle 어셈블리를 올리지 않기 위해).
/// </summary>
[OrandaToolPanel("oranda.panel.objectDetail", ToolPanelKind.Document, DockLocation.Document, AllowMultiple = true)]
public sealed partial class ObjectDetailViewModel : ToolPanelViewModelBase
{
    private readonly IServiceProvider? _services;
    private readonly Dictionary<(DetailKeyKind Kind, string Name), (ObjectDetailSection Table, string Status)> _keyCache = [];
    private IMetadataProvider? _meta;
    private ITableKeyDetailProvider? _keys;
    private bool _keysResolved;
    private CancellationTokenSource? _keyCts;
    private int _keySerial;
    private ISession? _session;
    private ObjectDataViewModel? _data;
    private int _generation;
    private bool _opening;
    private CancellationTokenSource? _detailCts;
    private readonly Dictionary<DetailPart, Task> _partLoads = [];
    private bool _ddlLoaded;

    public ObjectDetailViewModel()
    {
    }

    public ObjectDetailViewModel(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>시험용: 제공자를 직접 넣는다.</summary>
    internal ObjectDetailViewModel(IMetadataProvider meta) => _meta = meta;

    /// <summary>시험용: 제공자 둘을 직접 넣는다(<paramref name="keys"/> 가 null 이면 인덱스·제약 열 표가 없다).</summary>
    internal ObjectDetailViewModel(IMetadataProvider meta, ITableKeyDetailProvider? keys)
    {
        KeyReadDelay = TimeSpan.Zero;
        _meta = meta;
        _keys = keys;
        _keysResolved = true;
    }

    public DbObjectRef? Target { get; private set; }

    /// <summary>이 문서가 읽는 세션(같은 객체를 다시 열 때 접속이 같은지 본다). 열기 전에는 null.</summary>
    public ISession? Session => _session;

    public ObservableCollection<ObjectDetailSection> Sections { get; } = [];

    /// <summary>
    /// 「데이터」 탭(표·뷰·머티리얼라이즈드 뷰, 구역 목록의 「열」 바로 뒤). 상세를 열 때는 읽지 않고 그 탭을 처음 고를 때 읽는다.
    /// 실행 쪽은 <see cref="ObjectDetailCommands.DataRunner"/>(상세 문서의 세션), 편집은 서비스의 <see cref="IRowEditor"/>.
    /// </summary>
    public ObjectDataViewModel Data => _data ??= new ObjectDataViewModel(
        s => DataRunner is { } run ? run(s) : ObjectDetailCommands.DataRunner?.Invoke(s),
        () => RowEditor ?? _services?.GetService(typeof(IRowEditor)) as IRowEditor,
        ResolveMeta);

    /// <summary>시험용: 「데이터」 탭의 실행 쪽을 바꾼다(기본 = <see cref="ObjectDetailCommands.DataRunner"/>).</summary>
    internal Func<ISession, ObjectDataRunner?>? DataRunner { get; set; }

    /// <summary>시험용: 「데이터」 탭의 행 편집기를 바꾼다(기본 = 서비스의 <see cref="IRowEditor"/>).</summary>
    internal IRowEditor? RowEditor { get; set; }

    /// <summary>열 순서 바꾸기 대화상자 등 이 문서에서 다른 화면을 여는 쪽이 서비스를 꺼내는 곳.</summary>
    internal IServiceProvider? Services => _services;

    /// <summary>true 면 「열」 탭이 선택돼 있고 대상이 표다(「열 순서 바꾸기…」 단추가 보인다).</summary>
    [ObservableProperty]
    private bool _canReorderColumns;

    [ObservableProperty]
    private string _title = "객체 상세";

    [ObservableProperty]
    private ObjectDetailSection? _selectedSection;

    /// <summary>true 면 「데이터」 탭이 선택돼 있다(오른쪽에 표 대신 데이터 그리드).</summary>
    [ObservableProperty]
    private bool _isDataSelected;

    /// <summary>이 객체를 만든 소스 객체(JAVA CLASS → 같은 스키마의 JAVA SOURCE). 있으면 「소스 열기」 단추가 보인다(TSK-14-22).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    private DbObjectRef? _sourceTarget;

    public bool HasSource => SourceTarget is not null;

    /// <summary>시험용: 「소스 열기」가 문서를 여는 방법(기본 = 스키마 브라우저와 같은 <see cref="SchemaBrowser.SchemaObjectOpener"/>).</summary>
    internal Func<DbObjectRef, ISession, Task>? SourceOpener { get; set; }

    /// <summary>「소스 열기」: <see cref="SourceTarget"/> 을 고정 문서로 연다(JAVA SOURCE 는 DDL 탭에 소스 글). 연 것이 있으면 true.</summary>
    public async Task<bool> OpenSourceAsync(CancellationToken ct = default)
    {
        if (SourceTarget is not { } source || _session is not { } session)
        {
            return false;
        }

        if (SourceOpener is { } open)
        {
            await open(source, session);
            return true;
        }

        return await new SchemaBrowser.SchemaObjectOpener(_services).OpenAsync(source, session, preview: false, focus: true, ct) is not null;
    }

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    partial void OnSelectedSectionChanged(ObjectDetailSection? value)
    {
        UpdateCanReorderColumns();
        IsDataSelected = value is { IsData: true };
        RaiseTableEditProperties();
        ResetKeyColumns(value);
        if (IsDataSelected)
        {
            _ = Data.EnsureLoadedAsync(); // 처음 고를 때만 읽는다(실패는 데이터 탭 안내에)
        }
        else if (!_opening && value is { IsLoaded: false })
        {
            SectionLoad = EnsureSectionLoadedAsync(value, _generation); // 처음 고를 때만 읽는다(DL-1)
        }
    }

    /// <summary>시험용: 마지막으로 시작한 탭 읽기(고른 탭이 이미 읽혔으면 바뀌지 않는다).</summary>
    internal Task? SectionLoad { get; private set; }

    /// <summary>
    /// 객체를 열어 탭 머리를 곧바로 보이고, 선택된 탭(기본 「열」, DDL 로 열면 DDL)만 먼저 읽는다(DL-1). 다른 탭·DDL 은 고를 때 한 번 읽는다.
    /// 어느 한쪽이 실패해도 다른 쪽은 보여 준다. 다시 열면(새로 고침 포함) 읽은 탭을 잊고 앞의 읽기는 취소한다.
    /// </summary>
    public async Task OpenAsync(ISession session, DbObjectRef target, bool showDdl, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(target);

        WatchFeatureGate();
        EndTableEdit(); // 다시 열면 편집은 꺼진다(묻는 일은 부르는 쪽: 새로 고침·실행 성공 뒤, 설계 7.1)
        IsNewTableMode = false; // 있는 객체를 열면 새 테이블 탭이 아니다(설계 7.5)
        var gen = Interlocked.Increment(ref _generation);
        _detailCts?.Cancel(); // 앞 객체의 탭·DDL 읽기를 멈춘다(버리지 않는다: 읽는 쪽이 아직 토큰을 볼 수 있다)
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _detailCts = cts;
        _partLoads.Clear();
        _ddlLoaded = false;
        _session = session;
        Target = target;
        Title = $"{target.Owner}.{target.Name}";
        _opening = true;
        try
        {
            // JAVA SOURCE 는 소스 글이 본문이라 DDL 탭(소스 글)을 먼저 보인다.
            IsDdlSelected = showDdl || target.ObjectType == "JAVA SOURCE";
            SourceTarget = null;
            Sections.Clear();
            SelectedSection = null;
            DdlText = string.Empty;
            DdlError = null;
            Data.Reset(session, target);
            _keyCache.Clear();
            ResetKeyColumns(null);

            var meta = ResolveMeta();
            if (meta is null)
            {
                StatusText = "메타데이터 제공자가 없다";
                return;
            }

            IsBusy = true;
            string? error = null;
            await UpdateJavaStateAsync(meta, session, cts.Token); // Java 소스·클래스면 「다시 컴파일」을 쓸 수 있나(TSK-14-23)
            try
            {
                var outline = await meta.GetDetailOutlineAsync(session, target, cts.Token);
                if (gen != _generation)
                {
                    return;
                }

                foreach (var tab in outline.Tabs)
                {
                    Sections.Add(tab.Section is { } loaded ? new ObjectDetailSection(loaded) : ObjectDetailSection.CreatePending(tab.Title, tab.Part));
                }

                SourceTarget = outline.SourceObject;

                // 「데이터」 탭은 「열」 바로 뒤(SQL Developer 테이블 편집기의 Columns → Data 순서). 고르기 전에는 읽지 않는다.
                if (ObjectDataViewModel.Supports(target))
                {
                    var columns = Sections.FirstOrDefault(s => s.Title == "열");
                    Sections.Insert(columns is null ? Sections.Count : Sections.IndexOf(columns) + 1, ObjectDetailSection.CreateData());
                }

                SelectedSection = Sections.FirstOrDefault(s => s.Title == "열") ?? Sections.FirstOrDefault(s => !s.IsData);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                error = "상세를 읽지 못했다: " + ex.Message;
            }

            _opening = false;
            if (IsDdlSelected)
            {
                await LoadDdlCoreAsync(meta, gen, cts.Token);
            }
            else if (SelectedSection is { IsLoaded: false } first)
            {
                SectionLoad = EnsureSectionLoadedAsync(first, gen);
                await SectionLoad;
            }

            if (gen == _generation)
            {
                StatusText = error ?? (IsDdlSelected ? DdlError : null) ?? $"{target.ObjectType} {Title}";
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (gen == _generation)
            {
                _opening = false;
                IsBusy = false;
            }
        }
    }

    /// <summary>
    /// 탭 하나를 읽어 채운다(DL-1). 같은 구역 종류(<see cref="ObjectDetailSection.Part"/>)의 탭은 한 번에 채우고, 읽는 동안 그 탭들에 「읽는 중」을 보인다.
    /// 다른 객체를 열면 결과를 버린다. 실패하면 이유를 보이고 다시 고를 때 다시 읽는다.
    /// </summary>
    private Task EnsureSectionLoadedAsync(ObjectDetailSection section, int gen)
    {
        if (section.IsLoaded || _session is not { } session || Target is not { } target || ResolveMeta() is not { } meta || _detailCts is not { } cts)
        {
            return Task.CompletedTask;
        }

        if (_partLoads.TryGetValue(section.Part, out var running))
        {
            return running;
        }

        var task = LoadPartAsync(meta, session, target, section.Part, gen, cts.Token);
        if (!task.IsCompleted)
        {
            _partLoads[section.Part] = task; // 읽는 동안 같은 구역을 또 고르면 같은 읽기를 기다린다(끝난 것은 탭의 IsLoaded 로 안다)
        }

        return task;
    }

    private async Task LoadPartAsync(IMetadataProvider meta, ISession session, DbObjectRef target, DetailPart part, int gen, CancellationToken ct)
    {
        var tabs = Sections.Where(s => s.Part == part && !s.IsLoaded && !s.IsData).ToList();
        foreach (var tab in tabs)
        {
            tab.ShowNotice(LiteralTranslator.IsEnglish ? "Reading…" : "읽는 중…");
        }

        try
        {
            var sections = await meta.GetDetailPartAsync(session, target, part, ct);
            if (gen != _generation)
            {
                return;
            }

            foreach (var tab in tabs)
            {
                tab.Load(sections.FirstOrDefault(x => string.Equals(x.Title, tab.Title, StringComparison.Ordinal)));
            }
        }
        catch (OperationCanceledException)
        {
            if (gen == _generation)
            {
                _partLoads.Remove(part);
                foreach (var tab in tabs)
                {
                    tab.ShowNotice(string.Empty);
                }
            }
        }
        catch (Exception ex)
        {
            if (gen == _generation)
            {
                _partLoads.Remove(part); // 다시 고르면 다시 읽는다
                foreach (var tab in tabs)
                {
                    tab.ShowNotice((LiteralTranslator.IsEnglish ? "Could not read: " : "읽지 못했다: ") + ex.Message);
                }
            }
        }
    }

    /// <summary>통계를 보이는 구역(통계 수집이 바꾸는 값: 행 수·마지막 분석·파티션 행 수·크기).</summary>
    internal static readonly DetailPart[] StatsParts = [DetailPart.Stats, DetailPart.Partitions, DetailPart.Size];

    /// <summary>
    /// 이 객체의 통계가 바뀌었다(통계 수집 뒤): 통계·파티션·크기 탭을 낡은 것으로 두고, 그중 지금 보는 탭이면 바로 다시 읽는다.
    /// 다른 탭은 고를 때 읽는다. 열·편집 상태·데이터 탭은 건드리지 않는다. 새 테이블 탭이면 할 일이 없다.
    /// </summary>
    public Task ReloadStatsAsync()
    {
        if (IsNewTableMode || _session is null || Target is null)
        {
            return Task.CompletedTask;
        }

        foreach (var part in StatsParts)
        {
            _partLoads.Remove(part);
        }

        foreach (var section in Sections.Where(s => StatsParts.Contains(s.Part)))
        {
            section.Forget();
        }

        if (!IsDdlSelected && SelectedSection is { IsLoaded: false } selected && StatsParts.Contains(selected.Part))
        {
            SectionLoad = EnsureSectionLoadedAsync(selected, _generation);
            return SectionLoad;
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// 「열 순서 바꾸기…」 단추: 테이블의 「열」 구역이고 기능 <see cref="Oranda.Core.Features.FeatureIds.ColumnReorder"/> 가 켜졌을 때(스키마 브라우저 메뉴와 같게).
    /// 게이트가 없으면 켬(지금 동작).
    /// </summary>
    private void UpdateCanReorderColumns()
        => CanReorderColumns = SelectedSection is { Title: "열" } && Target is { ObjectType: "TABLE" }
            && (_services?.GetService(typeof(Oranda.Core.Features.IFeatureGate)) is not Oranda.Core.Features.IFeatureGate gate
                || gate.IsEnabled(Oranda.Core.Features.FeatureIds.ColumnReorder));

    private IMetadataProvider? ResolveMeta()
        => _meta ??= (IMetadataProvider?)_services?.GetService(typeof(IMetadataProvider));
}
