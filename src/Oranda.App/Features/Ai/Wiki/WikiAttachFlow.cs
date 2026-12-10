using System.IO;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Composition;
using Oranda.Core.Settings;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 붙이기 한 번의 결과.</summary>
/// <param name="Entry">붙였거나 고친 위키. 붙이지 않았으면 null.</param>
/// <param name="Message">대화 창에 남길 안내(붙일 수 없는 폴더 등). 사용자가 취소했으면 null.</param>
public sealed record WikiAttachResult(AiWikiEntry? Entry, string? Message)
{
    public static readonly WikiAttachResult Cancelled = new(null, null);
}

/// <summary>
/// AI 대화의 위키 칩 뒤의 일(설계 2026-12-10-llm-wiki-connection §4): 폴더 고르기 → 살피기 → 스킬 고르기 → 확인 창 → 설정 <c>ai.wiki</c> 에 저장.
/// 칩 메뉴의 켜기·끄기·방식 바꾸기·지우기와, 보내기 전 다시 확인(<see cref="EnsureConsentAsync"/>)도 여기서 한다.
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
    /// 같은 폴더를 다시 붙이면 새로 만들지 않고 그 항목(id·이름)을 고친다. 붙이면 그 위키를 <paramref name="connectionId"/> 접속에서만 켠다
    /// (<see cref="AiWikiSettings.WithActive"/>, null = 접속 없음).
    /// </summary>
    public async Task<WikiAttachResult> AttachAsync(string? folder, Guid? connectionId, CancellationToken ct)
    {
        folder ??= await _dialogs.PickFolderAsync(ct).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(folder))
        {
            return WikiAttachResult.Cancelled;
        }

        var scan = await ScanAsync(folder, ct).ConfigureAwait(true);
        var claude = scan.Skills.Where(s => s.Agent == WikiAgentKind.ClaudeCode).ToList();
        WikiMode mode;
        WikiSkill? skill = null;
        if (claude.Count > 0)
        {
            mode = WikiMode.Skill;
            skill = claude.Count == 1 ? claude[0] : await _dialogs.ChooseSkillAsync(scan, ct).ConfigureAwait(true);
            if (skill is null)
            {
                return WikiAttachResult.Cancelled;
            }
        }
        else if (scan.HasIndex)
        {
            mode = WikiMode.Index;
        }
        else
        {
            return new WikiAttachResult(null, scan.Skills.Count > 0
                ? WikiText.L(WikiText.CodexOnly)
                : WikiText.L(WikiText.NothingToAttach) + "\n\n" + WikiText.L(WikiText.SkillHint));
        }

        if (!await _dialogs.ConfirmAsync(new WikiConsentRequest(scan.Folder, mode, skill?.Name, ToolsFor(mode)), ct).ConfigureAwait(true))
        {
            return WikiAttachResult.Cancelled;
        }

        AiWikiEntry? saved = null;
        await UpdateWikiAsync(wiki =>
        {
            var existing = wiki.Entries.FirstOrDefault(e => SameFolder(e.Folder, scan.Folder));
            var entry = Consented(existing ?? new AiWikiEntry(Guid.NewGuid(), FolderName(scan.Folder), scan.Folder, mode, null, WikiAgentKind.ClaudeCode, null), scan.Folder, mode, skill);
            saved = entry;
            return (wiki with { Entries = Replace(wiki.Entries, entry) }).WithActive(connectionId, entry.Id);
        }, ct).ConfigureAwait(true);
        return new WikiAttachResult(saved, null);
    }

    /// <summary>
    /// 보내기 전 확인(설계 §4 3단계·§8). 폴더를 다시 살펴 지문이 <see cref="AiWikiEntry.ConsentHash"/> 와 같으면 묻지 않고 true.
    /// 다르면(SKILL.md 가 바뀜·아직 확인 안 함) 확인 창을 다시 띄우고, 받아들이면 항목을 고쳐 저장한다. 고른 스킬이 사라졌고 index.md 가 있으면 ② 로 바꿔 묻는다.
    /// 사용자가 거절하거나 더는 붙일 수 없으면(폴더·스킬·index.md 가 모두 없음) false.
    /// true 이면 항목이 바뀌었을 수 있다(① → ② 등): 실행 전에 <see cref="ActiveFor"/>·<see cref="Current"/> 에서 같은 id 로 다시 읽어 쓴다.
    /// </summary>
    public async Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var current = Current.Entries.FirstOrDefault(e => e.Id == entry.Id) ?? entry;
        var scan = await ScanAsync(current.Folder, ct).ConfigureAwait(true);
        var mode = current.Mode;
        WikiSkill? skill = null;
        string? reason = current.ConsentHash is null ? WikiText.L(WikiText.ReasonUnconfirmed) : WikiText.L(WikiText.ReasonChanged);
        if (mode == WikiMode.Skill)
        {
            skill = scan.Skills.FirstOrDefault(s => s.Agent == current.Agent && string.Equals(s.Name, current.SkillName, StringComparison.Ordinal));
            if (skill is null)
            {
                if (!scan.HasIndex)
                {
                    return false;
                }

                mode = WikiMode.Index;
                reason = WikiText.F(WikiText.ReasonSkillGone, current.SkillName ?? string.Empty);
            }
        }
        else if (!scan.HasIndex)
        {
            return false;
        }

        if (mode == current.Mode && string.Equals(WikiConsent.Fingerprint(scan.Folder, mode, skill), current.ConsentHash, StringComparison.Ordinal))
        {
            return true;
        }

        return await ConfirmAndSaveAsync(current.Id, scan, mode, skill, reason, ct).ConfigureAwait(true);
    }

    /// <summary>이 접속(null = 접속 없음)에서 켜진 위키. 없으면 null.</summary>
    public AiWikiEntry? ActiveFor(Guid? connectionId) => Current.ActiveFor(connectionId);

    /// <summary>이 접속(null = 접속 없음)에서 켤 위키를 바꾼다. <paramref name="wikiId"/> 가 null 이면 위키 없이(일반 대화). 다른 접속의 선택은 그대로다.</summary>
    public Task SetActiveAsync(Guid? connectionId, Guid? wikiId, CancellationToken ct) =>
        UpdateWikiAsync(wiki => wiki.WithActive(connectionId, wikiId is { } value && wiki.Entries.Any(e => e.Id == value) ? wikiId : null), ct);

    /// <summary>등록을 지운다. 이 위키를 고른 모든 접속(과 접속 없음)은 위키 없이로 돌아간다.</summary>
    public Task RemoveAsync(Guid id, CancellationToken ct) => UpdateWikiAsync(wiki => wiki.WithoutEntry(id), ct);

    /// <summary>
    /// 「방식 바꾸기」 를 보일 수 있는가: 그 폴더에서 두 방식이 모두 된다(Claude Code 스킬이 있고 index.md 도 있다). 폴더를 살핀다(메뉴를 열 때).
    /// </summary>
    public bool CanSwitchMode(AiWikiEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var scan = _scanner.Scan(entry.Folder);
        return scan.HasIndex && scan.Skills.Any(s => s.Agent == WikiAgentKind.ClaudeCode);
    }

    /// <summary>① ⇄ ② 를 바꾼다. 지문이 바뀌므로 확인 창을 다시 띄운다. ② → ① 에서 스킬이 여럿이면 고른다. 바꿨으면 true.</summary>
    public async Task<bool> SwitchModeAsync(Guid id, CancellationToken ct)
    {
        if (Current.Entries.FirstOrDefault(e => e.Id == id) is not { } entry)
        {
            return false;
        }

        var scan = await ScanAsync(entry.Folder, ct).ConfigureAwait(true);
        if (entry.Mode == WikiMode.Skill)
        {
            return scan.HasIndex && await ConfirmAndSaveAsync(id, scan, WikiMode.Index, null, null, ct).ConfigureAwait(true);
        }

        var claude = scan.Skills.Where(s => s.Agent == WikiAgentKind.ClaudeCode).ToList();
        var skill = claude.Count switch
        {
            0 => null,
            1 => claude[0],
            _ => await _dialogs.ChooseSkillAsync(scan, ct).ConfigureAwait(true),
        };
        return skill is not null && await ConfirmAndSaveAsync(id, scan, WikiMode.Skill, skill, null, ct).ConfigureAwait(true);
    }

    private async Task<bool> ConfirmAndSaveAsync(Guid id, WikiFolderScan scan, WikiMode mode, WikiSkill? skill, string? reason, CancellationToken ct)
    {
        if (!await _dialogs.ConfirmAsync(new WikiConsentRequest(scan.Folder, mode, skill?.Name, ToolsFor(mode), reason), ct).ConfigureAwait(true))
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
            return wiki with { Entries = Replace(wiki.Entries, Consented(existing, scan.Folder, mode, skill)) };
        }, ct).ConfigureAwait(true);
        return found;
    }

    private static AiWikiEntry Consented(AiWikiEntry entry, string folder, WikiMode mode, WikiSkill? skill) => entry with
    {
        Folder = folder,
        Mode = mode,
        SkillName = skill?.Name,
        Agent = skill?.Agent ?? WikiAgentKind.ClaudeCode,
        ConsentHash = WikiConsent.Fingerprint(folder, mode, skill),
    };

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
    internal static bool SameFolder(string a, string b) =>
        string.Equals(Trim(a), Trim(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    private static string Trim(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string FolderName(string folder) => Path.GetFileName(Trim(folder)) is { Length: > 0 } name ? name : folder;
}
