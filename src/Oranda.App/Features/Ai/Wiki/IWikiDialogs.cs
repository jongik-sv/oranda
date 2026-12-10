using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 붙이기 흐름이 사용자에게 묻는 창들. 앱은 <see cref="WikiDialogs"/> 를, 시험은 가짜를 쓴다.</summary>
public interface IWikiDialogs
{
    /// <summary>위키 폴더 하나를 고른다. 취소하거나 로컬 경로가 아니면 null.</summary>
    Task<string?> PickFolderAsync(CancellationToken ct);

    /// <summary>스킬이 여럿일 때 하나를 고른다(Codex 스킬은 보이되 고를 수 없다). 취소하면 null.</summary>
    Task<WikiSkill?> ChooseSkillAsync(WikiFolderScan scan, CancellationToken ct);

    /// <summary>확인 창(설계 §4 3단계): 폴더·방식·켤 도구·외부 전송 안내. 「붙이기」 면 true.</summary>
    Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct);
}

/// <summary>확인 창에 보일 내용.</summary>
/// <param name="Folder">위키 폴더(살핀 결과의 정규화한 경로).</param>
/// <param name="Mode">방식.</param>
/// <param name="SkillName">① 이면 스킬 이름, ② 면 null.</param>
/// <param name="Tools">켤 도구(① Read·Grep·Glob·Bash·Write, ② Read·Grep·Glob).</param>
/// <param name="Reason">다시 묻는 까닭(스킬 파일이 바뀜 등). 처음 붙일 때는 null.</param>
public sealed record WikiConsentRequest(string Folder, WikiMode Mode, string? SkillName, IReadOnlyList<string> Tools, string? Reason = null);
