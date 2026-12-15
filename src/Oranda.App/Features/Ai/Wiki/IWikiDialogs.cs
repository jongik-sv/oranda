using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 붙이기 흐름이 사용자에게 묻는 창들. 앱은 <see cref="WikiDialogs"/> 를, 시험은 가짜를 쓴다.</summary>
public interface IWikiDialogs
{
    /// <summary>위키 폴더 하나를 고른다. 취소하거나 로컬 경로가 아니면 null.</summary>
    Task<string?> PickFolderAsync(CancellationToken ct, string? title = null);

    /// <summary>
    /// 방식 고르기 창(사용자 결정 2026-12-11): ① 스킬(Claude Code 스킬 중 하나, Codex 스킬은 보이되 고를 수 없다) 또는 ② index.md(찾은 index.md 중 하나).
    /// 붙일 때마다, 칩 메뉴의 「방식 바꾸기…」, 고른 스킬·index 파일이 사라졌을 때 뜬다. 취소하면 null.
    /// </summary>
    Task<WikiMethodChoice?> ChooseMethodAsync(WikiMethodRequest request, CancellationToken ct);

    /// <summary>확인 창(설계 §4 3단계): 폴더·방식·켤 도구·외부 전송 안내. 「붙이기」 면 true.</summary>
    Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct);

    /// <summary>이름 바꾸기 창(칩 메뉴의 「이름 바꾸기…」, 설계 결정 16). 새 이름(앞뒤 공백 자름), 취소하면 null.</summary>
    Task<string?> RenameAsync(WikiRenameRequest request, CancellationToken ct);

    /// <summary>
    /// 위키 시간 제한 창(칩 메뉴의 「시간 제한: N분…」, 사용자 제보 2026-12-11): 3·5·10·20·30분 단추와 분 입력 칸(1~30).
    /// 고른 제한(초), 취소하면 null. <paramref name="currentSeconds"/> 는 지금 제한(초).
    /// </summary>
    Task<int?> ChooseTimeoutAsync(int currentSeconds, CancellationToken ct);
}

/// <summary>방식 고르기 창에 넘기는 것.</summary>
/// <param name="Scan">위키 폴더를 살핀 결과.</param>
/// <param name="Mode">미리 고를 방식(지금 위키의 방식). null 이거나 그 방식을 쓸 수 없으면 스킬이 있으면 ①, 없으면 ②.</param>
/// <param name="SkillName">미리 고를 스킬 이름. 없거나 목록에 없으면 고를 수 있는 첫 스킬.</param>
/// <param name="IndexPath">미리 고를 index 파일(상대 경로, null = 맨 위). 목록에 없으면 첫 파일.</param>
/// <param name="Reason">다시 고르는 까닭(고른 스킬이 사라짐 등). 없으면 null.</param>
/// <param name="Name">
/// 고치는 위키의 지금 이름(「방식 바꾸기…」·다시 고르기). 이 이름을 그대로 두고 방식을 바꿔도 따라 바뀌지 않는다. 새로 붙이면 null(기본 이름이 고른 줄을 따른다).
/// </param>
/// <param name="EditingId">고치는 위키 id. 새로 붙이면 null.</param>
/// <param name="Entries">등록한 위키 전부(이름 겹침 검사·같은 위키 찾기). null 이면 없음.</param>
public sealed record WikiMethodRequest(
    WikiFolderScan Scan,
    WikiMode? Mode = null,
    string? SkillName = null,
    string? IndexPath = null,
    string? Reason = null,
    string? Name = null,
    Guid? EditingId = null,
    IReadOnlyList<AiWikiEntry>? Entries = null);

/// <summary>방식 고르기 창에서 고른 것.</summary>
/// <param name="Mode">방식.</param>
/// <param name="Skill">① 이면 고른 Claude Code 스킬, ② 면 null.</param>
/// <param name="IndexPath">② 면 고른 index 파일(상대 경로), ① 이면 null.</param>
/// <param name="Name">창의 「이름」(앞뒤 공백 자름). null 이면 흐름이 정한다(새 위키는 기본 이름, 고치는 위키는 지금 이름).</param>
public sealed record WikiMethodChoice(WikiMode Mode, WikiSkill? Skill, string? IndexPath, string? Name = null);

/// <summary>이름 바꾸기 창에 넘기는 것.</summary>
/// <param name="Id">바꿀 위키 id(겹침 검사에서 뺀다).</param>
/// <param name="Name">지금 이름.</param>
/// <param name="Entries">등록한 위키 전부(이름 겹침 검사).</param>
/// <param name="Title">창 제목(없으면 「위키 이름 바꾸기」).</param>
/// <param name="MaxLength">이름 길이 제한(없으면 위키 이름 제한).</param>
public sealed record WikiRenameRequest(Guid Id, string Name, IReadOnlyList<AiWikiEntry> Entries, string? Title = null, int? MaxLength = null);

/// <summary>확인 창에 보일 내용.</summary>
/// <param name="Folder">위키 폴더(살핀 결과의 정규화한 경로).</param>
/// <param name="Mode">방식.</param>
/// <param name="SkillName">① 이면 스킬 이름, ② 면 null.</param>
/// <param name="Tools">켤 도구(① Read·Grep·Glob·Bash·Write, ② Read·Grep·Glob).</param>
/// <param name="Reason">다시 묻는 까닭(스킬 파일이 바뀜 등). 처음 붙일 때는 null.</param>
/// <param name="IndexPath">② 면 시작할 index 파일(상대 경로), ① 이면 null.</param>
public sealed record WikiConsentRequest(string Folder, WikiMode Mode, string? SkillName, IReadOnlyList<string> Tools, string? Reason = null, string? IndexPath = null);
