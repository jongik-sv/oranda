using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.MyBatisWorkspace.Save;
using Oranda.App.Features.PlsqlRun;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.Core.Events;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Core.Journal;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;

namespace Oranda.App.Features.PlsqlEditor;

/// <summary>
/// <c>oranda.panel.plsqlEditor</c> — PL/SQL 소스 편집 탭(TSK-08-01). 안쪽에 SQL 편집기 문서(<see cref="Editor"/>)를 품는다.
/// 소스는 <see cref="IMetadataProvider"/> 로 읽고, 컴파일(<c>CREATE OR REPLACE</c>)은 반드시 <see cref="IExecutionService"/> 로 보낸다(정책 관문).
/// 충돌 확인: 열 때의 <c>last_ddl_time</c> 을 저장 직전 값과 비교한다. 서버에 잠금 테이블을 만들지 않는다(C-05).
/// 패키지·타입은 탭 하나에 명세와 본문 두 쪽(<see cref="PlsqlSourcePart"/>)을 갖고 「명세 | 본문」으로 바꿔 본다(PKG1, D-067). 쪽마다 글·되돌리기·고침 표시가 따로다.
/// 서비스는 처음 쓸 때 꺼낸다(시작 경로에서 Oracle 어셈블리를 올리지 않기 위해).
/// </summary>
[OrandaToolPanel("oranda.panel.plsqlEditor", ToolPanelKind.Document, DockLocation.Document, AllowMultiple = true)]
public sealed partial class PlsqlEditorViewModel : ToolPanelViewModelBase, ICompileErrorSource, IPlsqlRunSource, ConnectionManager.IConnectionDocument
{
    private readonly IServiceProvider? _services;
    private IMetadataProvider? _meta;
    private IExecutionService? _exec;
    private IEventBus? _events;
    private ISession? _session;
    private int _generation;

    /// <summary>처음 만든 쪽(새 문서·프로시저는 이 쪽 하나). 실행 표시(<see cref="Run"/>)는 늘 이 쪽 편집기 것이다.</summary>
    private readonly PlsqlSourcePart _primary;

    /// <summary>명세/본문 쌍의 다른 쪽. 쌍이 없는 유형이면 null.</summary>
    private PlsqlSourcePart? _secondary;

    /// <summary>보이는 쪽.</summary>
    private PlsqlSourcePart _current;

    /// <summary>복원한 탭이 연 접속 프로필(결정 71). 그 프로필의 세션이 붙기 전에는 서버 일을 하지 않고, 다른 접속으로 컴파일하지 않는다.</summary>
    private Guid? _restoredProfileId;

    public PlsqlEditorViewModel()
    {
        _primary = NewPart(PlsqlSide.Spec, new SqlEditorViewModel());
        _current = _primary;
    }

    public PlsqlEditorViewModel(IServiceProvider services)
        : this()
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <summary>시험용: 제공자·실행 서비스를 직접 넣는다.</summary>
    internal PlsqlEditorViewModel(IMetadataProvider meta, IExecutionService exec, IEventBus? events = null)
        : this()
    {
        _meta = meta;
        _exec = exec;
        _events = events;
    }

    /// <summary>
    /// 지금 포커스를 가진 PL/SQL 편집 탭(명령 처리기가 쓴다). 보기와 작업 공간 라우터가 설정하며, 바뀌면 그 탭의 문맥 키를 맞춘다.
    /// null 이 되면(탭을 닫음, PL/SQL 이 아닌 문서로 옮김) <c>isPackageDoc</c>·<c>serverSourceChanged</c>·<c>plsqlRunnable</c>·<c>plsqlHasSelection</c>·<c>plsqlCanUndo</c>·<c>plsqlCanRedo</c> 를 끈다.
    /// </summary>
    public static PlsqlEditorViewModel? Active
    {
        get;
        set
        {
            var old = field;
            field = value;
            if (value is not null)
            {
                value.SyncKeys();
            }
            else
            {
                ClearKeys(old?.Keys ?? ContextKeyService.Shared);
            }
        }
    }

    /// <summary>보이는 쪽의 글자 편집기(구문 강조·찾기·실행 취소는 SQL 편집기 것을 그대로 쓴다). 쪽을 바꾸면 다른 편집기가 된다.</summary>
    public SqlEditorViewModel Editor => _current.Editor;

    /// <summary>이 탭에서 연 PL/SQL 실행 창의 실행 표시(쪽을 바꿔도 같은 것).</summary>
    public RunMarker Run => _primary.Editor.Run;

    /// <summary>보이는 쪽의 서버 객체. 새 문서면 null.</summary>
    public DbObjectRef? Target => _current.Target;

    /// <summary>편집기에서 실행(<c>oranda.plsql.run</c>)할 대상: 서버에서 연 프로시저·함수·패키지. 새 문서·실행 못 하는 유형이면 null.</summary>
    public DbObjectRef? RunTarget => !AwaitingSession && Target is { } t && PlsqlRunCommands.IsRunnableType(t.ObjectType) ? t : null;

    /// <summary>복원한 탭이 제 접속을 기다린다(실행·명세/본문 전환 키가 꺼진다).</summary>
    public bool AwaitingSession => _restoredProfileId is not null && _session is null;

    /// <summary>복원한 탭이 기다리는 접속 프로필(복원한 탭이 아니면 null).</summary>
    public Guid? RestoredProfileId => _restoredProfileId;

    /// <summary>패키지 멤버는 대화상자에서 고른다.</summary>
    public string? RunMember => null;

    public ISession? Session
    {
        get => _session;
        private set
        {
            if (!ReferenceEquals(_session, value))
            {
                _session = value;
                OnPropertyChanged(nameof(Session));
                OnPropertyChanged(nameof(ConnectionName));
                OnPropertyChanged(nameof(AwaitingSession));
                OnPropertyChanged(nameof(IsPackageDoc));
                SyncKeys(); // 복원 탭이 접속을 기다리다 세션을 얻으면(붙이기·컴파일) 실행·명세/본문 키가 켜진다
                SessionChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    /// <summary><see cref="Session"/> 이 바뀌었다(툴바 접속 콤보가 따른다).</summary>
    public event EventHandler? SessionChanged;

    /// <summary>컴파일 중이면 툴바 접속 콤보로 접속을 바꾸지 않는다.</summary>
    public bool IsSessionBusy => IsBusy;

    /// <summary>
    /// 툴바 접속 콤보로 이 탭의 접속을 바꾼다(TSK-12-04): 다음 컴파일·실행부터 <paramref name="session"/> 의 DB 로 간다.
    /// 컴파일 중이면 바꾸지 않는다(false). 복원한 탭이 기다리던 접속은 잊고, 이전 접속에서 읽은 서버 기준(마지막 DDL 시각·서버 소스·차이)은 두 쪽 다 버린다.
    /// </summary>
    public bool UseSession(ISession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (ReferenceEquals(_session, session))
        {
            return true;
        }

        if (IsBusy)
        {
            return false;
        }

        Interlocked.Increment(ref _generation); // 이전 접속에서 읽던 소스가 뒤늦게 덮지 않게
        _restoredProfileId = null;
        foreach (var part in Parts)
        {
            part.Baseline = null;
            part.ServerSource = null;
            SetServerChanged(part, false);
            part.Editor.ConnectionProfileId = session.Profile.Id; // 자동 완성도 같은 접속을 본다
        }

        DiffText = string.Empty;
        Session = session;
        return true;
    }

    /// <summary>탭 머리에 보일 접속 이름(작업 공간 안에 접속이 섞였을 때). 세션이 없으면 null.</summary>
    public string? ConnectionName => _session?.Profile.Name;

    /// <summary>PL/SQL 작업 공간의 미리보기 탭(머리글 기울임). 고치거나 고정하면 false.</summary>
    [ObservableProperty]
    public partial bool IsPreviewTab { get; set; }

    /// <summary>오류·경고(서버 순서). 패키지·타입은 명세 쪽 다음 본문 쪽이고, 줄마다 <see cref="CompileError.ObjectType"/> 으로 쪽을 가른다.</summary>
    public ObservableCollection<CompileError> Errors { get; } = [];

    /// <summary>보이는 쪽의 서버에서 마지막으로 읽은 소스(차이 보기 기준). 없으면 null.</summary>
    public string? ServerSource => _current.ServerSource;

    /// <summary>보이는 쪽을 열 때(또는 마지막 컴파일 때) 읽은 <c>last_ddl_time</c>.</summary>
    public DateTime? BaselineDdlTime => _current.Baseline;

    [ObservableProperty]
    public partial string Title { get; set; } = "PL/SQL";

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    /// <summary>서버에 컴파일을 보내는 중(사전 확인부터 오류 목록 읽기까지). 「컴파일 취소」 단추가 보인다.</summary>
    [ObservableProperty]
    public partial bool IsCompiling { get; set; }

    /// <summary>다른 세션 사용 경고 등 저장 전 확인이 필요한 말.</summary>
    [ObservableProperty]
    public partial string WarningText { get; set; } = string.Empty;

    public bool HasConflictBanner => ServerSourceChanged || !string.IsNullOrEmpty(WarningText);

    partial void OnTitleChanged(string value)
    {
        foreach (var part in Parts)
        {
            part.Editor.Title = value;
        }
    }

    partial void OnWarningTextChanged(string value) => OnPropertyChanged(nameof(HasConflictBanner));

    /// <summary>저장(컴파일) — 보이는 쪽만(「이 쪽만 컴파일」). <paramref name="force"/> = 충돌·다른 세션 사용 경고를 알고도 진행.</summary>
    public Task<PlsqlCompileOutcome> CompileAsync(bool force = false, CancellationToken ct = default) => CompilePartAsync(_current, force, ct);

    /// <summary>
    /// 오류의 줄·열을 편집기 위치로 옮겨 커서를 둔다. 서버 오류는 소스 시작(유형 낱말)부터 센다.
    /// 패키지·타입이면 오류가 난 쪽(<see cref="CompileError.ObjectType"/>)으로 먼저 바꾼다.
    /// </summary>
    public bool NavigateTo(CompileError item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var part = PartOfError(item) ?? _current;
        var (lineOffset, colOffset) = PlsqlSourceText.SourceStart(part.Editor.Text);
        var line = item.Line + lineOffset;
        if (line < 1 || line > part.Editor.Document.LineCount)
        {
            return false;
        }

        if (!ReferenceEquals(part, _current))
        {
            ShowPart(part);
        }

        var dl = part.Editor.Document.GetLineByNumber(line);
        var col = item.Column + (item.Line == 1 ? colOffset + part.Line1Shift : 0);
        var offset = dl.Offset + Math.Clamp(col - 1, 0, dl.Length);
        part.Editor.Select(offset, 0);
        part.Editor.ScrollLine = line;
        part.Editor.Surface?.ScrollToLine(line);
        part.Editor.Surface?.FocusEditor();
        return true;
    }

    /// <summary>
    /// 서버 소스 줄 번호(<c>all_source.line</c>, 1부터)로 커서를 옮긴다(보이는 쪽). 앞에 붙인 <c>CREATE OR REPLACE</c>·머리 주석만큼 줄을 맞춘다.
    /// 편집기가 아직 화면에 붙지 않았으면 붙을 때 그 줄을 보이도록 <c>ScrollLine</c> 도 정한다. 줄이 범위 밖이면 false.
    /// </summary>
    public bool GoToServerLine(int line)
    {
        var (lineOffset, _) = PlsqlSourceText.SourceStart(Editor.Text);
        var target = line + lineOffset;
        if (line < 1 || target > Editor.Document.LineCount)
        {
            return false;
        }

        Editor.ScrollLine = target;
        return Editor.GoToLine(target);
    }

    /// <summary>
    /// 탭을 닫을 때 저장 여부를 물어야 하는가(TSK-13-27, SQL 탭 규칙과 같다). 읽기 전용은 묻지 않는다. 패키지·타입은 어느 한 쪽이라도.
    /// 파일에 묶인 탭 = 파일과 달라졌을 때, 서버 객체를 열었거나 컴파일한 탭 = 마지막 읽기·컴파일 뒤로 고쳤을 때, 그 밖의 새 탭 = 사용자가 글을 쳤을 때(템플릿 그대로면 묻지 않는다).
    /// </summary>
    public bool NeedsSaveConfirm => Parts.Any(NeedsSave);

    private static bool NeedsSave(PlsqlSourcePart part) => part.Editor.NeedsSaveConfirm(serverBound: part.Target is not null);

    /// <summary>
    /// 닫기 확인: 저장 / 저장 안 함 / 취소를 묻고 닫아도 되면 true. 저장은 로컬 파일 저장이다(파일에 묶였으면 그 파일, 아니면 다른 이름으로).
    /// 패키지·타입은 고친 쪽마다 그 쪽을 보이고 차례로 묻는다(처음 취소에서 멈춘다). 서버에는 컴파일하지 않는다: 서버 반영은 명시적 컴파일로만 한다.
    /// </summary>
    public async Task<bool> ConfirmCloseAsync(SqlEditorHost host, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(host);
        foreach (var part in Parts.Where(NeedsSave).ToList())
        {
            if (!ReferenceEquals(part, _current))
            {
                ShowPart(part);
            }

            var name = _secondary is null ? Title : $"{Title} ({SideName(part.Side)})";
            if (!await host.AskAndSaveAsync(part.Editor, name, ct).ConfigureAwait(true))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>시험용: 문서 탭을 여는 방법(기본 = 셸 도킹).</summary>
    internal Func<PlsqlEditorViewModel, string, bool>? OpenDocument { get; set; }

    /// <summary>탭 제목: 소유자.이름(패키지·타입은 명세와 본문이 한 탭이라 쪽을 붙이지 않는다).</summary>
    private static string TitleOf(DbObjectRef target) => $"{target.Owner}.{target.Name}";

    private PlsqlCompileOutcome Report(PlsqlCompileStatus status, string message, IReadOnlyList<CompileError>? errors = null)
    {
        StatusText = message;
        return new PlsqlCompileOutcome(status, errors ?? [], message);
    }

    /// <summary>쪽의 오류를 읽는다. 패키지·타입이면 줄마다 그 쪽 유형을 적는다. 못 읽으면 빈 목록.</summary>
    private async Task<IReadOnlyList<CompileError>> ReadErrorsAsync(IMetadataProvider meta, ISession session, PlsqlSourcePart part, CancellationToken ct)
    {
        if (part.Target is not { } target)
        {
            return [];
        }

        IReadOnlyList<CompileError> errors;
        try
        {
            errors = await meta.GetCompileErrorsAsync(session, target, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            errors = [];
        }

        return _secondary is null ? errors : [.. errors.Select(e => e with { ObjectType = target.ObjectType })];
    }

    /// <summary>
    /// 쪽마다 읽은 오류를 <see cref="Errors"/> 에 모아(명세 다음 본문) 컴파일 오류 창에 올린다.
    /// 컴파일 결과(<paramref name="publish"/>)는 늘 올린다. 열 때 읽은 목록은 이 탭이 활성일 때만(뒤에서 읽던 탭이 창을 가로채지 않게, 작업 공간 밖에서 쓰면 활성 탭이 없다).
    /// </summary>
    private void PublishErrors(bool publish)
    {
        Errors.Clear();
        foreach (var part in Parts.OrderBy(p => p.Side))
        {
            foreach (var e in part.Errors)
            {
                Errors.Add(e);
            }
        }

        if (publish || Active is null || ReferenceEquals(Active, this))
        {
            CompileErrorsViewModel.Publish(this);
        }
    }

    private ContextKeyService? Keys => _services?.GetService(typeof(ContextKeyService)) as ContextKeyService ?? ContextKeyService.Shared;

    /// <summary>이 탭의 문맥 키를 맞춘다. 활성 탭(<see cref="Active"/>)일 때만: 뒤에서 읽는 탭(미리보기·다른 작업 공간)이 키를 바꾸지 않게.</summary>
    private void SyncKeys()
    {
        if (!ReferenceEquals(Active, this) || Keys is not { } keys)
        {
            return;
        }

        keys.Set("isPackageDoc", IsPackageDoc);
        keys.Set("serverSourceChanged", ServerSourceChanged);
        keys.Set("plsqlRunnable", RunTarget is not null);
        // 편집 명령(oranda.edit.copy 등)은 포커스가 PL/SQL 편집기에 있으면 이 편집기(보이는 쪽)에 대고 돈다(SqlEditorCommandHandler).
        // hasSelection·canUndo·canRedo 는 SQL 탭 기준이라, 활성 조건이 이 편집기를 보도록 따로 둔다.
        keys.Set("plsqlHasSelection", Editor.HasSelection);
        keys.Set("plsqlCanUndo", Editor.CanUndo);
        keys.Set("plsqlCanRedo", Editor.CanRedo);
    }

    private static void ClearKeys(ContextKeyService? keys)
    {
        keys?.Set("isPackageDoc", false);
        keys?.Set("serverSourceChanged", false);
        keys?.Set("plsqlRunnable", false);
        keys?.Set("plsqlHasSelection", false);
        keys?.Set("plsqlCanUndo", false);
        keys?.Set("plsqlCanRedo", false);
    }

    private IEventBus? ResolveEvents() => _events ??= (IEventBus?)_services?.GetService(typeof(IEventBus));

    private IMetadataProvider? ResolveMeta() => _meta ??= (IMetadataProvider?)_services?.GetService(typeof(IMetadataProvider));

    private IExecutionService? ResolveExec() => _exec ??= (IExecutionService?)_services?.GetService(typeof(IExecutionService));

    /// <summary>컴파일할 세션: 복원한 탭은 저장한 접속의 세션만(없으면 null), 그 밖에는 지금 접속.</summary>
    private ISession? ResolveSession()
        => _restoredProfileId is { } profile
            ? ConnectionManager.SessionRouter.ForProfile(_services, profile) is { Purpose: SessionPurpose.Work } own && own.Profile.Id == profile ? own : null
            : ConnectionManager.SessionRouter.CurrentOf(_services);
}
