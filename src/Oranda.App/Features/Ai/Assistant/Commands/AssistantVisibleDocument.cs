using System;
using System.Collections.Generic;
using System.Linq;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.App.Shell.Docking;
using Oranda.App.Shell.Menus;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant.Commands;

/// <summary>
/// 대화에서 부른 명령을 눈에 보이는 문서(도킹의 활성 문서)에 맞춘다(설계 2026-12-16 ai-menu-help §3.3).
/// <para>
/// 명령 처리기는 두 가지로 대상을 고른다. <c>plsqlEditorFocus</c> 가 참이면 활성 PL/SQL 탭, 아니면 편집기 호스트의 활성 SQL 탭이다.
/// 그런데 대화 입력 칸은 이름 붙은 포커스 자리가 아니라서 그 키는 마지막 화면의 값으로 남고, SQL 탭은 다른 문서 뒤에 가려져도 활성이다.
/// 그래서 포커스 키는 앞에 있는 문서로 바꿔 주고(<see cref="Keys"/>), 앞에 있는 문서에 쓸 수 없는 명령은 실행하지 않는다(<see cref="WhyNot"/>).
/// </para>
/// 단축키·메뉴·외부 연결은 이 규칙을 쓰지 않는다. UI 스레드에서 부른다.
/// </summary>
internal static class AssistantVisibleDocument
{
    [Flags]
    private enum Kinds
    {
        /// <summary>편집기가 아닌 문서(모니터·객체 상세 등)이거나 문서가 없다.</summary>
        None = 0,
        Sql = 1,
        MyBatis = 2,
        Plsql = 4,

        /// <summary>편집기 호스트(<see cref="SqlEditorHost"/>)가 가진 탭.</summary>
        HostTab = Sql | MyBatis,
        AnyEditor = HostTab | Plsql,
    }

    /// <summary>
    /// 앞에 있어야 하는 문서가 정해진 명령의 유일한 목록. 점으로 끝나는 것은 앞부분이 같은 명령 전부이고, 온전한 id 가 먼저다. 여기 없으면 조건이 없다.
    /// 처리기가 <c>SqlEditorHost.Active</c>·<c>ActiveWorkspace</c>(또는 그것을 읽는 <c>IEditorContext</c>)만 보는 명령은 <see cref="Kinds.HostTab"/> 이다.
    /// </summary>
    private static readonly Dictionary<string, Kinds> WorksOn = new(StringComparer.Ordinal)
    {
        ["oranda.edit."] = Kinds.AnyEditor,
        ["oranda.edit.insertSnippet"] = Kinds.HostTab,
        ["oranda.edit.pasteMyBatisLog"] = Kinds.HostTab,
        ["oranda.edit.triggerCompletion"] = Kinds.HostTab, // 편집기에 포커스가 없으면 활성 SQL 탭에서 연다
        ["oranda.edit.parameterHints"] = Kinds.HostTab,
        ["oranda.file.save"] = Kinds.AnyEditor,
        ["oranda.file.saveAs"] = Kinds.AnyEditor,
        ["oranda.file.duplicateTab"] = Kinds.HostTab,
        ["oranda.file.renameTab"] = Kinds.HostTab,
        ["oranda.file.renameWorkspace"] = Kinds.HostTab,
        ["oranda.file.closeWorkspace"] = Kinds.HostTab,
        ["oranda.file.saveWorkspace"] = Kinds.HostTab,
        ["oranda.file.saveWorkspaceFile"] = Kinds.HostTab,
        ["oranda.file.saveWorkspaceFileAs"] = Kinds.HostTab,
        ["oranda.format.document"] = Kinds.HostTab,
        ["oranda.format.statement"] = Kinds.HostTab,
        ["oranda.nav.goToDefinition"] = Kinds.HostTab,
        ["oranda.nav.describeObject"] = Kinds.HostTab,
        ["oranda.nav.findReferences"] = Kinds.HostTab,
        ["oranda.exec.bindVariables"] = Kinds.HostTab,
        ["oranda.exec.pasteBindValues"] = Kinds.HostTab,
        ["oranda.exec.goToError"] = Kinds.HostTab,
        ["oranda.schema.insertName"] = Kinds.HostTab,
        ["oranda.schema.insertSelect"] = Kinds.HostTab,
        ["oranda.schema.insertColumns"] = Kinds.HostTab,
    };

    /// <summary>목록에 온전한 id 로 적힌 명령(시험이 실제 명령인지 본다).</summary>
    internal static IEnumerable<string> ListedIds => WorksOn.Keys.Where(k => !k.EndsWith('.'));

    /// <summary>앞에 있는 문서에 이 명령을 쓸 수 없는 까닭과 앞으로 가져올 탭(화면 언어). 쓸 수 있거나 문서와 상관없는 명령이면 null.</summary>
    /// <param name="id">정식 id.</param>
    public static string? WhyNot(string id, DockWorkspace docking)
    {
        var works = WorksOn.TryGetValue(id, out var exact) ? exact : WorksOn.GetValueOrDefault(id[..(id.LastIndexOf('.') + 1)]);
        if (works == Kinds.None || (works & KindOf(docking.ActiveDocument?.Panel)) != Kinds.None)
        {
            return null;
        }

        var where = AssistantCommandText.L(works == Kinds.HostTab ? AssistantCommandText.SqlEditor : AssistantCommandText.AnyEditor);

        // 여러 개면 마지막에 쓰던 SQL 작업 공간, 없으면 첫 탭.
        var candidates = docking.Documents.Where(d => (works & KindOf(d.Panel)) != Kinds.None).ToList();
        var bring = candidates.Find(d => ReferenceEquals(d.Panel, SqlEditorHost.Current.ActiveWorkspace)) ?? candidates.FirstOrDefault();
        return bring is null
            ? AssistantCommandText.F(AssistantCommandText.EditorNotOpen, where)
            : AssistantCommandText.F(AssistantCommandText.EditorBehind, where, Short(bring.Title));
    }

    /// <summary>앞에 있는 문서에 포커스가 있는 것처럼 답하는 문맥 키. 문서의 포커스 키만 바꾸고 나머지는 <paramref name="inner"/> 그대로다.</summary>
    public static IContextKeys Keys(IContextKeys inner, DockWorkspace docking) => new DocumentKeys(inner, () => KindOf(docking.ActiveDocument?.Panel));

    /// <summary>처리기가 보는 활성 SQL 작업 공간·활성 PL/SQL 탭을 앞에 있는 문서로 맞춘다. 앞에 있는 문서가 편집기가 아니면 그대로 둔다.</summary>
    public static void Align(DockWorkspace docking)
    {
        MenuControls.AlignEditorTarget(docking);
        if (PlsqlTab(docking.ActiveDocument?.Panel) is { } tab && !ReferenceEquals(PlsqlEditorViewModel.Active, tab))
        {
            PlsqlEditorViewModel.Active = tab;
        }
    }

    private static Kinds KindOf(object? panel) => panel switch
    {
        SqlWorkspaceViewModel { MyBatis: not null } => Kinds.MyBatis,
        SqlWorkspaceViewModel => Kinds.Sql,
        _ => PlsqlTab(panel) is null ? Kinds.None : Kinds.Plsql,
    };

    private static PlsqlEditorViewModel? PlsqlTab(object? panel) => panel switch
    {
        PlsqlEditorViewModel tab => tab,
        PlsqlWorkspaceViewModel workspace => workspace.ActiveTab,
        _ => null,
    };

    // 거절 글은 관문이 300자에서 자른다.
    private static string Short(string title) => title.Length <= 60 ? title : title[..59] + "…";

    private sealed class DocumentKeys(IContextKeys inner, Func<Kinds> front) : IContextKeys
    {
        public bool Evaluate(string? expression) => ContextKeyReasons.Evaluate(expression, Get, malformed: false);

        private bool Get(string name) => name switch
        {
            "plsqlEditorFocus" or "plsqlDocActive" => front() == Kinds.Plsql,
            "sqlEditorFocus" or "sqlDocFocus" => front() == Kinds.Sql,
            "mybatisDocFocus" => front() == Kinds.MyBatis,
            "editorFocus" => front() != Kinds.None,
            _ => inner.Evaluate(name),
        };
    }
}
