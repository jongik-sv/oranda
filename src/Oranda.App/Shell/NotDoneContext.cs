using Oranda.Core.Shell;

namespace Oranda.App.Shell;

/// <summary>
/// 명령이 되지 않았다는 말을 듣는 문맥 키. 메뉴·단축키의 키는 듣지 않으므로 처리기는 지금처럼 조용히 끝나고,
/// 한 일을 말로 답하는 쪽(AI 대화·바깥 연결의 <c>run_command</c>)만 까닭을 받는다.
/// </summary>
internal interface INotDoneListener
{
    /// <param name="reason">화면에 보일 까닭(한국어 원문). 객체 이름·DB 오류 글을 넣지 않는다: 대화의 답에 실린다.</param>
    void NotDone(string reason);

    /// <summary>실행했지만 실패했다(서버가 오류를 돌려주었다). 오류는 화면에 보인다. 따로 다루지 않는 쪽에는 되지 않은 것과 같다.</summary>
    /// <param name="reason">화면에 보일 까닭(한국어 원문). DB 오류 글을 넣지 않는다.</param>
    void Failed(string reason) => NotDone(reason);
}

internal static class NotDoneContext
{
    /// <summary>새로 고침이 서버 오류로 끝났다(오류 글은 그 화면에 보인다).</summary>
    public const string RefreshFailed = "서버에서 다시 읽지 못했습니다. 화면에 보이는 오류를 확인하세요.";

    /// <summary>할 일이 없거나 찾지 못해 아무것도 하지 않고 끝낼 때 처리기가 부른다. 듣는 쪽이 없으면 아무 일도 없다.</summary>
    public static void NotDone(this CommandContext context, string reason) => (context.Keys as INotDoneListener)?.NotDone(reason);

    /// <summary>실행했지만 서버 오류로 실패했을 때 처리기가 부른다(오류는 화면에 이미 보였다). 듣는 쪽이 없으면 아무 일도 없다.</summary>
    public static void Failed(this CommandContext context, string reason) => (context.Keys as INotDoneListener)?.Failed(reason);
}
