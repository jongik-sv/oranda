using System.IO;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>
/// 「위키에 등록…」 뒤의 일(설계 2026-12-15 §3). 이 판은 업무 준비(<see cref="EnsureAreaAsync"/>)만 한다:
/// 접속의 업무가 쓸 수 있으면 그것, 아니면 SQL 위키 준비 창을 띄워 고른 업무·위키 항목을 설정에 저장한다.
/// 설정은 <see cref="SettingsService"/> 로만 바꾼다(파일의 다른 섹션은 건드리지 않는다).
/// </summary>
[OrandaService(typeof(WikiRegisterFlow))]
public sealed class WikiRegisterFlow
{
    private readonly SettingsService _settings;
    private readonly IWikiRegisterDialogs _dialogs;
    private readonly IWikiFolderScanner _scanner;

    public WikiRegisterFlow(SettingsService settings, IWikiRegisterDialogs dialogs, IWikiFolderScanner scanner)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(dialogs);
        ArgumentNullException.ThrowIfNull(scanner);
        _settings = settings;
        _dialogs = dialogs;
        _scanner = scanner;
    }

    /// <summary>지금 설정의 위키 섹션.</summary>
    public AiWikiSettings Current => _settings.Current.Ai.Wiki;

    /// <summary>
    /// 이 접속의 업무. <see cref="AiWikiSettings.AreaFor"/> 가 있고 그 홈의 SQL 위키가 쓸 수 있으면(<see cref="SqlWikiHomeState.Ready"/>) 창 없이 그것.
    /// 아니면 준비 창을 띄우고, 결과를 <see cref="AiWikiSettings.WithArea"/> + (「이 접속의 기본 업무로 쓰기」 면) <see cref="AiWikiSettings.WithAreaFor"/> 로 저장하며
    /// 그 SQL 위키를 위키 항목(「&lt;업무&gt; · SQL」)으로 더한다. 취소하면 null.
    /// </summary>
    public async Task<SqlWikiArea?> EnsureAreaAsync(Guid? connectionId, string? connectionName, string db, CancellationToken ct)
    {
        if (Current.AreaFor(connectionId) is { } known && SqlWikiLayout.Probe(known.Home) == SqlWikiHomeState.Ready)
        {
            return known;
        }

        var result = await _dialogs.SetupAsync(new SqlWikiSetupRequest(connectionId, connectionName, db), ct).ConfigureAwait(true);
        if (result is null)
        {
            return null;
        }

        await SaveAsync(result, connectionId, ct).ConfigureAwait(true);
        return result.Area;
    }

    private async Task SaveAsync(SqlWikiSetupResult result, Guid? connectionId, CancellationToken ct)
    {
        var area = result.Area;
        var scan = await Task.Run(() => _scanner.Scan(area.SqlFolder), ct).ConfigureAwait(true);
        var method = Method(scan, result.QuestionMode);
        var hash = method is { } m && result.Consented && m.Mode == result.QuestionMode ? WikiConsent.Fingerprint(scan.Folder, m.Mode, m.Skill, null) : null;

        await UpdateWikiAsync(wiki =>
        {
            var next = wiki.WithArea(area);
            if (result.DefaultForConnection)
            {
                next = next.WithAreaFor(connectionId, area.Id);
            }

            if (method is not { } chosen)
            {
                return next; // 질문에 쓸 스킬도 index.md 도 없다(사용자가 지운 등): 업무만 저장한다
            }

            var agent = chosen.Skill?.Agent ?? WikiAgentKind.ClaudeCode;
            var existing = next.Entries.FirstOrDefault(e => WikiNames.SameMethod(e, scan.Folder, chosen.Mode, chosen.Skill?.Name, agent, null));
            if (existing is not null)
            {
                return hash is null ? next : next with { Entries = [.. next.Entries.Select(e => e.Id == existing.Id ? e with { ConsentHash = hash } : e)] };
            }

            var name = WikiNames.Unique(area.Name + " · SQL", next.Entries, null);
            var entry = new AiWikiEntry(Guid.NewGuid(), name, scan.Folder, chosen.Mode, chosen.Skill?.Name, agent, hash);
            return next with { Entries = [.. next.Entries, entry] };
        }, ct).ConfigureAwait(true);
    }

    /// <summary>고른 방식으로 쓸 것: ① 이면 Claude Code 의 <c>sql</c> 스킬(없으면 ②), ② 면 맨 위 index.md. 둘 다 없으면 null.</summary>
    private static (WikiMode Mode, WikiSkill? Skill)? Method(WikiFolderScan scan, WikiMode wanted)
    {
        var skill = scan.Skills.FirstOrDefault(s => s.Agent == WikiAgentKind.ClaudeCode && string.Equals(s.Name, "sql", StringComparison.Ordinal));
        if (wanted == WikiMode.Skill && skill is not null)
        {
            return (WikiMode.Skill, skill);
        }

        return scan.FindIndex(null) is not null ? (WikiMode.Index, null) : skill is not null ? (WikiMode.Skill, skill) : null;
    }

    /// <summary>설정의 위키 섹션을 바꿔 저장한다. 다른 앱 창이 저장한 AI 설정을 덮지 않게 먼저 파일의 <c>ai</c> 섹션을 다시 읽는다(못 읽으면 메모리 값으로).</summary>
    private async Task UpdateWikiAsync(Func<AiWikiSettings, AiWikiSettings> change, CancellationToken ct)
    {
        try
        {
            await _settings.ReloadAiAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("업무 저장 전 AI 설정을 다시 읽지 못했습니다: {0}", ex.GetType().Name);
        }

        await _settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = change(s.Ai.Wiki) } }, ct).ConfigureAwait(true);
    }
}
