using System.IO;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>업무 준비: SQL 위키 준비 창을 띄우고 고른 업무를 설정에 저장한다.</summary>
public sealed partial class WikiRegisterFlow
{
    /// <summary>폴더로 새 위키를 만든 뒤 자동 등록 창에서 읽을 것.</summary>
    private sealed record ImportRequest(SqlWikiArea Area, string Folder);

    /// <summary>등록 창의 「업무 추가…」: 준비 창을 띄우고 고른 업무를 설정에 저장한다. 원본 SQL 폴더를 골랐으면 같이 돌려준다.</summary>
    private async Task<(SqlWikiArea? Area, string? Folder)> AddAreaAsync(WikiRegisterSource source, CancellationToken ct)
    {
        var result = await SetupAsync(new SqlWikiSetupRequest(source.ConnectionId, source.ConnectionName, source.Db), ct).ConfigureAwait(true);
        if (result is null)
        {
            return (null, null);
        }

        await SaveAsync(result, source.ConnectionId, ct).ConfigureAwait(true);
        return (result.Area, result.SourceFolder);
    }

    /// <summary>준비 창을 띄운다. 「주 위키에서 채우기」 를 이어 주고, AI 허용이 「끔」 인 접속이면 원본 SQL 폴더를 고르지 못하게 한다.</summary>
    private async Task<SqlWikiSetupResult?> SetupAsync(SqlWikiSetupRequest request, CancellationToken ct)
    {
        var (profile, _) = await ProfileAsync(request.ConnectionId, ct).ConfigureAwait(true);
        return await _dialogs.SetupAsync(
            request with
            {
                SourceBlocked = WikiAiGate.AccessOff(profile) ? WikiText.L(RegisterText.AccessOffBlocked) : null,
                FillBlocked = _runner is null || _consent is null ? WikiText.L(WikiText.OnlyClaudeCode) : WikiAttachFlow.BlockedReason(_settings.Current.Ai, ""),
                FillFromMain = FillSetupAsync,
            },
            ct).ConfigureAwait(true);
    }

    /// <summary>
    /// 준비 창 2쪽 「주 위키에서 채우기」(설계 2026-12-16): 고른 주 위키의 사용 확인을 받고, 그 폴더에서 읽기 전용으로 AI 를 한 번 돌려 모듈·업무 규칙·DB 를 받는다.
    /// 주 위키에 <c>modules</c> 가 든 <c>oranda-wiki.json</c> 이 있으면 그 모듈을 앞에 둔다(AI 가 실패해도 쓴다). SQL 은 보내지 않는다.
    /// </summary>
    private async Task<SqlSetupFill> FillSetupAsync(Guid wikiId, SqlSetupInput input, CancellationToken ct)
    {
        if (Current.Entries.FirstOrDefault(e => e.Id == wikiId) is not { } entry || !Directory.Exists(entry.Folder))
        {
            return new SqlSetupFill(null, WikiText.L(SetupText.FillNoFolder));
        }

        if (!AiOn || _runner is not { } runner || _consent is null)
        {
            return new SqlSetupFill(null, WikiText.L(WikiText.OnlyClaudeCode));
        }

        if (!await _consent.EnsureConsentAsync(entry, ct).ConfigureAwait(true))
        {
            return new SqlSetupFill(null, WikiText.L(SetupText.FillRefused));
        }

        var modules = await Task.Run(() => ConfigModules(entry.Folder), ct).ConfigureAwait(true);
        var request = new WikiRunRequest(entry.Folder, WikiMode.Index, SqlWikiPrompts.Setup(input), null, TimeSpan.FromSeconds(Current.TimeoutSeconds), WikiAgentKind.ClaudeCode,
            Profile: WikiToolProfile.ReadOnly);
        var (answer, error) = await AskAsync(runner, request, ct).ConfigureAwait(true);
        var read = SqlSetupAnswer.Read(answer);
        if (read is null && modules.Count == 0)
        {
            return new SqlSetupFill(null, error is null ? WikiText.L(RegisterText.FillFailed) : WikiText.F(SetupText.FillError, error));
        }

        return new SqlSetupFill(new SqlSetupResult([.. modules.Concat(read?.Modules ?? []).Distinct(StringComparer.OrdinalIgnoreCase)], read?.Rules ?? [], read?.Db));
    }

    /// <summary>주 위키 폴더(또는 그 안의 <c>SQL</c>)의 <c>oranda-wiki.json</c> 에 적힌 모듈. 없거나 못 읽으면 빈 목록.</summary>
    private static IReadOnlyList<string> ConfigModules(string folder)
    {
        foreach (var path in new[] { Path.Combine(folder, SqlWikiLayout.ConfigFile), Path.Combine(folder, SqlWikiLayout.FolderName, SqlWikiLayout.ConfigFile) })
        {
            try
            {
                if (File.Exists(path) && SqlWikiConfig.Read(File.ReadAllText(path)) is { Modules.Count: > 0 } config)
                {
                    return [.. config.Modules.Where(m => m != SqlWikiLayout.DefaultModule)];
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 못 읽으면 AI 답만 쓴다
            }
        }

        return [];
    }

    /// <summary>
    /// 이 접속의 업무. <see cref="AiWikiSettings.AreaFor"/> 가 있고 그 홈의 SQL 위키가 쓸 수 있으면(<see cref="SqlWikiHomeState.Ready"/>) 창 없이 그것.
    /// 아니면 준비 창을 띄우고, 결과를 <see cref="AiWikiSettings.WithArea"/> + (「이 접속의 기본 업무로 쓰기」 면) <see cref="AiWikiSettings.WithAreaFor"/> 로 저장하며
    /// 그 SQL 위키를 위키 항목(「&lt;업무&gt; · SQL」)으로 더한다. 취소하면 null.
    /// </summary>
    public async Task<SqlWikiArea?> EnsureAreaAsync(Guid? connectionId, string? connectionName, string db, CancellationToken ct) =>
        (await EnsureAreaCoreAsync(connectionId, connectionName, db, ct).ConfigureAwait(true)).Area;

    /// <summary><see cref="EnsureAreaAsync"/> 와 같고, 준비 창에서 고른 원본 SQL 폴더(없으면 null)도 돌려준다.</summary>
    private async Task<(SqlWikiArea? Area, string? Folder)> EnsureAreaCoreAsync(Guid? connectionId, string? connectionName, string db, CancellationToken ct)
    {
        if (Current.AreaFor(connectionId) is { } known && SqlWikiLayout.Probe(known.Home) == SqlWikiHomeState.Ready)
        {
            return (known, null);
        }

        var result = await SetupAsync(new SqlWikiSetupRequest(connectionId, connectionName, db), ct).ConfigureAwait(true);
        if (result is null)
        {
            return (null, null);
        }

        await SaveAsync(result, connectionId, ct).ConfigureAwait(true);
        return (result.Area, result.SourceFolder);
    }

    /// <summary>
    /// 위키 칩 메뉴의 「업무 추가…」: 접속의 업무가 있어도 준비 창(새로 만들기·있던 홈 연결)을 늘 띄우고, <see cref="EnsureAreaAsync"/> 와 같이 저장한 뒤
    /// 그 업무를 이 접속에서 켠다(<see cref="AiWikiSettings.WithAreaOn"/>; 기본 업무가 되었으면 이미 켜져 있다). 취소하면 null.
    /// 「이 접속의 기본 업무로 쓰기」 는 이 접속에 정해 둔 기본 업무(<see cref="AiWikiSettings.ExplicitAreaFor"/>, 칩의 「기본」 줄)가 없을 때만 처음에 켜져 있다(있던 기본 업무를 모르는 사이 바꾸지 않게).
    /// </summary>
    public Task<SqlWikiArea?> AddAreaAsync(Guid? connectionId, CancellationToken ct) => AddAreaAsync(connectionId, null, ct);

    /// <summary>
    /// 같은 일을 원본 SQL 폴더(<paramref name="sourceFolder"/>)를 채운 「새로 만들기」 로 한다(위키가 아닌 폴더를 「위키 붙이기…」 로 골랐을 때, 설계 2026-12-16).
    /// 새로 만들었으면 저장한 뒤 자동 등록 창을 연다(창에서 정한 원본 폴더가 있으면 그 폴더를 읽고, 없으면 빈 창). 있던 위키를 연결했으면 더했다고만 알린다. AI 허용이 「끔」 인 접속이면 폴더로 만들지 않고 까닭을 알린다(쓸 수 없는 위키를 만들지 않게).
    /// </summary>
    public async Task<SqlWikiArea?> AddAreaAsync(Guid? connectionId, string? sourceFolder, CancellationToken ct)
    {
        var (profile, _) = await ProfileAsync(connectionId, ct).ConfigureAwait(true);
        if (sourceFolder is not null && WikiAiGate.AccessOff(profile))
        {
            _dialogs.Message(WikiText.L(RegisterText.AccessOffBlocked), failure: true);
            return null;
        }

        var db = profile?.Dbms == Dbms.Tibero ? "tibero" : "oracle";
        var request = new SqlWikiSetupRequest(connectionId, profile?.Name, db, Current.ExplicitAreaFor(connectionId) is null) { SourceFolder = sourceFolder };
        var result = await SetupAsync(request, ct).ConfigureAwait(true);
        if (result is null)
        {
            return null;
        }

        await SaveAsync(result, connectionId, ct).ConfigureAwait(true);
        await UpdateWikiAsync(wiki => wiki.WithAreaOn(connectionId, result.Area.Id, true), ct).ConfigureAwait(true);
        var blocked = WikiAiGate.AccessOff(profile);
        if (result.SourceFolder is not null || (result.IsNew && !blocked))
        {
            _dialogs.OpenAutoRegister(result.Area, connectionId, result.SourceFolder);
        }
        else
        {
            // 이어서 뜨는 창이 없다: 준비 창이 닫힌 뒤 아무것도 안 보이면 더해졌는지 알 수 없다
            _dialogs.Message(WikiText.F(RegisterText.AreaAdded, result.Area.Name) + ". " + WikiText.L(blocked ? RegisterText.AccessOffBlocked : RegisterText.AreaAddedNext), failure: false);
        }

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
            var next = WithEntry(wiki.WithArea(area));
            return result.DefaultForConnection ? WithDefaultArea(next, connectionId, area) : next; // 위키 항목을 더한 뒤 옮겨야 새 업무의 항목으로 옮긴다
        }, ct).ConfigureAwait(true);

        AiWikiSettings WithEntry(AiWikiSettings next)
        {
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
        }
    }

    /// <summary>
    /// 이 접속의 기본 업무를 <paramref name="area"/> 로 정한 사본(<see cref="AiWikiSettings.WithAreaFor"/>). 칩에서 업무 SQL 위키(「내 SQL 위키만」)를 골라 두었으면
    /// 그것도 새 기본 업무의 위키 항목(<see cref="WikiAiGate.EntryFor"/>)으로 옮긴다: 옛 업무 SQL 위키에서 계속 묻지 않게. 그 항목이 없으면 고른 위키는 그대로 둔다. 주 위키(팀)를 골랐으면 건드리지 않는다.
    /// </summary>
    internal static AiWikiSettings WithDefaultArea(AiWikiSettings wiki, Guid? connectionId, SqlWikiArea area)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(area);
        var next = wiki.WithAreaFor(connectionId, area.Id);
        return next.ActiveFor(connectionId) is { } active && WikiScopePlanner.IsAreaEntry(next, active) && WikiAiGate.EntryFor(next, area) is { } entry
            ? next.WithActive(connectionId, entry.Id)
            : next;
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
