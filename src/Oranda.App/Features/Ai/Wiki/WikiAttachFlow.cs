using System.IO;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Settings;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 붙이기 한 번의 결과.</summary>
/// <param name="Entry">붙였거나 고친 위키. 붙이지 않았으면 null.</param>
/// <param name="Message">대화 창에 남길 안내(붙일 수 없는 폴더 등). 사용자가 취소했으면 null.</param>
/// <param name="Updated">같은 폴더·방식·스킬·index 파일의 위키가 이미 있어 새로 만들지 않고 그 항목을 고쳤다.</param>
public sealed record WikiAttachResult(AiWikiEntry? Entry, string? Message, bool Updated = false)
{
    public static readonly WikiAttachResult Cancelled = new(null, null);

    /// <summary>위키가 아니지만 SQL 파일(<see cref="SqlSourceScan"/>)이 있는 폴더를 골랐다: 부른 쪽이 이 폴더로 새 위키를 만들지 물을 수 있다. 아니면 null.</summary>
    public string? SqlFolder { get; init; }
}

/// <summary>「참고 위키 추가…」 한 번의 결과.</summary>
/// <param name="Reference">더했거나(같은 폴더면 있던) 참고 위키.</param>
/// <param name="TurnedOn">이 접속에서 켰다. 이미 <see cref="AiWikiSettings.MaxReferencesOn"/> 개가 켜져 있어 더하기만 했으면 false.</param>
public sealed record WikiReferenceAdded(ReferenceWiki Reference, bool TurnedOn);

/// <summary>
/// AI 대화의 위키 칩 뒤의 일(설계 2026-12-10-llm-wiki-connection §4): 폴더 고르기 → 살피기 → 방식 고르기(① 스킬 · ② index.md) → 확인 창 → 설정 <c>ai.wiki</c> 에 저장.
/// 칩 메뉴의 켜기·끄기·방식 바꾸기·이름 바꾸기·지우기와, 보내기 전 다시 확인(<see cref="EnsureConsentAsync"/>)도 여기서 한다.
/// 설정은 <see cref="SettingsService"/> 로만 바꾼다(파일의 다른 섹션은 건드리지 않는다).
/// </summary>
[OrandaService(typeof(WikiAttachFlow))]
public sealed class WikiAttachFlow
{
    /// <summary>① 스킬 방식에 켜는 도구(스킬이 스크립트를 돌리고 임시 파일을 쓴다).</summary>
    public static readonly IReadOnlyList<string> SkillTools = ["Read", "Grep", "Glob", "Bash", "Write"];

    /// <summary>② index.md 방식에 켜는 도구(읽기만).</summary>
    public static readonly IReadOnlyList<string> IndexTools = ["Read", "Grep", "Glob"];

    private readonly IWikiFolderScanner _scanner;
    private readonly SettingsService _settings;
    private readonly IWikiDialogs _dialogs;

    public WikiAttachFlow(IWikiFolderScanner scanner, SettingsService settings, IWikiDialogs dialogs)
    {
        ArgumentNullException.ThrowIfNull(scanner);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(dialogs);
        _scanner = scanner;
        _settings = settings;
        _dialogs = dialogs;
    }

    /// <summary>지금 설정의 위키 섹션.</summary>
    public AiWikiSettings Current => _settings.Current.Ai.Wiki;

    /// <summary>방식에 맞는 도구 목록.</summary>
    public static IReadOnlyList<string> ToolsFor(WikiMode mode) => mode == WikiMode.Skill ? SkillTools : IndexTools;

    /// <summary>
    /// 위키 실행 대상이 될 수 있는 설정인가: 활성 대상이 시스템 CLI 의 Claude Code 일 때만(설계 §7, 1단계). 아니면 까닭(칩 툴팁), 되면 null.
    /// <paramref name="targetLabel"/> 은 지금 대상 이름(모르면 빈 글).
    /// </summary>
    public static string? BlockedReason(AiSettings? settings, string targetLabel)
    {
        if (settings is not null && AiActiveProfile.Find(settings).Kind == AiActiveKind.ClaudeCode)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(targetLabel) ? WikiText.L(WikiText.OnlyClaudeCode) : WikiText.F(WikiText.OnlyClaudeCodeWithTarget, targetLabel);
    }

    /// <summary>
    /// 「위키 붙이기…」·폴더 끌어 놓기. <paramref name="folder"/> 가 null 이면 폴더 고르기 창을 연다.
    /// 살핀 뒤 방식 고르기 창(<see cref="IWikiDialogs.ChooseMethodAsync"/>)을 늘 띄우고(사용자 결정 2026-12-11), 고른 것으로 확인 창을 띄운다.
    /// Claude Code 스킬도 index.md 도 없으면 창 없이 까닭을 돌려준다(SQL 파일이 있는 폴더면 <see cref="WikiAttachResult.SqlFolder"/> 도).
    /// 한 폴더를 여러 방식으로 붙일 수 있다(설계 결정 16): 같은 폴더 + 방식 + 스킬(+ 에이전트) + index 파일의 위키가 이미 있으면 새로 만들지 않고
    /// 그 항목(id)의 이름·확인을 고치고(<see cref="WikiAttachResult.Updated"/>), 아니면 새 항목을 만든다. 고르기 창은 그 폴더의 마지막 항목의 방식으로 미리 고른다.
    /// 이름은 고르기 창의 「이름」(없으면 같은 위키의 지금 이름, 새 위키면 기본 이름)이며 다른 위키와 겹치면 뒤에 번호를 붙인다.
    /// 붙이면 그 위키를 <paramref name="connectionId"/> 접속에서만 켠다(<see cref="AiWikiSettings.WithActive"/>, null = 접속 없음).
    /// </summary>
    public async Task<WikiAttachResult> AttachAsync(string? folder, Guid? connectionId, CancellationToken ct)
    {
        folder ??= await _dialogs.PickFolderAsync(ct).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return WikiAttachResult.Cancelled;
        }

        var scan = await ScanAsync(folder, ct).ConfigureAwait(true);
        if (!scan.HasClaudeSkill && !scan.HasIndex)
        {
            if (scan.Skills.Count > 0)
            {
                return new WikiAttachResult(null, WikiText.L(WikiText.CodexOnly));
            }

            var hasSql = await Task.Run(() => SqlSourceScan.Scan(scan.Folder, ct).Files.Count > 0, ct).ConfigureAwait(true);
            return new WikiAttachResult(null, WikiText.L(WikiText.NothingToAttach) + "\n\n" + WikiText.L(WikiText.SkillHint)) { SqlFolder = hasSql ? scan.Folder : null };
        }

        var entries = Current.Entries;
        var previous = entries.LastOrDefault(e => SameFolder(e.Folder, scan.Folder));
        var request = previous is null
            ? new WikiMethodRequest(scan, Entries: entries)
            : new WikiMethodRequest(scan, previous.Mode, previous.SkillName, previous.IndexPath, Entries: entries);
        if (await _dialogs.ChooseMethodAsync(request, ct).ConfigureAwait(true) is not { } choice)
        {
            return WikiAttachResult.Cancelled;
        }

        if (!await _dialogs.ConfirmAsync(ConsentRequest(scan, choice, null), ct).ConfigureAwait(true))
        {
            return WikiAttachResult.Cancelled;
        }

        AiWikiEntry? saved = null;
        var updated = false;
        await UpdateWikiAsync(wiki =>
        {
            var skill = choice.Mode == WikiMode.Skill ? choice.Skill : null;
            var indexPath = choice.Mode == WikiMode.Index ? choice.IndexPath : null;
            var existing = wiki.Entries.FirstOrDefault(e => WikiNames.SameMethod(e, scan.Folder, choice.Mode, skill?.Name, skill?.Agent ?? WikiAgentKind.ClaudeCode, indexPath));
            var id = existing?.Id ?? Guid.NewGuid();
            var wanted = WikiNames.Clean(choice.Name) ?? existing?.Name ?? WikiNames.Default(scan.Folder, choice.Mode, skill?.Name, indexPath);
            var name = WikiNames.Unique(wanted, wiki.Entries, id); // 창이 떠 있는 사이 다른 창이 같은 이름을 저장했을 때의 안전망
            var entry = Consented(existing ?? new AiWikiEntry(id, name, scan.Folder, choice.Mode, null, WikiAgentKind.ClaudeCode, null), scan.Folder, choice) with { Name = name };
            saved = entry;
            updated = existing is not null;
            return (wiki with { Entries = Replace(wiki.Entries, entry) }).WithActive(connectionId, entry.Id);
        }, ct).ConfigureAwait(true);
        return new WikiAttachResult(saved, null, updated);
    }

    /// <summary>
    /// 보내기 전 확인(설계 §4 3단계·§8). 폴더를 다시 살펴 지문이 <see cref="AiWikiEntry.ConsentHash"/> 와 같으면 묻지 않고 true.
    /// 다르면(SKILL.md 가 바뀜·아직 확인 안 함) 확인 창을 다시 띄우고, 받아들이면 항목을 고쳐 저장한다.
    /// 고른 스킬이나 index 파일이 사라졌으면 까닭과 함께 방식 고르기 창을 다시 띄우고(남은 것 중에서), 고른 것으로 확인 창을 띄운다.
    /// 사용자가 거절·취소하거나 더는 붙일 수 없으면(폴더·Claude Code 스킬·index.md 가 모두 없음) false.
    /// true 이면 항목이 바뀌었을 수 있다(① → ② 등): 실행 전에 <see cref="ActiveFor"/>·<see cref="Current"/> 에서 같은 id 로 다시 읽어 쓴다.
    /// </summary>
    public async Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var current = Current.Entries.FirstOrDefault(e => e.Id == entry.Id) ?? entry;
        var scan = await ScanAsync(current.Folder, ct).ConfigureAwait(true);
        string? gone = null;
        WikiMethodChoice? choice = null;
        if (current.Mode == WikiMode.Skill)
        {
            var skill = scan.Skills.FirstOrDefault(s => s.Agent == current.Agent && string.Equals(s.Name, current.SkillName, StringComparison.Ordinal));
            if (skill is null)
            {
                gone = WikiText.F(WikiText.ReasonSkillGone, current.SkillName ?? string.Empty);
            }
            else
            {
                choice = new WikiMethodChoice(WikiMode.Skill, skill, null);
            }
        }
        else if (scan.FindIndex(current.IndexPath) is { } index)
        {
            choice = new WikiMethodChoice(WikiMode.Index, null, index);
        }
        else
        {
            gone = WikiText.F(WikiText.ReasonIndexGone, current.IndexPath ?? "index.md");
        }

        if (choice is not null)
        {
            if (string.Equals(Fingerprint(scan.Folder, choice), current.ConsentHash, StringComparison.Ordinal))
            {
                return true;
            }

            var reason = current.ConsentHash is null ? WikiText.L(WikiText.ReasonUnconfirmed) : WikiText.L(WikiText.ReasonChanged);
            return await ConfirmAndSaveAsync(current.Id, scan, choice, reason, ct).ConfigureAwait(true);
        }

        // 고른 것이 사라졌다: 남은 것이 있으면 다시 고르게 한다.
        if (!scan.HasClaudeSkill && !scan.HasIndex)
        {
            return false;
        }

        var picked = await _dialogs.ChooseMethodAsync(new WikiMethodRequest(scan, Reason: gone, Name: current.Name, EditingId: current.Id, Entries: Current.Entries), ct).ConfigureAwait(true);
        return picked is not null && await ConfirmAndSaveAsync(current.Id, scan, picked, gone, ct).ConfigureAwait(true);
    }

    /// <summary>이 접속(null = 접속 없음)에서 켜진 위키. 없으면 null.</summary>
    public AiWikiEntry? ActiveFor(Guid? connectionId) => Current.ActiveFor(connectionId);

    /// <summary>이 접속(null = 접속 없음)에서 켤 위키를 바꾼다. <paramref name="wikiId"/> 가 null 이면 위키 없이(일반 대화). 다른 접속의 선택은 그대로다.</summary>
    public Task SetActiveAsync(Guid? connectionId, Guid? wikiId, CancellationToken ct) =>
        UpdateWikiAsync(wiki => wiki.WithActive(connectionId, wikiId is { } value && wiki.Entries.Any(e => e.Id == value) ? wikiId : null), ct);

    /// <summary>
    /// 칩의 「내 SQL 위키만」 이 마지막 업무를 쓸 때: 그 업무를 이 접속의 기본 업무로 정하고(<see cref="AiWikiSettings.WithAreaFor"/>, 사용자가 누른 것이라 접속 칸에 적는다)
    /// 그 SQL 위키 항목을 켠다. 한 번에 저장한다. 업무나 항목이 목록에 없으면 바꾸지 않는다.
    /// </summary>
    public Task AdoptAreaAsync(Guid? connectionId, Guid areaId, Guid wikiId, CancellationToken ct) =>
        UpdateWikiAsync(
            wiki => wiki.Areas.Any(a => a.Id == areaId) && wiki.Entries.Any(e => e.Id == wikiId) ? wiki.WithAreaFor(connectionId, areaId).WithActive(connectionId, wikiId) : wiki,
            ct);

    /// <summary>이 접속(null = 접속 없음)에서 업무 하나를 켜거나 끈다(칩 메뉴의 업무 절). 기본 업무를 끄는 일은 하지 않는다(<see cref="AiWikiSettings.WithAreaOn"/>).</summary>
    public Task SetAreaOnAsync(Guid? connectionId, Guid areaId, bool on, CancellationToken ct) =>
        UpdateWikiAsync(wiki => wiki.WithAreaOn(connectionId, areaId, on), ct);

    /// <summary>
    /// 이 접속(null = 접속 없음)에서 참고 위키 하나를 켜거나 끈다(칩 메뉴의 참고 위키 절).
    /// 이미 <see cref="AiWikiSettings.MaxReferencesOn"/> 개가 켜져 있어 켜지 못했으면 false(그 밖에는 true).
    /// </summary>
    public async Task<bool> SetReferenceOnAsync(Guid? connectionId, Guid referenceId, bool on, CancellationToken ct)
    {
        var applied = true;
        await UpdateWikiAsync(wiki =>
        {
            var next = wiki.WithReferenceOn(connectionId, referenceId, on);
            applied = !BlockedByLimit(wiki, next, connectionId, referenceId, on);
            return next;
        }, ct).ConfigureAwait(true);
        return applied;
    }

    /// <summary>
    /// 「참고 위키 추가…」: 폴더를 골라(창 제목 「참고 위키 폴더 고르기…」) 이름을 폴더 이름으로 참고 위키를 더하고 이 접속에서 켠다.
    /// 같은 폴더의 참고 위키가 이미 있으면 새로 만들지 않고 그것을 켠다. 이미 <see cref="AiWikiSettings.MaxReferencesOn"/> 개가 켜져 있으면 더하기만 한다.
    /// 취소하면 null.
    /// </summary>
    public async Task<WikiReferenceAdded?> AddReferenceAsync(Guid? connectionId, CancellationToken ct)
    {
        var folder = await _dialogs.PickFolderAsync(ct, WikiText.L(WikiText.ReferencePickTitle)).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return null;
        }

        WikiReferenceAdded? added = null;
        await UpdateWikiAsync(wiki =>
        {
            var reference = wiki.References.FirstOrDefault(r => SameFolder(r.Folder, folder)) ?? new ReferenceWiki(Guid.NewGuid(), FolderName(folder), folder);
            var withReference = wiki.WithReference(reference);
            var next = withReference.WithReferenceOn(connectionId, reference.Id, true);
            added = new WikiReferenceAdded(reference, !BlockedByLimit(withReference, next, connectionId, reference.Id, true));
            return next;
        }, ct).ConfigureAwait(true);
        return added;
    }

    /// <summary>켜려 했는데 켜진 참고 위키가 이미 가득 차 그대로다.</summary>
    private static bool BlockedByLimit(AiWikiSettings before, AiWikiSettings after, Guid? connectionId, Guid referenceId, bool on) =>
        on && ReferenceEquals(before, after) && before.References.Any(r => r.Id == referenceId) && before.ReferencesOnFor(connectionId).All(r => r.Id != referenceId);

    /// <summary>폴더 이름(끝 구분자 무시). 이름이 없으면(드라이브 맨 위 등) 경로 그대로.</summary>
    private static string FolderName(string folder)
    {
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? folder : name;
    }

    /// <summary>등록을 지운다. 이 위키를 고른 모든 접속(과 접속 없음)은 위키 없이로 돌아간다.</summary>
    public Task RemoveAsync(Guid id, CancellationToken ct) => UpdateWikiAsync(wiki => wiki.WithoutEntry(id), ct);

    /// <summary>
    /// 「방식 바꾸기…」: 그 위키 폴더를 다시 살펴 방식 고르기 창을 지금 방식·스킬·index 파일·이름으로 미리 골라 띄운다.
    /// 이름 칸은 지금 이름 그대로이며 방식을 바꿔도 따라 바뀌지 않는다(사용자가 고치면 그 이름으로 저장한다).
    /// 고른 것이 지금 확인한 것과 같으면(지문이 같음) 묻지 않고 이름만 저장한다. 다르면 확인 창을 띄워 저장한다. 바꿨거나 그대로 두었으면 true.
    /// 폴더에 쓸 것이 없거나 취소·거절하면 false.
    /// </summary>
    public async Task<bool> SwitchModeAsync(Guid id, CancellationToken ct)
    {
        if (Current.Entries.FirstOrDefault(e => e.Id == id) is not { } entry)
        {
            return false;
        }

        var scan = await ScanAsync(entry.Folder, ct).ConfigureAwait(true);
        if (!scan.HasClaudeSkill && !scan.HasIndex)
        {
            return false;
        }

        var request = new WikiMethodRequest(scan, entry.Mode, entry.SkillName, entry.IndexPath, Name: entry.Name, EditingId: id, Entries: Current.Entries);
        if (await _dialogs.ChooseMethodAsync(request, ct).ConfigureAwait(true) is not { } choice)
        {
            return false;
        }

        if (choice.Mode == entry.Mode && string.Equals(Fingerprint(scan.Folder, choice), entry.ConsentHash, StringComparison.Ordinal))
        {
            if (WikiNames.Clean(choice.Name) is { } name && !string.Equals(name, entry.Name, StringComparison.Ordinal))
            {
                await SaveNameAsync(id, name, ct).ConfigureAwait(true);
            }

            return true;
        }

        return await ConfirmAndSaveAsync(id, scan, choice, null, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// 「이름 바꾸기…」: 이름 바꾸기 창을 지금 이름으로 띄워 새 이름을 저장한다. 이름은 앞뒤 공백을 자르고, 비지 않고, <see cref="WikiNames.MaxLength"/> 자 이하,
    /// 다른 위키와 대소문자 없이 겹치지 않아야 한다(창이 막는다). 저장했으면(같은 이름이면 그대로) true, 취소·쓸 수 없는 이름·지워진 위키면 false.
    /// </summary>
    public async Task<bool> RenameAsync(Guid id, CancellationToken ct)
    {
        if (Current.Entries.FirstOrDefault(e => e.Id == id) is not { } entry)
        {
            return false;
        }

        var picked = await _dialogs.RenameAsync(new WikiRenameRequest(id, entry.Name, Current.Entries), ct).ConfigureAwait(true);
        if (WikiNames.Clean(picked) is not { } name || !WikiNames.IsValid(name) || WikiNames.IsTaken(name, Current.Entries, id))
        {
            return false;
        }

        return string.Equals(name, entry.Name, StringComparison.Ordinal) || await SaveNameAsync(id, name, ct).ConfigureAwait(true);
    }

    /// <summary>
    /// 「시간 제한: N분…」(사용자 제보 2026-12-11): 위키 시간 제한 창을 지금 값으로 띄워 고른 값을 저장한다. 저장했으면(같은 값이면 그대로) true, 취소면 false.
    /// </summary>
    public async Task<bool> ChooseTimeoutAsync(CancellationToken ct)
    {
        if (await _dialogs.ChooseTimeoutAsync(Current.TimeoutSeconds, ct).ConfigureAwait(true) is not { } seconds)
        {
            return false;
        }

        if (seconds != Current.TimeoutSeconds)
        {
            await SetTimeoutAsync(seconds, ct).ConfigureAwait(true);
        }

        return true;
    }

    /// <summary>
    /// 위키 시간 제한(초)을 저장한다. <see cref="AiWikiSettings.MinTimeoutSeconds"/>..<see cref="AiWikiSettings.MaxTimeoutSeconds"/> 로 자른다.
    /// 칩 메뉴의 시간 제한 창과 진단 카드의 「시간 늘려 다시 보내기」 가 쓴다(설정 창은 자기 저장 길로 같은 칸을 쓴다).
    /// </summary>
    public Task SetTimeoutAsync(int seconds, CancellationToken ct) =>
        UpdateWikiAsync(wiki => wiki with { TimeoutSeconds = Math.Clamp(seconds, AiWikiSettings.MinTimeoutSeconds, AiWikiSettings.MaxTimeoutSeconds) }, ct);

    private async Task<bool> SaveNameAsync(Guid id, string name, CancellationToken ct)
    {
        var found = false;
        await UpdateWikiAsync(wiki =>
        {
            if (wiki.Entries.FirstOrDefault(e => e.Id == id) is not { } existing)
            {
                return wiki; // 창이 떠 있는 사이 지워졌다
            }

            found = true;
            return wiki with { Entries = Replace(wiki.Entries, existing with { Name = WikiNames.Unique(name, wiki.Entries, id) }) };
        }, ct).ConfigureAwait(true);
        return found;
    }

    private async Task<bool> ConfirmAndSaveAsync(Guid id, WikiFolderScan scan, WikiMethodChoice choice, string? reason, CancellationToken ct)
    {
        if (!await _dialogs.ConfirmAsync(ConsentRequest(scan, choice, reason), ct).ConfigureAwait(true))
        {
            return false;
        }

        var found = false;
        await UpdateWikiAsync(wiki =>
        {
            if (wiki.Entries.FirstOrDefault(e => e.Id == id) is not { } existing)
            {
                return wiki; // 확인 창이 떠 있는 사이 지워졌다
            }

            found = true;
            var name = WikiNames.Clean(choice.Name) is { } picked ? WikiNames.Unique(picked, wiki.Entries, id) : existing.Name;
            return wiki with { Entries = Replace(wiki.Entries, Consented(existing, scan.Folder, choice) with { Name = name }) };
        }, ct).ConfigureAwait(true);
        return found;
    }

    private static WikiConsentRequest ConsentRequest(WikiFolderScan scan, WikiMethodChoice choice, string? reason) =>
        new(scan.Folder, choice.Mode, choice.Skill?.Name, ToolsFor(choice.Mode), reason, choice.Mode == WikiMode.Index ? choice.IndexPath : null);

    private static string Fingerprint(string folder, WikiMethodChoice choice) =>
        WikiConsent.Fingerprint(folder, choice.Mode, choice.Mode == WikiMode.Skill ? choice.Skill : null, choice.Mode == WikiMode.Index ? choice.IndexPath : null);

    private static AiWikiEntry Consented(AiWikiEntry entry, string folder, WikiMethodChoice choice)
    {
        var skill = choice.Mode == WikiMode.Skill ? choice.Skill : null;
        return entry with
        {
            Folder = folder,
            Mode = choice.Mode,
            SkillName = skill?.Name,
            Agent = skill?.Agent ?? WikiAgentKind.ClaudeCode,
            IndexPath = choice.Mode == WikiMode.Index ? choice.IndexPath : null,
            ConsentHash = Fingerprint(folder, choice),
        };
    }

    private static IReadOnlyList<AiWikiEntry> Replace(IReadOnlyList<AiWikiEntry> entries, AiWikiEntry entry) =>
        entries.Any(e => e.Id == entry.Id) ? [.. entries.Select(e => e.Id == entry.Id ? entry : e)] : [.. entries, entry];

    private Task<WikiFolderScan> ScanAsync(string folder, CancellationToken ct) => Task.Run(() => _scanner.Scan(folder), ct);

    /// <summary>
    /// 설정의 위키 섹션을 바꿔 저장한다. 다른 앱 창이 저장한 AI 설정을 덮지 않게 먼저 파일의 <c>ai</c> 섹션을 다시 읽는다(못 읽으면 메모리 값으로).
    /// </summary>
    private async Task UpdateWikiAsync(Func<AiWikiSettings, AiWikiSettings> change, CancellationToken ct)
    {
        try
        {
            await _settings.ReloadAiAsync(ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning("위키 저장 전 AI 설정을 다시 읽지 못했습니다: {0}", ex.GetType().Name);
        }

        await _settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = change(s.Ai.Wiki) } }, ct).ConfigureAwait(true);
    }

    /// <summary>같은 폴더인가(끝의 구분자 무시, Linux 밖에서는 대소문자 무시).</summary>
    internal static bool SameFolder(string a, string b) => WikiNames.SameFolder(a, b);
}
