using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.Execution;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Composition;
using Oranda.Core.Ai.Gate;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 위키 답의 SQL 을 새 SQL 탭으로 열고 실행하는 곳(사용자 결정 2026-12-11, 시험이 바꾼다). 앱에서는 <see cref="HostWikiSqlTabs"/>.
/// </summary>
public interface IWikiSqlTabs
{
    /// <summary>
    /// 새 SQL 탭을 열어(활성이 된다) <paramref name="sql"/> 을 넣는다. <paramref name="connectionProfileId"/> 가 있으면 그 접속으로, 없으면 접속 없는 탭.
    /// <paramref name="binds"/>(이름 → 값)는 그 탭의 「바인드 변수」 목록에 넣는다(SQL 글은 바꾸지 않는다). 편집기가 없어 열 수 없으면 null.
    /// </summary>
    Guid? Open(string title, string sql, Guid? connectionProfileId, IReadOnlyDictionary<string, string> binds);

    /// <summary>
    /// 탭을 활성으로 만들고 사용자가 「문장 실행」 을 누른 것과 같은 길로 실행한다(바인드 확인·운영 접속 안전장치·행 한도·결과 격자 그대로).
    /// 실행했으면 true, 탭이 닫혔거나 실행하지 못했으면(취소·접속 안 됨·바인드 값 모자람·오류) false.
    /// </summary>
    Task<bool> RunAsync(Guid tabId, CancellationToken ct);

    /// <summary>탭이 아직 열려 있는가.</summary>
    bool IsOpen(Guid tabId);
}

/// <summary>
/// <see cref="IWikiSqlTabs"/> 의 앱 구현: 새 탭은 <see cref="SqlEditorHost.OpenTextTab"/>(밖의 에이전트 <c>new_tab</c>·AI 인덱스 탭과 같은 길),
/// 실행은 <see cref="ExecutionController.RunAsync"/>(<c>oranda.exec.runStatement</c> 와 같은 길, 「이 행 변경 이력」 의 새 탭 실행과 같다).
/// 바인드 값은 밖의 에이전트 <c>set_binds</c> 와 같은 길(<see cref="ExternalBindFill"/>: 줄 형식에 맞춰 정리해 「바인드 변수」 목록에 넣는다)로 넣고,
/// 값을 받지 못한 이름(또는 형식에 맞지 않아 넣지 못한 값)은 미리 채운 줄로 둔다(실행이 그 이름에서 한 번 멈춰 「바인드 변수」 창에 값을 받는다).
/// </summary>
public sealed class HostWikiSqlTabs(IServiceProvider services) : IWikiSqlTabs
{
    private readonly Func<SqlEditorHost> _host = () => SqlEditorHost.Current;

    /// <summary>다루는 호스트(시험이 바꾼다). 기본 = <see cref="SqlEditorHost.Current"/>.</summary>
    internal Func<SqlEditorHost> HostSource
    {
        init => _host = value ?? throw new ArgumentNullException(nameof(value));
    }

    /// <summary>실행 컨트롤러(시험이 바꾼다). 기본 = 앱 컨테이너의 <see cref="ExecutionCommands.Resolve"/>.</summary>
    internal Func<ExecutionController?> ControllerSource { get; init; } = () => services is ServiceContainer container ? ExecutionCommands.Resolve(container) : null;

    public Guid? Open(string title, string sql, Guid? connectionProfileId, IReadOnlyDictionary<string, string> binds)
    {
        ArgumentNullException.ThrowIfNull(sql);
        ArgumentNullException.ThrowIfNull(binds);
        SqlEditorViewModel tab;
        try
        {
            tab = _host().OpenTextTab(sql, title, connectionProfileId);
        }
        catch (InvalidOperationException)
        {
            return null; // 편집기가 아직 없다
        }

        tab.EnsureReferencedBinds(); // 글의 바인드 이름을 「바인드 변수」 창에 보이게(미리 채운 줄: 값이 없으면 실행이 한 번 멈춘다)
        foreach (var (name, value) in binds)
        {
            FillBind(tab, name, value);
        }

        tab.Select(sql.Length, 0); // 캐럿을 글 끝에(「이 행 변경 이력」 과 같다): 맨 앞 출처 주석 안이 아니라 문장에 있어야 「문장 실행」 이 이 문장을 고른다
        return tab.TabId;
    }

    /// <summary>값 하나를 <c>set_binds</c> 와 같은 검사·정리로 넣는다. 형식에 맞지 않거나 모르는 이름이면 넣지 않는다(그 줄은 미리 채운 줄로 남는다).</summary>
    private static void FillBind(SqlEditorViewModel tab, string name, string value)
    {
        try
        {
            var plan = ExternalBindFill.Plan(tab, new JsonObject { [name] = value });
            if (plan.Denial is null)
            {
                ExternalBindFill.Apply(tab, plan);
            }
        }
        catch (AppToolArgumentException)
        {
            // 이름이 비었다: 넣지 않는다
        }
    }

    public bool IsOpen(Guid tabId)
    {
        try
        {
            return _host().Tabs.Any(t => t.TabId == tabId);
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    public async Task<bool> RunAsync(Guid tabId, CancellationToken ct)
    {
        if (ControllerSource() is not { } controller)
        {
            return false;
        }

        var host = _host();
        if (host.Tabs.FirstOrDefault(t => t.TabId == tabId) is not { } tab)
        {
            return false; // 탭이 닫혔다
        }

        host.Active = tab; // 결과 격자·취소·상태 표시줄이 이 탭을 보게
        return await controller.RunAsync(RunMode.Statement, tab: tab, ct: ct).ConfigureAwait(true);
    }
}
