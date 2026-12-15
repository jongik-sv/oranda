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
/// <param name="Hint">이름 옆에 작게 보일 방식(「① 스킬 /sql」 등). 같은 폴더를 쓰는 위키가 둘 이상일 때만, 아니면 null.</param>
/// <param name="IsEnabled">누를 수 있다. 거짓이면 화면이 흐리게 보인다(위키 점검: 기본 업무의 SQL 위키가 없을 때).</param>
public sealed record WikiMenuChoice(WikiMenuAction Action, string Header, Guid? Id = null, bool IsChecked = false, string? Tip = null, string? Hint = null, bool IsEnabled = true)
{
    public bool IsCheckable => Action is WikiMenuAction.Select or WikiMenuAction.None;
}
