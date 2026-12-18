using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Execution;
using Oranda.App.Features.GridEdit;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.ObjectDetail;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Features.SqlMonitor;
using Oranda.App.Features.Tuning.Assistant;
using Oranda.App.Features.Tuning.Stats;
using Oranda.App.Shell;
using Oranda.App.Shell.Docking;
using Oranda.App.Shell.Menus;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 대화에서 부른 명령을 눈에 보이는 것(도킹의 활성 문서와 그 문서의 결과)에 맞춘다(설계 2026-12-16 ai-menu-help §3.2). 어느 명령이 무엇을 대상으로 삼는지는
/// 이 클래스만 안다: 쓸 수 있는지(<see cref="WhyNot"/>), 활성 조건(<see cref="Keys"/>), 켬·끔, 처리기가 볼 대상(<see cref="Align"/>)이 모두 여기를 본다.
/// <para>
/// 명령 처리기는 대상을 앱이 기억하는 값에서 고른다: <c>plsqlEditorFocus</c> 가 참이면 활성 PL/SQL 탭, 아니면 편집기 호스트의 활성 SQL 탭, 결과 그리드 명령은
/// 마지막으로 포커스를 받은 그리드(<see cref="ResultGridCommands.Active"/>)다. 그런데 대화 입력 칸은 이름 붙은 포커스 자리가 아니라서 그 값은 마지막 화면의 것으로
/// 남고, SQL 탭은 다른 문서 뒤에 가려져도 활성이다.
/// </para>
/// <para>
/// 메뉴(막대·시스템 메뉴·툴바·오른쪽 클릭)와 외부 연결(orandactl·MCP)도 같은 표를 쓰되 앞에 있는 것만 본다(<see cref="FrontCommandRegistry"/>):
/// 뒤에 있는 화면을 앞으로 가져오거나 도구 창을 열지 않고 쓸 수 없다고 한다(<see cref="WhyNotInFront"/>·<see cref="FrontKeys"/>·<see cref="AlignInFront"/>).
/// 단축키는 포커스가 있는 화면에 쓰므로 이 규칙을 쓰지 않는다.
/// </para>
/// UI 스레드에서 부른다.
/// </summary>
internal static partial class AssistantVisibleDocument
{
    [Flags]
    private enum Kinds
    {
        /// <summary>명령이 대상으로 삼지 않는 문서(객체 상세 등)이거나 문서가 없다.</summary>
        None = 0,
        Sql = 1,
        MyBatis = 2,
        Plsql = 4,
        SessionMonitor = 8,
        LockMonitor = 16,
        SqlMonitor = 32,
        TuningAssistant = 64,
        TableStats = 128,

        /// <summary>편집기 호스트(<see cref="SqlEditorHost"/>)가 가진 탭.</summary>
        HostTab = Sql | MyBatis,
        AnyEditor = HostTab | Plsql,

        /// <summary>하나만 열리는 화면. 뒤에 있으면 거절하지 않고 앞으로 가져와서 실행한다.</summary>
        Screens = SessionMonitor | LockMonitor | SqlMonitor | TuningAssistant,
    }

    /// <summary>명령이 쓰는 것.</summary>
    /// <param name="Front">앞에 있어야 하는 문서. <see cref="Kinds.None"/> 이면 문서와 상관없다.</param>
    /// <param name="Result">그 문서에 보이는 조회 결과가 있어야 한다.</param>
    /// <param name="Tool">처리기가 보이는 도구 창에서만 대상을 찾는다: 닫혀 있거나 다른 창 뒤에 있으면 먼저 보인다.</param>
    /// <param name="Whole">안쪽 탭이 아니라 작업 공간 전체에 쓴다(카드의 대상 이름).</param>
    private sealed record Rule(Kinds Front, bool Result = false, string? Tool = null, bool Whole = false)
    {
        public static implicit operator Rule(Kinds front) => new(front);

        /// <summary>뒤에 있으면 앞으로 가져와도 되는 대상이다.</summary>
        public bool BringsForward => Front != Kinds.None && (Front & ~Kinds.Screens) == Kinds.None;
    }

    private const string Cancel = "oranda.exec.cancel";

    /// <summary>앞에 있는 SQL 탭의 보이는 결과에 쓰는 명령.</summary>
    private static readonly Rule VisibleGrid = new(Kinds.HostTab, Result: true, Tool: ExecutionController.ResultsPanelId);

    private const string SchemaBrowserPanel = "oranda.panel.schemaBrowser";

    /// <summary>스키마 브라우저와 거기서 고른 노드에 쓰는 명령.</summary>
    private static readonly Rule Browser = new(Kinds.None, Tool: SchemaBrowserPanel);

    /// <summary>
    /// 명령의 보이는 조건(<see cref="CommandDefinition.When"/>)·활성 조건에 있는 키가 말하는 대상. 키는 이 글로 시작한다.
    /// 한 영역에 화면이 여럿이어도(<c>oranda.monitor.</c>·<c>oranda.tuning.</c>) 어느 화면의 명령인지 목록에 적지 않아도 된다.
    /// </summary>
    private static readonly (string KeyStart, Rule Rule)[] Conditions =
    [
        ("gridFocus", VisibleGrid),
        ("lockMonitor", Kinds.LockMonitor),
        ("monitorSql", Kinds.SqlMonitor),
        ("monitorSession", Kinds.SessionMonitor),
        ("tuningAssistantOpen", Kinds.TuningAssistant),
        (TableStatsCommands.ActiveKey, Kinds.TableStats),
        ("schemaFocus", Browser),
    ];

    /// <summary>
    /// 명령이 쓰는 것의 목록. 점으로 끝나는 것은 그 아래 명령 전부다. 온전한 id, 조건의 키(<see cref="Conditions"/>), 긴 앞부분 차례로 본다.
    /// null 이거나 아무 데도 없으면 조건이 없다.
    /// 처리기가 <c>SqlEditorHost.Active</c>·<c>ActiveWorkspace</c>(또는 그것을 읽는 <c>IEditorContext</c>)만 보는 명령은 <see cref="Kinds.HostTab"/> 이다.
    /// 영역의 기본값이 조건이므로 새 명령은 목록에 없어도 가려진 것을 건드리지 않는다.
    /// </summary>
    private static readonly Dictionary<string, Rule?> Rules = new(StringComparer.Ordinal)
    {
        ["oranda.grid."] = VisibleGrid,
        ["oranda.view.rowView"] = VisibleGrid, // 행 보기 창에 활성 그리드를 잇는다
        ["oranda.monitor."] = new Rule(Kinds.SessionMonitor),
        ["oranda.monitor.locks."] = new Rule(Kinds.LockMonitor),
        ["oranda.plan."] = new Rule(Kinds.HostTab),
        ["oranda.tuning."] = new Rule(Kinds.HostTab), // 앞에 있는 SQL 탭의 문장·커서 자리·세션
        ["oranda.tuning.childCursors"] = new Rule(Kinds.HostTab | Kinds.SqlMonitor), // 앞에 있는 것의 SQL
        ["oranda.tuning.report"] = new Rule(Kinds.HostTab | Kinds.SqlMonitor | Kinds.TuningAssistant),

        // 화면을 스스로 열고 그 화면에만 동작한다.
        ["oranda.monitor.sessions"] = null,
        ["oranda.monitor.sql"] = null,
        ["oranda.monitor.locks"] = null,
        ["oranda.tuning.ashWaits"] = null,
        ["oranda.tuning.awrHistory"] = null,
        ["oranda.tuning.planControls"] = null,
        ["oranda.tuning.recommend"] = null,

        [Cancel] = new Rule(Kinds.HostTab), // 앞에 있는 것이 SQL 탭이 아니면 처리기는 지금 접속의 실행을 끊는데, 가려진 탭의 것일 수 있다
        ["oranda.edit."] = new Rule(Kinds.AnyEditor),
        ["oranda.edit.insertSnippet"] = new Rule(Kinds.HostTab),
        ["oranda.edit.pasteMyBatisLog"] = new Rule(Kinds.HostTab),
        ["oranda.edit.triggerCompletion"] = new Rule(Kinds.HostTab), // 편집기에 포커스가 없으면 활성 SQL 탭에서 연다
        ["oranda.edit.parameterHints"] = new Rule(Kinds.HostTab),
        ["oranda.file.save"] = new Rule(Kinds.AnyEditor),
        ["oranda.file.saveAs"] = new Rule(Kinds.AnyEditor),
        ["oranda.file.duplicateTab"] = new Rule(Kinds.HostTab),
        ["oranda.file.renameTab"] = new Rule(Kinds.HostTab),
        ["oranda.file.renameWorkspace"] = new Rule(Kinds.HostTab),
        ["oranda.file.closeWorkspace"] = new Rule(Kinds.HostTab, Whole: true),
        ["oranda.file.saveWorkspace"] = new Rule(Kinds.HostTab, Whole: true),
        ["oranda.file.saveWorkspaceFile"] = new Rule(Kinds.HostTab, Whole: true),
        ["oranda.file.saveWorkspaceFileAs"] = new Rule(Kinds.HostTab, Whole: true),
        ["oranda.mybatis.save"] = new Rule(Kinds.MyBatis, Whole: true),
        ["oranda.mybatis.expandMapper"] = new Rule(Kinds.MyBatis, Whole: true),
        ["oranda.plsql.saveWorkspaceFile"] = new Rule(Kinds.Plsql, Whole: true),
        ["oranda.plsql.toggleSpecBody"] = new Rule(Kinds.Plsql),
        ["oranda.format.document"] = new Rule(Kinds.HostTab),
        ["oranda.format.statement"] = new Rule(Kinds.HostTab),
        ["oranda.nav.goToDefinition"] = new Rule(Kinds.HostTab),
        ["oranda.nav.describeObject"] = new Rule(Kinds.HostTab),
        ["oranda.nav.findReferences"] = new Rule(Kinds.HostTab),

        // 뒤로·앞으로는 SQL 탭 위치 기록(편집기 호스트의 탭만 든다)을 오가며 활성 SQL 탭의 커서를 「여기」 로 남긴다: 앞에 다른 문서가 있으면 가려진 탭의 커서를 기록에 넣고
        // 그 탭 안에서 커서를 옮길 수 있다. 앞에 있는 SQL 탭에서 다른 탭으로 가는 것은 이 명령이 하는 일이고, 호스트가 그 탭의 작업 공간을 앞으로 가져온다.
        ["oranda.nav.back"] = new Rule(Kinds.HostTab),
        ["oranda.nav.forward"] = new Rule(Kinds.HostTab),

        // 실행 명령은 활성 SQL 탭의 문장을 돌린다: 앞에 PL/SQL 탭이 있으면 가려진 SQL 탭을 돌리지 않는다(모든 탭 실행은 탭을 가리지 않는다).
        ["oranda.exec.runStatement"] = new Rule(Kinds.HostTab),
        ["oranda.exec.runSubquery"] = new Rule(Kinds.HostTab),
        ["oranda.exec.runSelection"] = new Rule(Kinds.HostTab),
        ["oranda.exec.runScript"] = new Rule(Kinds.HostTab),
        ["oranda.exec.runFromCursor"] = new Rule(Kinds.HostTab),
        ["oranda.exec.runStep"] = new Rule(Kinds.HostTab),
        ["oranda.exec.runToNewResultTab"] = new Rule(Kinds.HostTab),
        ["oranda.exec.bindVariables"] = new Rule(Kinds.HostTab),
        ["oranda.exec.pasteBindValues"] = new Rule(Kinds.HostTab),
        ["oranda.exec.goToError"] = new Rule(Kinds.HostTab),
        ["oranda.schema."] = Browser,
        ["oranda.schema.insertName"] = new Rule(Kinds.HostTab, Tool: SchemaBrowserPanel),
        ["oranda.schema.insertSelect"] = new Rule(Kinds.HostTab, Tool: SchemaBrowserPanel),
        ["oranda.schema.insertColumns"] = new Rule(Kinds.HostTab, Tool: SchemaBrowserPanel),
        ["oranda.schema.compileInvalid"] = null, // 이 둘은 접속에 쓴다
        ["oranda.schema.objectSearch"] = null,
    };

    /// <summary>목록에 온전한 id 로 적힌 명령(시험이 실제 명령인지 본다).</summary>
    internal static IEnumerable<string> ListedIds => Rules.Keys.Where(k => !k.EndsWith('.'));

    /// <summary>앞에 있는 SQL 탭에서 골라져 있는 조회 결과. 앞에 있는 문서가 SQL 탭이 아니거나, 고른 결과 탭이 오류·글이거나, 결과가 없으면 null.</summary>
    public static ResultTabItem? VisibleResult(DockWorkspace? docking) =>
        docking?.ActiveDocument?.Panel is SqlWorkspaceViewModel { ActiveTab.ResultPane: ResultTabsViewModel { Selected: { Pane.Model.HasResult: true } result } } ? result : null;

    /// <summary>보이는 조회 결과에 쓰는 명령인가.</summary>
    public static bool WorksOnResult(CommandDefinition command) => RuleOf(command) is { Result: true };

    /// <summary>앞에 있어야 하는 문서가 정해진 명령인가(문서와 상관없는 명령·스키마 브라우저 명령·스스로 화면을 여는 명령은 아니다).</summary>
    public static bool TargetsDocument(CommandDefinition command) => RuleOf(command) is { Front: not Kinds.None };

    /// <summary>앞에 있는 SQL 탭. 앞에 있는 문서가 SQL 편집기가 아니면 null.</summary>
    public static SqlEditorViewModel? FrontTab(DockWorkspace? docking) => (docking?.ActiveDocument?.Panel as SqlWorkspaceViewModel)?.ActiveTab;

    /// <summary>
    /// 메뉴·외부 연결의 결과 그리드 명령이 쓰는 결과 영역: 앞에 있는 SQL 탭에서 골라져 있는 조회 결과, 또는 앞에 있는 객체 상세의 「데이터」 탭(그 그리드도 앞에 있는 문서의 것이다).
    /// 보이는 결과가 없으면 null. 대화는 결과 탭의 이름을 카드에 적으므로 <see cref="VisibleResult"/> 만 쓴다.
    /// </summary>
    public static SqlResultPaneViewModel? FrontPane(DockWorkspace? docking) => docking?.ActiveDocument?.Panel switch
    {
        SqlWorkspaceViewModel => VisibleResult(docking)?.Pane,
        ObjectDetailViewModel { IsDataSelected: true } detail when detail.Data.Pane is { Model.HasResult: true } data => data,
        _ => null,
    };

    /// <summary>앞에 있는 것에 이 명령을 쓸 수 없는 까닭과, 앞으로 가져올 탭이나 먼저 할 일(화면 언어). 쓸 수 있거나 문서와 상관없는 명령이면 null.</summary>
    /// <param name="command">볼 명령.</param>
    /// <param name="docking">앞에 있는 것을 아는 도킹.</param>
    /// <param name="named">탭을 제목으로 부른다(사람만 보는 카드). 아니면 종류로 부른다: AI 로 나가는 글에는 탭·문서·작업 공간의 이름을 싣지 않는다.</param>
    public static string? WhyNot(CommandDefinition command, DockWorkspace docking, bool named = false) => WhyNot(command, docking, named, frontOnly: false);

    /// <summary>
    /// 메뉴·외부 연결: 앞에 있는 것에 이 명령을 쓸 수 없는 까닭(화면 언어). <see cref="WhyNot(CommandDefinition, DockWorkspace, bool)"/> 와 같되 뒤에 있는 화면
    /// (모니터·튜닝 도우미)도 쓸 수 없다고 하고, 결과 그리드 명령은 앞에 있는 객체 상세의 「데이터」 탭(<see cref="FrontPane"/>)에도 쓴다. 실행 취소는 앞에 있는 PL/SQL 탭의
    /// 컴파일을 끊을 수 있다(그 처리기가 그 탭의 컴파일을 끊는다). 쓸 수 있거나 문서와 상관없는 명령이면 null.
    /// </summary>
    /// <param name="command">볼 명령.</param>
    /// <param name="docking">앞에 있는 것을 아는 도킹.</param>
    /// <param name="named">탭을 제목으로 부른다(메뉴의 툴팁). 아니면 종류로 부른다(외부 연결로 나가는 글).</param>
    public static string? WhyNotInFront(CommandDefinition command, DockWorkspace docking, bool named = false) => WhyNot(command, docking, named, frontOnly: true);

    /// <summary>
    /// 외부 연결: <see cref="WhyNotInFront"/> 와 같은 판정을 에이전트가 읽는 꼴로(<see cref="FrontRefusal"/>). 화면 언어와 상관없이 영어이고 탭·문서 이름 없이 종류로 부른다.
    /// 쓸 수 있거나 문서와 상관없는 명령이면 null.
    /// </summary>
    public static FrontRefusal? WhyNotInFrontForAgent(CommandDefinition command, DockWorkspace docking) => ForAgent(RefusalOf(command, docking, frontOnly: true));

    /// <summary>
    /// 앱 안 대화: <see cref="WhyNot(CommandDefinition, DockWorkspace, bool)"/> 와 같은 판정(뒤의 화면은 앞으로 가져온다)을 모델이 읽는 꼴로(<see cref="FrontRefusal"/>).
    /// 화면 언어와 상관없이 영어이고 탭·문서 이름 없이 종류로 부른다. 확인 카드는 화면 언어의 <see cref="WhyNot(CommandDefinition, DockWorkspace, bool)"/> 를 그대로 쓴다.
    /// 쓸 수 있거나 문서와 상관없는 명령이면 null.
    /// </summary>
    public static FrontRefusal? WhyNotForAgent(CommandDefinition command, DockWorkspace docking) => ForAgent(RefusalOf(command, docking, frontOnly: false));

    private static FrontRefusal? ForAgent(Refusal? refusal) => refusal is null ? null : new FrontRefusal(
        refusal.Why switch
        {
            Why.NoResult => FrontRefusal.NoVisibleResultKey,
            Why.NotOpen => FrontRefusal.NotOpenKey,
            Why.CompileRunning => FrontRefusal.CompileRunningKey, // 앞에 있는 것만 볼 때(메뉴·외부 연결)는 나오지 않는다
            _ => FrontRefusal.NotInFrontKey,
        },
        English(refusal.Need),
        KindOf(refusal.Front?.Panel) is not Kinds.None and var front ? English(front) : null,
        (refusal.Need & Kinds.HostTab) != Kinds.None);

    private static string? WhyNot(CommandDefinition command, DockWorkspace docking, bool named, bool frontOnly) =>
        RefusalOf(command, docking, frontOnly) is { } refusal ? Screen(refusal, named) : null;

    /// <summary>쓸 수 없는 까닭의 화면 언어 글. <paramref name="named"/> 면 탭을 제목으로 부른다.</summary>
    private static string Screen(Refusal refusal, bool named) => refusal.Why switch
    {
        Why.NoResult => AssistantCommandText.F(
            AssistantCommandText.NoVisibleResult,
            named ? Short((refusal.Front!.Panel as SqlWorkspaceViewModel)?.ActiveTab?.Title ?? TitleOf(refusal.Front)) : Name(KindOf(refusal.Front!.Panel))),
        Why.CompileRunning => AssistantCommandText.L(AssistantCommandText.CompileRunning),
        Why.NotOpen => AssistantCommandText.F(AssistantCommandText.EditorNotOpen, Name(refusal.Need)),
        _ => AssistantCommandText.F(AssistantCommandText.EditorBehind, Name(refusal.Need), named ? TitleOf(refusal.Bring!) : Name(KindOf(refusal.Bring!.Panel))),
    };

    private static Refusal? RefusalOf(CommandDefinition command, DockWorkspace docking, bool frontOnly)
    {
        if (RuleOf(command) is not { Front: not Kinds.None } rule)
        {
            return null;
        }

        var front = docking.ActiveDocument;
        if (frontOnly && rule.Result && FrontPane(docking) is not null)
        {
            return null;
        }

        if ((rule.Front & KindOf(front?.Panel)) != Kinds.None)
        {
            return rule.Result && VisibleResult(docking) is null ? new Refusal(Why.NoResult, rule.Front, front, null) : null;
        }

        if (command.Id == Cancel && PlsqlTab(front?.Panel) is { IsCompiling: true })
        {
            return frontOnly ? null : new Refusal(Why.CompileRunning, rule.Front, front, null);
        }

        // 여러 개면 마지막에 쓰던 SQL 작업 공간, 없으면 첫 탭.
        var candidates = FrontFirst(docking).Where(d => (rule.Front & KindOf(d.Panel)) != Kinds.None).ToList();
        var bring = candidates.Find(d => ReferenceEquals(d.Panel, SqlEditorHost.Current.ActiveWorkspace)) ?? candidates.FirstOrDefault();
        return bring is null ? new Refusal(Why.NotOpen, rule.Front, front, null)
            : rule.BringsForward && !frontOnly ? null
            : new Refusal(Why.Behind, rule.Front, front, bring);
    }

    /// <summary>쓸 수 없는 까닭의 갈래.</summary>
    private enum Why
    {
        /// <summary>쓰는 문서가 열려 있지만 앞에 없다.</summary>
        Behind,

        /// <summary>쓰는 문서가 하나도 열려 있지 않다.</summary>
        NotOpen,

        /// <summary>쓰는 문서가 앞에 있지만 보이는 조회 결과가 없다.</summary>
        NoResult,

        /// <summary>실행 취소인데 앞에 있는 PL/SQL 탭이 컴파일 중이다(앱 안 대화만).</summary>
        CompileRunning,
    }

    /// <summary>쓸 수 없는 까닭과 그 재료: 명령이 쓰는 것, 앞에 있는 문서, 앞으로 가져올 문서(<see cref="Why.Behind"/> 일 때).</summary>
    private sealed record Refusal(Why Why, Kinds Need, PanelDocument? Front, PanelDocument? Bring);

    /// <summary>
    /// 명령의 모니터는 열려 있는데 접속이 없으면 그렇다고 하는 까닭. 아니면 null. 메뉴의 이유는 이때도 「탭을 열어야 쓸 수 있습니다」 이고, 세션 모니터와
    /// SQL 모니터의 명령을 가리지 않는다. 앱은 떼어 낸 모니터의 세션을 닫고, 다시 붙여도 멈춘 채다: 다른 모니터가 돌고 있어 키가 켜져 있어도 멈춘 것에 실행하면 아무 일이 없다.
    /// <see cref="WhyNot"/> 이 null 일 때 부른다.
    /// </summary>
    public static string? WhyNotConnected(CommandDefinition command, IContextKeys keys, DockWorkspace docking)
    {
        if (RuleOf(command) is not { } rule || !ConnectedKeys.TryGetValue(rule.Front, out var key))
        {
            return null;
        }

        var screen = FrontFirst(docking).FirstOrDefault(d => (rule.Front & KindOf(d.Panel)) != Kinds.None);
        var detached = screen is not null && !docking.Documents.Contains(screen);
        var stopped = screen is not null && !IsConnected(screen.Panel)
            && (detached || FrontFirst(docking).Any(d => (rule.Front & KindOf(d.Panel)) != Kinds.None && IsConnected(d.Panel))); // 키는 다른 모니터의 것이다
        return keys.Evaluate(key) && (!stopped || command.Id is "oranda.monitor.toggleDelta" or LockMonitorCommands.ShowHistory) // 이 둘은 화면만 바꾼다
            ? null
            : AssistantCommandText.F(detached ? AssistantCommandText.ScreenDetached : AssistantCommandText.ScreenNotConnected, Name(rule.Front));
    }

    private static bool IsConnected(object panel) => panel is SessionMonitorViewModel { IsOpen: true } or LockMonitorViewModel { IsOpen: true } or SqlMonitorViewModel { IsOpen: true };

    /// <summary>모니터가 접속해 있을 때만 켜지는 키.</summary>
    private static readonly Dictionary<Kinds, string> ConnectedKeys = new()
    {
        [Kinds.SessionMonitor] = "monitorSessionOpen",
        [Kinds.LockMonitor] = "lockMonitorOpen",
        [Kinds.SqlMonitor] = "monitorSqlOpen",
    };

    /// <summary>열린 문서 전부: 앞에 있는 것, 도킹된 것, 떼어 낸 창의 것 차례.</summary>
    public static IEnumerable<PanelDocument> FrontFirst(DockWorkspace docking)
    {
        var open = docking.Documents.Concat(docking.FloatingDocuments());
        return docking.ActiveDocument is { } front ? open.Prepend(front).Distinct() : open;
    }

    /// <summary>앞에 있는 문서와 그 결과에 포커스가 있는 것처럼 답하는 문맥 키. 문서의 포커스 키와 결과 그리드의 키만 바꾸고 나머지는 <paramref name="inner"/> 그대로다.</summary>
    public static IContextKeys Keys(IContextKeys inner, DockWorkspace docking) => new DocumentKeys(inner, docking, () => VisibleResult(docking)?.Pane);

    /// <summary>메뉴·외부 연결의 <see cref="Keys"/>: 결과 그리드의 키는 <see cref="FrontPane"/> 의 것이다.</summary>
    public static IContextKeys FrontKeys(IContextKeys inner, DockWorkspace docking) => new DocumentKeys(inner, docking, () => FrontPane(docking));

    /// <summary>처리기가 <see cref="Keys"/> 로 받은 키에 남긴 되지 않은 까닭(화면 언어). 없으면 null.</summary>
    public static string? NotDoneReason(IContextKeys keys) => keys is DocumentKeys { NotDoneReason: { } reason } ? AssistantCommandText.L(reason) : null;

    /// <summary>처리기가 <see cref="NotDoneReason"/> 를 실패로 남겼다(실행했지만 서버 오류).</summary>
    public static bool HasFailed(IContextKeys keys) => keys is DocumentKeys { HasFailed: true };

    /// <summary>
    /// 실행하기 바로 전에 처리기가 볼 대상을 앞에 있는 것으로 맞춘다: 활성 SQL 작업 공간·활성 PL/SQL 탭, 결과 그리드 명령이면 활성 그리드와 그 편집 세션.
    /// 쓰는 도구 창(결과·스키마 브라우저)이 닫혀 있거나 다른 창 뒤에 있으면 보이고, 하나만 열리는 화면(<see cref="Kinds.Screens"/>)이 뒤에 있으면 앞으로 가져온다.
    /// <see cref="WhyNot"/> 이 null 일 때 부른다.
    /// </summary>
    public static void Align(CommandDefinition command, DockWorkspace docking)
    {
        var rule = RuleOf(command);
        if (rule is { BringsForward: true } && FrontFirst(docking).FirstOrDefault(d => (rule.Front & KindOf(d.Panel)) != Kinds.None) is { } screen
            && !ReferenceEquals(screen, docking.ActiveDocument))
        {
            docking.Activate(screen);
        }

        MenuControls.AlignEditorTarget(docking);
        if (PlsqlTab(docking.ActiveDocument?.Panel) is { } tab && !ReferenceEquals(PlsqlEditorViewModel.Active, tab))
        {
            PlsqlEditorViewModel.Active = tab;
        }

        if (rule?.Tool is { } tool)
        {
            docking.ShowTool(tool);
        }

        if (rule is { Result: true } && VisibleResult(docking)?.Pane is { } pane)
        {
            AimAt(pane);
        }
    }

    /// <summary>
    /// 메뉴·외부 연결: 실행하기 바로 전에 처리기가 볼 대상을 앞에 있는 것으로 맞춘다(활성 SQL 작업 공간·활성 PL/SQL 탭, 결과 그리드 명령이면 <see cref="FrontPane"/> 의 그리드).
    /// <see cref="Align"/> 과 달리 화면을 앞으로 가져오거나 도구 창을 열지 않는다. <see cref="WhyNotInFront"/> 이 null 일 때 부른다.
    /// </summary>
    public static void AlignInFront(CommandDefinition command, DockWorkspace docking)
    {
        MenuControls.AlignEditorTarget(docking);
        if (PlsqlTab(docking.ActiveDocument?.Panel) is { } tab && !ReferenceEquals(PlsqlEditorViewModel.Active, tab))
        {
            PlsqlEditorViewModel.Active = tab;
        }

        if (RuleOf(command) is { Result: true } && FrontPane(docking) is { } pane)
        {
            AimAt(pane);
        }
    }

    /// <summary>결과 그리드 명령의 대상을 이 결과로 둔다.</summary>
    private static void AimAt(SqlResultPaneViewModel pane)
    {
        if (pane.Model is not { } grid)
        {
            return;
        }

        ResultGridCommands.Active = grid;
        GridEditCommands.Active = GridEditBinding.Of(grid); // 값 보기가 이 세션의 접속으로 읽는다

        // 사용자가 그 그리드를 누른 것과 같다: 뒤이어 메뉴를 열어도 조건과 대상이 같은 결과를 가리킨다.
        foreach (var (key, value) in GridContextKeys.Of(grid, pane))
        {
            ContextKeyService.Shared?.Set(key, value);
        }
    }

    /// <summary>
    /// <see cref="Align"/> 이 보인 스키마 브라우저를 처리기가 찾고 화면이 부탁을 받을 때까지 잠깐 기다린다. 사이드바로 접어 둔 창처럼 처리기가 찾지 못하면 거짓
    /// (그대로 실행하면 처리기는 조용히 끝난다). 다른 명령은 늘 참.
    /// </summary>
    public static async Task<bool> IsToolReadyAsync(CommandDefinition command, IServiceProvider services)
    {
        if (RuleOf(command)?.Tool != SchemaBrowserPanel)
        {
            return true;
        }

        var started = Stopwatch.GetTimestamp();
        while (ObjectDetailCommandHandler.FindSchemaBrowser(services) is not { IsOnScreen: true })
        {
            if (Stopwatch.GetElapsedTime(started) > ToolWait)
            {
                return false;
            }

            await Task.Delay(25, CancellationToken.None).ConfigureAwait(true);
        }

        return true;
    }

    private static readonly TimeSpan ToolWait = TimeSpan.FromSeconds(1);

    private static Rule? RuleOf(CommandDefinition command)
    {
        if (Rules.TryGetValue(command.Id, out var listed))
        {
            return listed;
        }

        var keys = Words().Matches(command.When + " " + command.Enablement).Select(m => m.Value).ToList();
        foreach (var (start, rule) in Conditions)
        {
            if (keys.Exists(k => k.StartsWith(start, StringComparison.Ordinal)))
            {
                return rule;
            }
        }

        for (var dot = command.Id.LastIndexOf('.'); dot > 0; dot = command.Id.LastIndexOf('.', dot - 1))
        {
            if (Rules.TryGetValue(command.Id[..(dot + 1)], out var area))
            {
                return area;
            }
        }

        return null;
    }

    private static Kinds KindOf(object? panel) => panel switch
    {
        SqlWorkspaceViewModel { MyBatis: not null } => Kinds.MyBatis,
        SqlWorkspaceViewModel => Kinds.Sql,
        SessionMonitorViewModel => Kinds.SessionMonitor,
        LockMonitorViewModel => Kinds.LockMonitor,
        SqlMonitorViewModel => Kinds.SqlMonitor,
        TuningAssistantViewModel => Kinds.TuningAssistant,
        TableStatsViewModel => Kinds.TableStats,
        _ => PlsqlTab(panel) is null ? Kinds.None : Kinds.Plsql,
    };

    /// <summary>화면 언어의 탭 종류. 둘 이상이면 가운뎃점으로 잇는다.</summary>
    private static string Name(Kinds kinds) => kinds is Kinds.AnyEditor or Kinds.MyBatis
        ? AssistantCommandText.L(kinds == Kinds.MyBatis ? AssistantCommandText.MyBatisEditor : AssistantCommandText.AnyEditor)
        : string.Join('·', Names.Where(n => (kinds & n.Kinds) != Kinds.None).Select(n => AssistantCommandText.L(n.Text)));

    private static readonly (Kinds Kinds, string Text)[] Names =
    [
        (Kinds.HostTab, AssistantCommandText.SqlEditor),
        (Kinds.Plsql, AssistantCommandText.PlsqlEditor),
        (Kinds.SessionMonitor, AssistantCommandText.SessionMonitor),
        (Kinds.LockMonitor, AssistantCommandText.LockMonitor),
        (Kinds.SqlMonitor, AssistantCommandText.SqlMonitor),
        (Kinds.TuningAssistant, AssistantCommandText.TuningAssistant),
        (Kinds.TableStats, AssistantCommandText.TableStats),
    ];

    /// <summary>에이전트가 읽는 탭 종류(영어, 화면 언어와 상관없다). 둘 이상이면 「, 」 와 「 or 」 로 잇는다.</summary>
    private static string English(Kinds kinds)
    {
        if (kinds is Kinds.AnyEditor or Kinds.MyBatis)
        {
            return kinds == Kinds.MyBatis ? "MyBatis editor" : "SQL or PL/SQL editor";
        }

        var names = EnglishNames.Where(n => (kinds & n.Kinds) != Kinds.None).Select(n => n.Text).ToList();
        return names.Count <= 1 ? string.Concat(names) : string.Join(", ", names[..^1]) + " or " + names[^1];
    }

    private static readonly (Kinds Kinds, string Text)[] EnglishNames =
    [
        (Kinds.HostTab, "SQL editor"),
        (Kinds.Plsql, "PL/SQL editor"),
        (Kinds.SessionMonitor, "session monitor"),
        (Kinds.LockMonitor, "lock monitor"),
        (Kinds.SqlMonitor, "SQL monitor"),
        (Kinds.TuningAssistant, "tuning assistant"),
        (Kinds.TableStats, "table statistics"),
    ];

    private static PlsqlEditorViewModel? PlsqlTab(object? panel) => panel switch
    {
        PlsqlEditorViewModel tab => tab,
        PlsqlWorkspaceViewModel workspace => workspace.ActiveTab,
        _ => null,
    };

    [GeneratedRegex(@"\w+", RegexOptions.CultureInvariant)]
    private static partial Regex Words();

    // 거절 글은 관문이 300자에서 자른다.
    private static string Short(string title) => title.Length <= 60 ? title : title[..59] + "…";

    private sealed class DocumentKeys(IContextKeys inner, DockWorkspace docking, Func<SqlResultPaneViewModel?> pane) : IContextKeys, IFocusSlotSource, INotDoneListener
    {
        public string? NotDoneReason { get; private set; }

        public bool HasFailed { get; private set; }

        // 감싼 키도 듣는 쪽이면 같이 알린다: 바깥 run_command 는 앞에 있는 것으로 보는 이 키(FrontKeys)로 감싸 처리기에 넘기므로, 까닭이 이 키에서 멈추면 「했다」 고 답한다.
        public void NotDone(string reason)
        {
            (NotDoneReason, HasFailed) = (reason, false);
            (inner as INotDoneListener)?.NotDone(reason);
        }

        public void Failed(string reason)
        {
            (NotDoneReason, HasFailed) = (reason, true);
            (inner as INotDoneListener)?.Failed(reason);
        }

        private Kinds Front => KindOf(docking.ActiveDocument?.Panel);

        /// <summary>앞에 있는 화면의 포커스 자리. 앞서 쓰던 자리가 그 화면의 것이거나 열려 있는 스키마 브라우저면 그대로 둔다.</summary>
        public string? FocusSlot => ((inner as IFocusSlotSource)?.FocusSlot, Front) switch
        {
            ("schema", _) when docking.IsToolVisible(SchemaBrowserPanel) => "schema",
            ("sqlGrid", Kinds.Sql or Kinds.MyBatis) => "sqlGrid",
            (_, Kinds.Sql) => "sqlText",
            (_, Kinds.MyBatis) => "mybatisText",
            (_, Kinds.Plsql) => "plsql",
            (_, Kinds.SessionMonitor or Kinds.SqlMonitor) => "monitor",
            (_, Kinds.LockMonitor) => "lockMonitor",
            _ => null,
        };

        public bool Evaluate(string? expression) => ContextKeyReasons.Evaluate(expression, Get, malformed: false);

        private bool Get(string name) => name switch
        {
            "plsqlEditorFocus" or "plsqlDocActive" => Front == Kinds.Plsql,
            "sqlEditorFocus" or "sqlDocFocus" => Front == Kinds.Sql,
            "mybatisDocFocus" => Front == Kinds.MyBatis,
            "editorFocus" => (Front & Kinds.AnyEditor) != Kinds.None,
            _ => GridContextKeys.Read(name, pane()) ?? inner.Evaluate(name),
        };
    }
}

/// <summary>
/// 에이전트에게 돌려줄 「앞에 없다」 까닭: 외부 연결(<see cref="AssistantVisibleDocument.WhyNotInFrontForAgent"/>)과 앱 안 대화(<see cref="AssistantVisibleDocument.WhyNotForAgent"/>).
/// 모델이 읽는 글이라 화면 언어와 상관없이 영어이고, 탭·문서·작업 공간의 이름은 없다. 사람이 보는 메뉴의 까닭과 확인 카드의 알림은 화면 언어 그대로다.
/// </summary>
/// <param name="Key">기계가 읽는 까닭: <see cref="NotInFrontKey"/>·<see cref="NotOpenKey"/>·<see cref="NoVisibleResultKey"/>·<see cref="CompileRunningKey"/>.</param>
/// <param name="Need">명령이 쓰는 것(예: <c>SQL editor</c>, 여럿이면 <c>or</c> 로 잇는다).</param>
/// <param name="Front">앞에 있는 것. 명령표가 모르는 문서(객체 상세 등)이거나 문서가 없으면 null.</param>
/// <param name="SqlTab">명령이 SQL 탭에 쓴다: 외부 연결의 <c>run_command</c> 에 <c>tab</c> 을 주면 그 탭을 앞으로 가져와 쓴다.</param>
internal sealed record FrontRefusal(string Key, string Need, string? Front, bool SqlTab)
{
    /// <summary>쓰는 것이 열려 있지만 다른 것 뒤에 있다.</summary>
    public const string NotInFrontKey = "not_in_front";

    /// <summary>쓰는 것이 하나도 열려 있지 않다.</summary>
    public const string NotOpenKey = "not_open";

    /// <summary>쓰는 것이 앞에 있지만 보이는 조회 결과가 없다(결과 그리드 명령).</summary>
    public const string NoVisibleResultKey = "no_visible_result";

    /// <summary>실행 취소인데 앞에 있는 PL/SQL 탭이 컴파일 중이다(앱 안 대화만: 메뉴·외부 연결의 실행 취소는 그 컴파일을 끊는다).</summary>
    public const string CompileRunningKey = "compile_running";

    /// <summary>
    /// 에이전트가 읽는 한 문장(영어, 게이트가 자르는 300자 안). 끝에 <c>(reason: 키)</c> 를 붙인다.
    /// </summary>
    /// <param name="tabArgument">도구에 SQL 탭을 고르는 <c>tab</c> 인자가 있다(외부 연결의 <c>run_command</c>). 앱 안 대화의 도구에는 없다.</param>
    public string Explain(bool tabArgument)
    {
        if (Key == CompileRunningKey)
        {
            return "Not run: the " + (Front ?? "PL/SQL editor") + " in front is compiling, and this command does not stop it."
                + " Ask the user to press Cancel Compile on that tab. (reason: " + Key + ")";
        }

        var what = Key switch
        {
            NotOpenKey => $"no {Need} is open. Ask the user to open one.",
            NoVisibleResultKey => $"the {Front ?? Need} in front shows no query result. Run a query or select a result tab first.",
            _ => $"the {Need} is not in front ({(Front is { } front ? "the " + front : "something else")} is)."
                + (SqlTab && tabArgument ? " Pass tab to bring a SQL tab forward first, or ask the user to bring the right screen forward." : " Ask the user to bring it forward."),
        };
        return "Not run: the command works only on what is in front in the app, and " + what + " (reason: " + Key + ")";
    }
}
