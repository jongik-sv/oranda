using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Ai.Wiki.Register;
using Oranda.App.Features.GridEdit;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>위키 답이 연 탭의 출처: 그때 위키에 한 질문과 탭에 처음 넣은 SQL.</summary>
public sealed record WikiTabOrigin(string Question, string OriginalSql);

/// <summary>
/// 위키 답이 연 SQL 탭을 기억한다(2c 작업 6). 「위키에 등록…」 이 그 탭이면 질문을 채워 <c>source: wiki</c> 로 등록하게 하고,
/// 사용자가 그 탭의 글을 고쳐 실행에 성공하면 탭마다 한 번 등록을 권한다. 메모리에만 두고 저장하지 않는다. 탭이 닫히면 잊는다.
/// 탭을 연 곳(<see cref="HostWikiSqlTabs"/>)과 등록(<see cref="WikiRegisterFlow"/>)이 같은 기억을 보도록 하나만 둔다.
/// </summary>
[OrandaService(typeof(WikiTabOrigins))]
public sealed class WikiTabOrigins
{
    private readonly Dictionary<Guid, Entry> _byTab = [];
    private readonly Lock _gate = new();
    private readonly IWikiRegisterDialogs? _dialogs;
    private SqlEditorHost? _watched;

    /// <param name="dialogs">등록 제안을 알리는 곳(등록 알림과 같은 상태 표시줄 알림). 없으면 상태 표시줄에 바로 띄운다.</param>
    public WikiTabOrigins(IWikiRegisterDialogs? dialogs = null) => _dialogs = dialogs;

    /// <summary>조립 시험용: 알림 창구가 컨테이너에서 들어왔는가.</summary>
    internal bool HasDialogs => _dialogs is not null;

    /// <summary>탭의 출처를 기억한다(같은 탭이면 바꾸고, 등록 제안도 다시 할 수 있게 된다).</summary>
    public void Remember(Guid tabId, WikiTabOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_gate)
        {
            _byTab[tabId] = new Entry(origin);
        }
    }

    /// <summary>탭의 출처. 위키 답이 연 탭이 아니거나 닫혔으면 null.</summary>
    public WikiTabOrigin? For(Guid tabId)
    {
        lock (_gate)
        {
            return _byTab.TryGetValue(tabId, out var entry) ? entry.Origin : null;
        }
    }

    /// <summary>탭을 잊는다.</summary>
    public void Forget(Guid tabId)
    {
        lock (_gate)
        {
            _byTab.Remove(tabId);
        }
    }

    /// <summary>
    /// 편집기 호스트의 탭 닫힘(→ <see cref="Forget"/>)과 실행 성공(→ 고쳐 실행했으면 등록 제안)을 듣는다. 같은 호스트면 다시 붙지 않고,
    /// 호스트가 바뀌었으면 앞 호스트에서 떨어진다.
    /// </summary>
    public void Watch(SqlEditorHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        lock (_gate)
        {
            if (ReferenceEquals(_watched, host))
            {
                return;
            }

            if (_watched is { } old)
            {
                old.TabClosed -= OnTabClosed;
                old.RunSucceeded -= OnRunSucceeded;
            }

            host.TabClosed += OnTabClosed;
            host.RunSucceeded += OnRunSucceeded;
            _watched = host;
        }
    }

    private void OnTabClosed(object? sender, SqlEditorViewModel tab) => Forget(tab.TabId);

    /// <summary>기억한 탭이 실행에 성공했고 지금 글이 처음 SQL 과 다르면(공백 차이는 보지 않는다) 그 탭에 한 번만 등록을 권한다.</summary>
    private void OnRunSucceeded(object? sender, SqlEditorViewModel tab)
    {
        lock (_gate)
        {
            if (!_byTab.TryGetValue(tab.TabId, out var entry) || entry.Suggested
                || string.Equals(Shape(tab.Text), Shape(entry.Origin.OriginalSql), StringComparison.Ordinal))
            {
                return;
            }

            entry.Suggested = true;
        }

        var text = WikiText.L(RegisterText.EditedRunSuggestion);
        if (_dialogs is { } dialogs)
        {
            dialogs.Notify(tab, text, failure: false);
        }
        else
        {
            SaveFeedback.Show(new SaveNotice(text, SaveFeedbackKind.Success));
        }
    }

    /// <summary>견줄 모양: 공백 덩어리를 한 칸으로, 앞뒤 공백은 뗀다.</summary>
    private static string Shape(string sql) => string.Join(' ', sql.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private sealed class Entry(WikiTabOrigin origin)
    {
        public WikiTabOrigin Origin { get; } = origin;

        public bool Suggested { get; set; }
    }
}
