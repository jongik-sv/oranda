using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.MyBatisWorkspace.Hooks;
using Oranda.Core.Storage;
using Oranda.Core.Workspaces;

namespace Oranda.App.Features.SqlEditor;

/// <summary>
/// 열린 SQL 작업 공간과 그 안의 SQL 탭 모음, 그리고 그 수명(열기·저장·닫기·복제·작업 공간·자동 저장·비정상 종료 복구).
/// 오렌지처럼 작업 공간(SQL Tool 창) 여러 개를 열고, 작업 공간마다 SQL 탭 여러 개를 둔다(<see cref="Workspaces"/>).
/// <see cref="Tabs"/> 는 모든 작업 공간의 탭을 한데 모은 목록이고, <see cref="Active"/> 는 활성 작업 공간의 활성 탭이다:
/// 명령 처리기·결과 창·개요 창·<c>IEditorContext</c> 는 작업 공간을 몰라도 이 둘만 보면 된다.
/// DI 가 붙기 전에는 <see cref="Current"/> 를 쓴다.
/// UI 스레드에서만 쓴다(자동 저장 타이머는 스냅샷을 UI 스레드에서 만든다).
/// </summary>
public sealed partial class SqlEditorHost : ObservableObject, IDisposable
{
    private const int ClosedHistoryLimit = 20;

    /// <summary>처음 만드는 작업 공간(예전 단일 작업 공간과 같은 파일).</summary>
    public const string DefaultWorkspaceId = "default";

    public const string DefaultWorkspaceName = "기본";

    private static SqlEditorHost? s_current;

    private IWorkspaceStore? _store;
    private readonly Stack<WorkspaceTab> _closed = new();
    private readonly List<CloseGuardEntry> _closeGuards = [];
    private bool _guardsRunning;
    private CancellationTokenSource? _autosaveCts;
    private SqlEditorViewModel? _active;
    private SqlWorkspaceViewModel? _activeWorkspace;
    private readonly List<SqlWorkspaceViewModel> _activationOrder = [];

    public SqlEditorHost(IWorkspaceStore? store = null, IEditorDialogs? dialogs = null)
    {
        _store = store;
        Dialogs = dialogs ?? new NoDialogs();
        // 저장 확인은 언제나 첫 번째 가드다(외부 가드는 이 뒤에 등록되므로 저장 확인이 먼저 끝난다).
        RegisterCloseGuard(ConfirmSaveAsync);
    }

    /// <summary>프로세스 안의 기본 호스트. 셸의 DI 가 붙으면 그쪽이 <c>Current</c> 를 설정한다.</summary>
    public static SqlEditorHost Current
    {
        get => s_current ??= new SqlEditorHost();
        set => s_current = value;
    }

    public IEditorDialogs Dialogs { get; set; }

    // MyBatis 훅 자리(design.md 9장). 구현이 없으면 Empty 라 모든 분기가 지금 경로로 간다. 셸의 MyBatisWorkspaceWiring 이 시작 작업에서 넣는다.
    /// <summary>MyBatis 확장 훅 묶음(열기·저장·복구 등). 기본은 비어 있다.</summary>
    public MyBatisHooks MyBatisHooks { get; set; } = MyBatisHooks.Empty;

    /// <summary>작업 공간 저장소. 셸이 시작 작업에서 넣는다(<see cref="Current"/> 는 DI 전에 만들어지므로).</summary>
    public IWorkspaceStore? Store
    {
        get => _store;
        set => _store = value;
    }

    /// <summary>열린 작업 공간(문서 탭 순서).</summary>
    public ObservableCollection<SqlWorkspaceViewModel> Workspaces { get; } = [];

    /// <summary>모든 작업 공간의 SQL 탭(작업 공간 순서, 그 안에서는 열린 순서).</summary>
    public ObservableCollection<SqlEditorViewModel> Tabs { get; } = [];

    /// <summary>보고 있는 작업 공간의 ID(없으면 기본 작업 공간 ID). 자동 저장 파일 이름도 같다.</summary>
    public string WorkspaceId => _activeWorkspace?.Id ?? DefaultWorkspaceId;

    public string WorkspaceName => _activeWorkspace?.Name ?? DefaultWorkspaceName;

    /// <summary>보고 있는 작업 공간이 Markdown 작업 공간 파일에서 왔거나 그리로 저장됐으면 그 경로. 「작업 공간 파일로 저장」은 여기에 덮어쓴다.</summary>
    public string? WorkspaceFilePath => _activeWorkspace?.SourcePath is { } p && !WorkspaceFiles.IsReadOnlySource(p) ? p : null;

    /// <summary>시작 때 마지막에 열려 있던 작업 공간들을 다시 연다(설정 <c>workspace.restoreOnStartup</c>).</summary>
    public bool RestoreOnStartup { get; set; } = true;

    /// <summary>시작 때 다시 열 작업 공간 ID 들(설정 <c>workspace.openWorkspaceIds</c>, 셸이 넣는다).</summary>
    public IReadOnlyList<string> OpenWorkspaceIds { get; set; } = [DefaultWorkspaceId];

    /// <summary>시작 때 활성으로 둘 작업 공간(설정 <c>workspace.lastWorkspaceId</c>).</summary>
    public string? LastWorkspaceId { get; set; }

    /// <summary>보고 있는 작업 공간. 바꾸면 <see cref="Active"/> 도 그 작업 공간의 활성 탭으로 바뀐다.</summary>
    public SqlWorkspaceViewModel? ActiveWorkspace
    {
        get => _activeWorkspace;
        set
        {
            if (ReferenceEquals(_activeWorkspace, value))
            {
                return;
            }

            _activeWorkspace = value;
            SetActive(value?.ActiveTab); // 알림 받는 쪽이 Active 를 읽으면 이미 새 작업 공간의 탭이다
            RaiseActiveWorkspaceChanged();
        }
    }

    /// <summary>활성 SQL 탭(활성 작업 공간의 활성 탭). 다른 작업 공간의 탭을 넣으면 그 작업 공간이 활성이 된다.</summary>
    public SqlEditorViewModel? Active
    {
        get => _active;
        set
        {
            var switched = false;
            if (value is not null && WorkspaceOf(value) is { } ws)
            {
                ws.ActiveTab = value;
                if (!ReferenceEquals(_activeWorkspace, ws))
                {
                    _activeWorkspace = ws;
                    switched = true;
                }
            }

            SetActive(value);
            if (switched)
            {
                RaiseActiveWorkspaceChanged();
            }
        }
    }

    public event EventHandler? ActiveChanged;

    public event EventHandler? ActiveWorkspaceChanged;

    public event EventHandler<SqlWorkspaceViewModel>? WorkspaceOpened;

    public event EventHandler<SqlWorkspaceViewModel>? WorkspaceClosed;

    /// <summary>저장된 작업 공간 ID 목록을 돌려주는 함수(셸이 <c>IAppDataPaths</c> 로 채운다). 기본은 빈 목록.</summary>
    public Func<IReadOnlyList<string>> ListWorkspaceIds { get; set; } = () => [];

    /// <summary>개요 창을 보여 달라는 요청(<c>oranda.nav.documentOutline</c>). 셸이 받아 도구 창을 연다.</summary>
    public event EventHandler? OutlineRequested;

    public void RequestOutline() => OutlineRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// 사용자가 파일을 열거나 저장했다(전체 경로). 최근 파일·최근 작업 공간 목록이 듣는다.
    /// 시작 때 작업 공간 복원·자동 저장은 알리지 않는다.
    /// </summary>
    public event EventHandler<FileUse>? FileUsed;

    /// <summary>
    /// <see cref="FileUsed"/> 를 알린다(MyBatis 매퍼 열기·저장 훅처럼 이 호스트 밖에서 파일을 다루는 길도 부른다).
    /// <paramref name="workspace"/> = 작업 공간 파일로 열었거나 저장했다(확장자가 .md 하나뿐이어도 작업 공간이다).
    /// </summary>
    public void NoteFileUsed(string path, bool workspace = false)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        FileUsed?.Invoke(this, new FileUse(Path.GetFullPath(path), workspace));
    }

    public event EventHandler<SqlEditorViewModel>? TabOpened;

    public event EventHandler<SqlEditorViewModel>? TabClosed;

    /// <summary>
    /// 탭의 실행(「문장 실행」·「스크립트 실행」 등)이 성공으로 끝났다: 한 문장이면 그 문장이 성공했고, 스크립트면 실패·취소 없이 하나 이상 성공했다.
    /// 실행 컨트롤러가 알린다(<see cref="NoteRunSucceeded"/>). 위키 탭 기억이 고쳐 실행한 탭에 등록을 권하는 데 쓴다.
    /// </summary>
    public event EventHandler<SqlEditorViewModel>? RunSucceeded;

    /// <summary>
    /// <see cref="RunSucceeded"/> 를 알린다. 듣는 쪽의 예외는 기록만 남긴다: 성공한 실행의 결과(반환값·이어지는 편집 모드 등)를 깨지 않게.
    /// </summary>
    public void NoteRunSucceeded(SqlEditorViewModel tab)
    {
        ArgumentNullException.ThrowIfNull(tab);
        if (RunSucceeded is not { } handlers)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<SqlEditorViewModel>>())
        {
            try
            {
                handler(this, tab);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("실행 성공 알림을 받는 쪽에서 예외: {0}", ex);
            }
        }
    }

    private void RaiseActiveWorkspaceChanged()
    {
        if (_activeWorkspace is { } active)
        {
            // 활성이 됐던 순서(최근 먼저). MyBatis 가 활성일 때 새 SQL 탭을 보낼 「마지막으로 활성이던 일반 작업 공간」을 찾는 데 쓴다(design.md 2.2).
            _activationOrder.Remove(active);
            _activationOrder.Insert(0, active);
        }

        OnPropertyChanged(nameof(ActiveWorkspace));
        OnPropertyChanged(nameof(WorkspaceId));
        OnPropertyChanged(nameof(WorkspaceName));
        ActiveWorkspaceChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>탭이 들어 있는 작업 공간.</summary>
    public SqlWorkspaceViewModel? WorkspaceOf(SqlEditorViewModel tab) =>
        Workspaces.FirstOrDefault(w => w.Tabs.Contains(tab));

    private void SetActive(SqlEditorViewModel? value)
    {
        if (ReferenceEquals(_active, value))
        {
            return;
        }

        _active = value;
        OnPropertyChanged(nameof(Active));
        ActiveChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>작업 공간의 탭 줄에서 탭을 골랐다. 그 작업 공간이 활성이면 앱의 활성 탭도 바꾼다.</summary>
    internal void OnWorkspaceTabSelected(SqlWorkspaceViewModel workspace, SqlEditorViewModel? tab)
    {
        if (ReferenceEquals(_activeWorkspace, workspace))
        {
            SetActive(tab);
        }
    }

    /// <summary>셸의 <c>IContextKeys</c> 가 읽을 편집기 쪽 상태 키(commands.md 2.2).</summary>
    public IReadOnlyDictionary<string, bool> GetContextKeys()
    {
        var a = Active;
        return new Dictionary<string, bool>
        {
            ["hasDocument"] = a is not null,
            ["sqlDocActive"] = a is not null,
            ["sqlDocOpen"] = Tabs.Count > 0,
            ["hasSelection"] = a?.HasSelection ?? false,
            ["canUndo"] = a?.CanUndo ?? false,
            ["canRedo"] = a?.CanRedo ?? false,
            ["hasFindText"] = a?.HasFindText ?? false,
            ["hasBookmark"] = a?.HasBookmark ?? false,
            ["readOnlyDoc"] = a?.IsReadOnly ?? false,
            ["sqlWorkspaceActive"] = _activeWorkspace is not null,
        };
    }
}

/// <summary>사용자가 열거나 저장한 파일(전체 경로)과, 작업 공간 파일로 다뤘는지(<see cref="SqlEditorHost.FileUsed"/>).</summary>
public sealed record FileUse(string Path, bool Workspace);
