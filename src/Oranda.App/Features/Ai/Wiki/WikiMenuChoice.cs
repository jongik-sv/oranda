namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 칩 메뉴의 한 줄이 하는 일.</summary>
public enum WikiMenuAction
{
    /// <summary>등록한 위키 하나를 켠다(<see cref="WikiMenuChoice.Id"/>).</summary>
    Select,

    /// <summary>위키 없이(일반 대화).</summary>
    None,

    /// <summary>구분선.</summary>
    Separator,

    /// <summary>절 머리(누를 수 없다): 「업무 …」·「주 위키 …」·「참고 위키 …」(시안 ④).</summary>
    Header,

    /// <summary>업무(개인 SQL 위키) 하나를 이 접속에서 켜거나 끈다(<see cref="WikiMenuChoice.Id"/> = 업무 id). 기본 업무는 끌 수 없다.</summary>
    AreaToggle,

    /// <summary>업무 추가…(레벨 1 SQL 위키 준비 창).</summary>
    AreaAdd,

    /// <summary>내 위키 쿼리…(개인 SQL 위키 쿼리·페이지 창). 업무가 하나도 없으면 꺼진다.</summary>
    MyQueries,

    /// <summary>업무 관리…(「업무 관리」 창을 연다). 창을 잇지 않은 빌드면 꺼진다.</summary>
    ManageAreas,

    /// <summary>참고 위키 하나를 이 접속에서 켜거나 끈다(<see cref="WikiMenuChoice.Id"/> = 참고 위키 id, 많아야 3개).</summary>
    ReferenceToggle,

    /// <summary>참고 위키 추가…(폴더 고르기).</summary>
    ReferenceAdd,

    /// <summary>위키 붙이기…(폴더 고르기).</summary>
    Attach,

    /// <summary>켜진 위키의 방식 바꾸기…(방식 고르기 창을 다시 연다).</summary>
    SwitchMode,

    /// <summary>켜진 위키의 이름 바꾸기…(이름 바꾸기 창).</summary>
    Rename,

    /// <summary>켜진 위키 지우기.</summary>
    Remove,

    /// <summary>시간 제한…(위키 시간 제한 창, 모든 위키에 같이 적용. 사용자 제보 2026-12-11).</summary>
    Timeout,

    /// <summary>위키 점검(접속의 기본 업무 SQL 위키를 읽기만 하며 점검해 대화에 보고한다).</summary>
    Lint,
}

/// <summary>위키 칩 메뉴의 한 줄. 화면은 이 목록을 메뉴 항목으로 옮기기만 한다.</summary>
/// <param name="Action">하는 일.</param>
/// <param name="Header">보일 글(구분선이면 빈 글).</param>
/// <param name="Id">대상 위키 id(켜기·방식 바꾸기·지우기).</param>
/// <param name="IsChecked">지금 켜진 줄(체크 표시).</param>
/// <param name="Tip">툴팁(위키 폴더 경로). 없으면 null.</param>
/// <param name="Hint">
/// 이름 옆에 작게 보일 글: 같은 폴더를 쓰는 위키의 방식(「① 스킬 /sql」 등), 업무의 「기본」, 폴더가 없는 업무·참고 위키의 「찾을 수 없음」. 없으면 null.
/// </param>
/// <param name="AdoptAreaId">
/// 「내 SQL 위키만」 이 접속에 정해 둔 업무 없이 마지막 업무(<see cref="Oranda.Core.Ai.Wiki.AiWikiSettings.AreaFor"/>)를 쓸 때 그 업무 id: 누르면 이 접속의 기본 업무로 정하고 그 SQL 위키를 켠다. 아니면 null.
/// </param>
/// <param name="IsEnabled">누를 수 있다. 머리·기본 업무·폴더가 없는 업무·참고 위키, 쓸 수 없는 「내 SQL 위키만」, 기본 업무의 SQL 위키가 없을 때의 위키 점검은 false.</param>
public sealed record WikiMenuChoice(WikiMenuAction Action, string Header, Guid? Id = null, bool IsChecked = false, string? Tip = null, string? Hint = null, bool IsEnabled = true, Guid? AdoptAreaId = null)
{
    public bool IsCheckable => Action is WikiMenuAction.Select or WikiMenuAction.None or WikiMenuAction.AreaToggle or WikiMenuAction.ReferenceToggle;
}
