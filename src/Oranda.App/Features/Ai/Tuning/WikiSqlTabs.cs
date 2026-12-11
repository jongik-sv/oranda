using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.Binds;
using Oranda.App.Features.Execution;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Composition;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Language;
using Oranda.Language.Lexing;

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

    /// <summary>탭의 지금 모습(제목·글·접속·값을 정한 바인드). 탭이 닫혔으면 null(설계 결정 13: 직전 위키 탭을 프롬프트에 싣는다).</summary>
    WikiTabSnapshot? Snapshot(Guid tabId);

    /// <summary>
    /// 열린 탭의 「바인드 변수」 목록에 값을 넣는다(<see cref="Open"/> 과 같은 검사·정리, SQL 글은 바꾸지 않는다). 탭을 활성으로 만든다.
    /// 넣은 이름과 넣은 뒤의 값 글을 돌려준다(그 탭 글에 없는 이름·형식에 맞지 않는 값은 넣지 않는다). 탭이 닫혔으면 null.
    /// </summary>
    IReadOnlyList<KeyValuePair<string, string>>? SetBinds(Guid tabId, IReadOnlyDictionary<string, string> binds);
}

/// <summary>위키 탭의 지금 모습.</summary>
/// <param name="Title">탭 제목.</param>
/// <param name="Text">탭의 지금 글(사용자가 고쳤을 수 있다).</param>
/// <param name="ConnectionProfileId">탭의 접속. 없으면 null.</param>
/// <param name="Binds">값을 정한 바인드(미리 채운 줄 빼고, 목록 순서, 이름 → 값 글).</param>
public sealed record WikiTabSnapshot(string Title, string Text, Guid? ConnectionProfileId, IReadOnlyList<KeyValuePair<string, string>> Binds);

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
            _ = FillBind(tab, name, value);
        }

        // 캐럿을 첫 문장의 시작(맨 앞 출처 주석 뒤)에 둔다: 주석 안(0)이면 「문장 실행」·현재 문장이 문장을 찾지 못한다.
        // 글 끝도 문장을 찾지만, 사용자가 탭을 보면 문장 머리에서 시작하는 편이 읽기 쉽다(실행 길은 같다, 시험이 지킨다).
        tab.Select(StatementStart(sql), 0);
        return tab.TabId;
    }

    /// <summary>첫 문장(빈 문장 빼고)의 시작 자리. 문장이 없으면 글 끝.</summary>
    internal static int StatementStart(string sql) =>
        StatementSplitter.Split(sql, SplitOptions.Default).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s.Text)) is { } first ? first.Range.Start : sql.Length;

    public WikiTabSnapshot? Snapshot(Guid tabId)
    {
        if (Find(tabId) is not { } tab)
        {
            return null;
        }

        var binds = tab.Binds.Rows.Where(r => !r.IsSuggested).Select(r => new KeyValuePair<string, string>(r.Name, r.Text)).ToList();
        return new WikiTabSnapshot(tab.Title, tab.Text, tab.ConnectionProfileId, binds);
    }

    public IReadOnlyList<KeyValuePair<string, string>>? SetBinds(Guid tabId, IReadOnlyDictionary<string, string> binds)
    {
        ArgumentNullException.ThrowIfNull(binds);
        if (Find(tabId) is not { } tab)
        {
            return null;
        }

        _host().Active = tab; // 바뀐 값을 바로 보게
        tab.EnsureReferencedBinds(); // 사용자가 고친 글의 바인드 이름도 목록에
        var applied = new List<KeyValuePair<string, string>>();
        foreach (var (name, value) in binds)
        {
            if (FillBind(tab, name, value) is { } row)
            {
                applied.Add(new KeyValuePair<string, string>(row.Name, row.Text));
            }
        }

        return applied;
    }

    private SqlEditorViewModel? Find(Guid tabId)
    {
        try
        {
            return _host().Tabs.FirstOrDefault(t => t.TabId == tabId);
        }
        catch (InvalidOperationException)
        {
            return null; // 편집기가 아직 없다
        }
    }

    /// <summary>
    /// 값 하나를 <c>set_binds</c> 와 같은 검사·정리로 넣는다. 형식에 맞지 않거나 모르는 이름이면 넣지 않는다(그 줄은 미리 채운 줄로 남는다).
    /// 넣었으면 그 줄, 아니면 null.
    /// </summary>
    private static BindVariableRow? FillBind(SqlEditorViewModel tab, string name, string value)
    {
        try
        {
            var plan = ExternalBindFill.Plan(tab, new JsonObject { [name] = value });
            if (plan.Denial is null && ExternalBindFill.Apply(tab, plan) is [var applied])
            {
                return tab.Binds.Find(applied);
            }
        }
        catch (AppToolArgumentException)
        {
            // 이름이 비었다: 넣지 않는다
        }

        return null;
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
