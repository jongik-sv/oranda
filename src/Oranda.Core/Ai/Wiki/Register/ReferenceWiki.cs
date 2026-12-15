namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>읽기만 하는 참고 위키 하나(설정 <c>ai.wiki.references</c>). 질문 때 <c>--add-dir</c> 로만 더한다.</summary>
/// <param name="Id">id.</param>
/// <param name="Name">메뉴에 보일 이름.</param>
/// <param name="Folder">위키 폴더 절대 경로.</param>
public sealed record ReferenceWiki(Guid Id, string Name, string Folder);
