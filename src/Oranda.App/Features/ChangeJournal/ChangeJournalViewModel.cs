using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.HistoryScripts;
using Oranda.App.Features.Rollback;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.Core.Events;
using Oranda.Core.Journal;
using Oranda.Core.Metadata;
using Oranda.Core.Rollback;
using Oranda.Core.Shell;

namespace Oranda.App.Features.ChangeJournal;

/// <summary>
/// <c>oranda.panel.changeJournal</c> — 변경 일지(TSK-13-07): DDL 실행 직전·PL/SQL 컴파일 직전에 보관한 서버 DDL 의 목록·검색·차이 보기.
/// 되돌리기는 이전 DDL 을 새 SQL 편집기 탭에 여는 데까지이며 자동 실행하지 않는다. 저장소는 <see cref="IChangeJournalStore"/> 만 쓰고
/// 서비스는 처음 쓸 때 꺼낸다(D-006).
/// </summary>
[OrandaToolPanel("oranda.panel.changeJournal", ToolPanelKind.Tool, DockLocation.Bottom, Order = 45)]
public sealed partial class ChangeJournalViewModel : ToolPanelViewModelBase, IDisposable
{
    /// <summary>한 번에 읽는 개수.</summary>
    public const int PageSize = 300;

    private static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);
    private static ChangeJournalViewModel? s_active;

    private readonly IServiceProvider? _services;
    private readonly List<IDisposable> _subscriptions = [];
    private IChangeJournalStore? _store;
    private IRollbackStore? _rollbackStore;
    private bool _rollbackStoreResolved;
    private readonly HashSet<long> _expanded = [];
    private readonly List<IJournalRow> _merged = [];
    private CancellationTokenSource? _debounce;
    private int _generation;
    private int _selectionGeneration;

    // 마지막으로 읽은 묶음 문서(같은 묶음 안에서 줄만 바꿔 고를 때 다시 복호화하지 않게). 다시 읽기(Reload) 때 비운다.
    private (long Id, RollbackScriptDocument? Document, string? Error)? _lastDocument;

    /// <summary>오른쪽 아래 원복 스크립트 미리 보기의 최대 줄 수(넘으면 「원복 스크립트 열기」 안내 한 줄).</summary>
    internal const int MaxPreviewLines = 500;

    /// <summary>본문 칸 문장 한 줄의 최대 글자 수(넘으면 「…(N자)」).</summary>
    internal const int MaxStatementChars = 2000;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _currentConnectionOnly;

    [ObservableProperty]
    private bool _onlySucceeded;

    [ObservableProperty]
    private DbObjectRef? _objectFilter;

    [ObservableProperty]
    private string _statusMessage = string.Empty;

    [ObservableProperty]
    private string _detailTitle = string.Empty;

    [ObservableProperty]
    private string _detailText = string.Empty;

    [ObservableProperty]
    private string _diffTitle = string.Empty;

    /// <summary>「원인」 거르기(전체·DDL 실행·컴파일·DML, 되돌리기 지점 설계 11.1).</summary>
    [ObservableProperty]
    private JournalCauseChoice _selectedCause = JournalCauseChoice.Of(JournalCauseFilter.All);

    /// <summary>고른 커밋 묶음(묶음 줄이나 그 안 문장 줄을 골랐을 때). 「원복 스크립트 열기」·「이 실행 전과 비교…」 의 대상.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanOpenScript), nameof(CanCompare))]
    private RollbackGroupItem? _selectedGroup;

    /// <summary>고른 묶음 안 문장(문장 줄을 골랐을 때).</summary>
    [ObservableProperty]
    private RollbackStatementItem? _selectedStatement;

    /// <summary>시험·디자이너용: 서비스 없이 만든다(빈 목록).</summary>
    public ChangeJournalViewModel()
    {
    }

    /// <summary>셸(DI)이 쓰는 생성자. 새 행이 저장되면(<see cref="ChangeJournalSaved"/>) 목록을 잠시 뒤 다시 읽는다.</summary>
    public ChangeJournalViewModel(IServiceProvider services)
        : this()
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        s_active = this;
        _objectFilter = TakePendingObject();
        if (services.GetService(typeof(IEventBus)) is IEventBus bus)
        {
            _subscriptions.Add(bus.Subscribe<ChangeJournalSaved>(this, _ => PostToUi(ScheduleReload)));
            _subscriptions.Add(bus.Subscribe<RollbackGroupSaved>(this, _ => PostToUi(ScheduleReload)));
        }

        RetentionDaysProvider = () => (services.GetService(typeof(Oranda.App.Shell.Settings.SettingsService)) as Oranda.App.Shell.Settings.SettingsService)?.Current.Rollback.Normalized().RetentionDays
            ?? RollbackSettings.DefaultRetentionDays;
        CommandRunner = (id, arg) => services.GetService(typeof(ICommandRegistry)) is ICommandRegistry registry && services.GetService(typeof(ContextKeyService)) is ContextKeyService keys
            ? registry.ExecuteAsync(id, keys, arg)
            : Task.FromResult(false);
        CurrentProfile = () => HistoryScriptsCommands.ResolveSession(services)?.Profile;
        UseAi(new Oranda.App.Features.Ai.InPlace.AiInPlaceHost(services)); // 「이 기간 요약」 띠(설계 §4.2)
    }

    /// <summary>시험용: 변경 일지 저장소(와 원복 묶음 저장소)를 직접 넣는다. 명령 실행기는 넣지 않는다(<see cref="CommandRunner"/> 를 시험이 정한다).</summary>
    internal static ChangeJournalViewModel ForTests(IChangeJournalStore? store, IRollbackStore? rollbackStore = null) =>
        new(store, rollbackStore, TestsOnly.Marker);

    /// <summary>
    /// <see cref="ForTests"/> 의 생성자. 셸은 패널 ViewModel 을 컨테이너로 만드는데, 컨테이너는 인자가 가장 많은 생성자(internal·private 포함)를 고른다.
    /// 컨테이너가 채울 수 없는 표지 인자를 두어 셸이 이 생성자(명령 실행기 없음)를 고르지 않게 한다(win144 실앱: 「원복 스크립트를 열지 못했다」).
    /// </summary>
    private ChangeJournalViewModel(IChangeJournalStore? store, IRollbackStore? rollbackStore, TestsOnly marker)
        : this()
    {
        if (!marker.Set)
        {
            throw new ArgumentException("ForTests 로만 만든다.", nameof(marker));
        }

        _store = store;
        _rollbackStore = rollbackStore;
        _rollbackStoreResolved = true;
        PostToUi = a => a();
    }

    /// <summary>
    /// 컨테이너가 만들 수 없는 표지(<see cref="ForTests"/>). 기본값 없는 값 형식이라 컨테이너가 등록·지연 어셈블리를 찾아보기 전에 거부한다
    /// (클래스면 이름공간이 Oranda.* 라 지연 어셈블리 훑기를 일으킨다).
    /// </summary>
    private readonly struct TestsOnly
    {
        public static readonly TestsOnly Marker = new(true);

        private TestsOnly(bool set) => Set = set;

        public bool Set { get; }
    }

    /// <summary>패널이 아직 만들어지기 전에 「변경 일지 보기」 가 정한 대상. 패널이 만들어질 때 가져간다.</summary>
    internal static DbObjectRef? PendingObject { get; set; }

    /// <summary>마지막으로 만든 패널(「변경 일지 보기」 가 대상을 알릴 때 쓴다).</summary>
    internal static ChangeJournalViewModel? Active => s_active;

    /// <summary>목록에 있는 DDL 보관본 줄(<see cref="Rows"/> 의 <see cref="JournalItem"/> 만).</summary>
    public ObservableCollection<JournalItem> Items { get; } = [];

    /// <summary>
    /// 표에 보이는 줄: DDL 보관본과 커밋 묶음을 시간 역순으로 합쳐 <see cref="PageSize"/> 줄로 자른 것. 펼친 묶음은 그 아래에 문장 줄이 이어진다.
    /// </summary>
    public ObservableCollection<IJournalRow> Rows { get; } = [];

    public IReadOnlyList<JournalCauseChoice> CauseChoices { get; } = JournalCauseChoice.All;

    /// <summary>원복 스크립트를 열 수 있는 묶음을 골랐다.</summary>
    public bool CanOpenScript => SelectedGroup?.CanOpenScript == true;

    /// <summary>시점 비교를 할 수 있는 묶음(또는 문장)을 골랐다: 기준 시점이 있다.</summary>
    public bool CanCompare => SelectedGroup?.Group.BasePoint is not null;

    /// <summary>보관 기간(상태 줄 안내). 셸은 설정에서 읽는다.</summary>
    internal Func<int> RetentionDaysProvider { get; set; } = () => RollbackSettings.DefaultRetentionDays;

    /// <summary>명령 id 와 인자로 명령을 부른다(원복 스크립트 열기·이 실행 전과 비교). 처리기가 없으면 false. 시험이 바꿔 끼운다.</summary>
    internal Func<string, object, Task<bool>> CommandRunner { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>선택한 항목의 이전 버전과의 차이(또는 고른 두 버전의 차이).</summary>
    public ObservableCollection<DiffLine> Diff { get; } = [];

    /// <summary>지금 선택한 항목들(보기가 알려 준다). 최대 둘까지만 비교에 쓴다.</summary>
    public IReadOnlyList<JournalItem> Selection { get; private set; } = [];

    /// <summary>이벤트를 UI 스레드로 넘기는 방법. 시험은 바로 실행하도록 바꾼다.</summary>
    public Action<Action> PostToUi { get; set; } = Oranda.App.Shell.UiThread.Post;

    /// <summary>지금 접속(작업 세션)의 db_key. 없으면 null — 「이 접속만」 을 켜도 전체를 보인다.</summary>
    internal Func<string?>? CurrentDbKeyProvider { get; set; }

    /// <summary>새 SQL 편집기 탭을 연다(글자, 접속 프로필 Id). 시험이 바꿔 끼운다.</summary>
    internal Func<string, Guid?, bool> EditorOpener { get; set; } = OpenInNewEditor;

    /// <summary>목록을 새로 채운 뒤 알린다(시험용).</summary>
    public event EventHandler? Reloaded;

    public bool HasObjectFilter => ObjectFilter is not null;

    public string ObjectFilterText => ObjectFilter is { } o ? $"대상: {o.Owner}.{o.Name}" : string.Empty;

    public void Dispose()
    {
        foreach (var s in _subscriptions)
        {
            s.Dispose();
        }

        _debounce?.Cancel();
        _debounce?.Dispose();
        if (ReferenceEquals(s_active, this))
        {
            s_active = null;
        }
    }

    partial void OnSearchTextChanged(string value) => ScheduleReload();

    partial void OnCurrentConnectionOnlyChanged(bool value) => ScheduleReload();

    partial void OnOnlySucceededChanged(bool value) => ScheduleReload();

    partial void OnSelectedCauseChanged(JournalCauseChoice value) => ScheduleReload();

    partial void OnObjectFilterChanged(DbObjectRef? value)
    {
        OnPropertyChanged(nameof(HasObjectFilter));
        OnPropertyChanged(nameof(ObjectFilterText));
        ScheduleReload();
    }

    /// <summary>스키마 브라우저의 「변경 일지 보기」: 이 객체의 버전만 보인다.</summary>
    public void ShowObject(DbObjectRef? target)
    {
        SearchText = string.Empty;
        ObjectFilter = target;
    }

    public void ClearObjectFilter() => ObjectFilter = null;

    private static DbObjectRef? TakePendingObject()
    {
        var pending = PendingObject;
        PendingObject = null;
        return pending;
    }

    private void ScheduleReload()
    {
        _debounce?.Cancel();
        _debounce?.Dispose();
        var cts = _debounce = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(SearchDelay, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            PostToUi(() => _ = ReloadAsync(CancellationToken.None));
        });
    }

    /// <summary>
    /// 조건에 맞는 최신 <see cref="PageSize"/> 건으로 목록을 새로 채운다. 두 저장소(<see cref="IChangeJournalStore"/>, <see cref="IRollbackStore"/>)를
    /// 각각 시간 역순으로 읽어 합친 뒤 자른다(되돌리기 지점 설계 11.1). 한쪽 저장소가 없거나 읽지 못해도 다른 쪽은 보인다.
    /// </summary>
    public async Task ReloadAsync(CancellationToken ct = default)
    {
        _lastDocument = null;
        var store = ResolveStore();
        var rollbackStore = ResolveRollbackStore();
        if (store is null && rollbackStore is null)
        {
            return;
        }

        var generation = ++_generation;
        var cause = SelectedCause.Filter;
        var errors = new List<string>();
        var entriesTask = store is not null && cause != JournalCauseFilter.Dml
            ? SafeAsync(() => store.SearchAsync(BuildQuery(), ct), "변경 일지를 읽지 못했다: ")
            : Task.FromResult<(IReadOnlyList<JournalEntry>, string?)>(([], null));
        var groupsTask = rollbackStore is not null && cause is JournalCauseFilter.All or JournalCauseFilter.Dml
            ? SafeAsync(() => rollbackStore.SearchAsync(BuildRollbackQuery(), ct), "실행 기록을 읽지 못했다: ")
            : Task.FromResult<(IReadOnlyList<RollbackGroup>, string?)>(([], null));
        await Task.WhenAll(entriesTask, groupsTask).ConfigureAwait(true);
        var (entries, entriesError) = await entriesTask.ConfigureAwait(true);
        var (groups, groupsError) = await groupsTask.ConfigureAwait(true);
        errors.AddRange(new[] { entriesError, groupsError }.OfType<string>());
        ct.ThrowIfCancellationRequested();

        if (generation != _generation)
        {
            return; // 더 새 요청이 있다.
        }

        if (errors.Count > 0 && entries.Count == 0 && groups.Count == 0)
        {
            // 조건이 바뀐 뒤 읽기에 실패했으면 옛 조건의 줄을 남기지 않는다.
            _merged.Clear();
            Items.Clear();
            Rows.Clear();
            SelectedGroup = null;
            SelectedStatement = null;
            StatusMessage = string.Join(" · ", errors);
            return;
        }

        var journalRows = entries
            .Where(e => cause switch
            {
                JournalCauseFilter.Ddl => e.Cause == JournalCause.Ddl,
                JournalCauseFilter.Compile => e.Cause == JournalCause.Compile,
                _ => true,
            })
            .Select(e => (IJournalRow)new JournalItem(e));
        var merged = journalRows
            .Concat(groups.Select(g => (IJournalRow)new RollbackGroupItem(g) { IsExpanded = _expanded.Contains(g.Id) }))
            .OrderByDescending(r => r.At)
            .Take(PageSize)
            .ToList();

        _merged.Clear();
        _merged.AddRange(merged);
        _expanded.IntersectWith(merged.OfType<RollbackGroupItem>().Select(g => g.Id));
        Items.Clear();
        foreach (var item in merged.OfType<JournalItem>())
        {
            Items.Add(item);
        }

        // 고른 묶음은 같은 번호의 새 줄로 옮긴다(없어졌으면 풀린다).
        var selectedId = SelectedGroup?.Id;
        var selectedSeq = SelectedStatement?.Statement.Seq;
        RebuildRows();
        SelectedGroup = selectedId is { } id ? merged.OfType<RollbackGroupItem>().FirstOrDefault(g => g.Id == id) : null;
        SelectedStatement = SelectedGroup is null || selectedSeq is null
            ? null
            : Rows.OfType<RollbackStatementItem>().FirstOrDefault(r => ReferenceEquals(r.Parent, SelectedGroup) && r.Statement.Seq == selectedSeq);
        var count = merged.Count;
        var status = count == 0 ? "보관된 변경이 없다" : $"{count}건" + (count >= PageSize ? " 이상" : string.Empty);
        if (rollbackStore is not null)
        {
            status += $" · 원복 스크립트는 이 PC 에 암호화해 보관하며 {RetentionDaysProvider()}일 뒤 지웁니다.";
        }

        StatusMessage = errors.Count > 0 ? status + " · " + string.Join(" · ", errors) : status;
        Reloaded?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>합친 목록으로 표 줄을 다시 만든다(펼친 묶음은 그 문장 줄을 바로 아래에, 실행한 순서대로).</summary>
    private void RebuildRows()
    {
        Rows.Clear();
        foreach (var row in _merged)
        {
            Rows.Add(row);
            if (row is RollbackGroupItem { IsExpanded: true } group)
            {
                foreach (var st in group.Group.Statements.OrderBy(x => x.Seq))
                {
                    Rows.Add(new RollbackStatementItem(group, st));
                }
            }
        }
    }

    /// <summary>
    /// 묶음 줄을 접거나 편다(문장이 없는 묶음은 그대로). 그 묶음 아래 문장 줄만 넣고 빼서 다른 줄의 선택은 그대로 둔다.
    /// </summary>
    public void ToggleExpand(RollbackGroupItem group)
    {
        ArgumentNullException.ThrowIfNull(group);
        var at = Rows.IndexOf(group);
        if (group.StatementCount == 0 || at < 0)
        {
            return;
        }

        group.IsExpanded = !group.IsExpanded;
        if (group.IsExpanded)
        {
            _expanded.Add(group.Id);
            var i = at + 1;
            foreach (var st in group.Group.Statements.OrderBy(x => x.Seq))
            {
                Rows.Insert(i++, new RollbackStatementItem(group, st));
            }
        }
        else
        {
            _expanded.Remove(group.Id);
            while (at + 1 < Rows.Count && Rows[at + 1] is RollbackStatementItem child && ReferenceEquals(child.Parent, group))
            {
                if (ReferenceEquals(SelectedStatement, child))
                {
                    SelectedStatement = null;
                }

                Rows.RemoveAt(at + 1);
            }
        }
    }

    /// <summary>저장소 읽기를 감싼다: 동기 예외도 이유로 바꾸고, 취소만 그대로 던진다.</summary>
    private static async Task<(IReadOnlyList<T> Rows, string? Error)> SafeAsync<T>(Func<Task<IReadOnlyList<T>>> read, string prefix)
    {
        try
        {
            return (await read().ConfigureAwait(true), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ([], prefix + ex.Message);
        }
    }

    private string? ResolveCurrentDbKey()
        => _services is null ? null : HistoryScriptsCommands.ResolveSession(_services)?.DbKey;

    private IRollbackStore? ResolveRollbackStore()
    {
        if (!_rollbackStoreResolved && _services is not null)
        {
            _rollbackStore = _services.GetService(typeof(IRollbackStore)) as IRollbackStore;
            _rollbackStoreResolved = _rollbackStore is not null;
        }

        return _rollbackStore;
    }

    private IChangeJournalStore? ResolveStore()
    {
        if (_store is null && _services is not null)
        {
            _store = _services.GetService(typeof(IChangeJournalStore)) as IChangeJournalStore;
        }

        return _store;
    }
}
