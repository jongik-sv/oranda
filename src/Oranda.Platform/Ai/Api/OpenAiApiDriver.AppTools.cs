using System.Collections.Concurrent;
using System.Net;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Settings;

namespace Oranda.Platform.Ai.Api;

// 도구를 받지 않는 서버·모델에서도 일반 대화가 되게 한다: 앱 도구만 실린 첫 요청을 서버가 거부하면 같은 요청을 도구 없이 한 번 더 보낸다.
// DB 도구나 구조 결과가 필요한 실행은 도구 없이는 뜻이 없으므로 전과 같이 오류로 끝낸다.
internal sealed partial class OpenAiApiDriver
{
    // 모델에게만 가는 글이다(화면에 나오지 않는다).
    private const string NoAppToolsNotice =
        "이 대화에서는 앱 도구를 쓸 수 없습니다. 질문에 도구를 쓰라는 안내가 있어도 따르지 마세요. "
        + "메뉴를 열거나 설정을 바꿔 달라는 요청에는 했다고 말하지 말고, 그 메뉴나 설정이 어디에 있는지만 설명하세요.";

    private static readonly string NoAppToolsSystemMessage = OpenAiRequestBuilder.SystemMessage(SystemPrompt + " " + NoAppToolsNotice);

    /// <summary>앱 도구를 거부한 서버(프로필 id → 정규화한 주소와 모델). 메모리에만 두며 앱을 끝내면 사라진다.</summary>
    private readonly ConcurrentDictionary<Guid, (string Endpoint, string Model)> _appToolRefusals = new();

    /// <summary>구조 결과 없이 앱 도구만 실린 실행인가(접속의 허용 수준이 꺼진 일반 대화).</summary>
    private static bool HasOnlyAppTools(IReadOnlyList<AgentToolInfo> tools, bool structured) =>
        !structured && tools.Count > 0 && tools.All(t => AssistantTools.Find(t.Name) is not null);

    /// <summary>
    /// 서버가 요청 내용을 거부했는가. 인증·결제·요청 수·시간 초과는 도구를 빼도 달라지지 않으므로 아니다.
    /// 도구를 모르는 서버는 400 대신 500·501 로 답하기도 한다. 502~504 는 서버 앞단의 오류라 아니다.
    /// </summary>
    private static bool RefusesRequest(ServerRefusal? refusal) =>
        refusal?.Status is >= HttpStatusCode.BadRequest and <= HttpStatusCode.NotImplemented
            and not (HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden
                or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests);

    /// <summary>
    /// 오류 글이 도구를 말하는가(거부를 기억할 조건). 문맥 길이 오류는 글에 도구의 토큰 수가 나오더라도(<c>… in the functions</c>) 아니다:
    /// 조금 긴 질문 하나 때문에 앱 도구가 계속 꺼지면 안 된다.
    /// </summary>
    private static bool SpeaksAboutTools(string text) =>
        (text.Contains("tool", StringComparison.OrdinalIgnoreCase) || text.Contains("function", StringComparison.OrdinalIgnoreCase))
        && !text.Contains("context length", StringComparison.OrdinalIgnoreCase)
        && !text.Contains("context_length", StringComparison.OrdinalIgnoreCase);

    /// <summary>이 프로필의 서버가 앞서 앱 도구를 거부했는가. 주소나 모델이 바뀌었으면 잊는다.</summary>
    private bool RemembersAppToolRefusal(AiLlmProfile profile, string endpoint)
    {
        if (!_appToolRefusals.TryGetValue(profile.Id, out var refused))
        {
            return false;
        }

        if (refused == (endpoint, profile.Model))
        {
            return true;
        }

        _appToolRefusals.TryRemove(KeyValuePair.Create(profile.Id, refused));
        return false;
    }

    /// <summary>
    /// 도구 없이 보낼 메시지. 안내는 맨 앞 시스템 메시지에 붙인다(중간의 시스템 메시지를 거부하는 서버 템플릿이 있다).
    /// 대화에 확정되는 <paramref name="messages"/> 는 건드리지 않는다: 다음 차례에 도구가 다시 열릴 수 있다.
    /// </summary>
    private static List<string> WithNoAppToolsNotice(IReadOnlyList<string> messages) => [NoAppToolsSystemMessage, .. messages.Skip(1)];
}
