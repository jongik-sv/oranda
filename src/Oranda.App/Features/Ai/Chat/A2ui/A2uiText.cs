using System.Globalization;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.A2ui;

namespace Oranda.App.Features.Ai.Chat.A2ui;

/// <summary>AI 가 만든 화면 둘레의 앱 글. 화면 안의 글은 AI 가 쓴 것이라 여기에 없다. 영어는 literals-en.json 에 같은 글로 있다.</summary>
public static class A2uiText
{
    public const string Header = "AI가 만든 화면";
    public const string ClosedHeader = "AI가 만든 화면 (지난 화면이라 더 쓸 수 없음)";
    public const string Pending = "화면을 만드는 중…";
    public const string Empty = "아직 그릴 내용이 없습니다";
    public const string Updated = "앞의 화면을 바꿨습니다";
    public const string Reveal = "화면 보기";
    public const string Failed = "AI가 보낸 화면을 그리지 못했습니다";
    public const string Truncated = "답이 중간에 끊겨 화면을 그리지 못했습니다";
    public const string ShowRaw = "원문 보기";
    public const string HideRaw = "원문 접기";
    public const string AskFix = "AI에게 고쳐 달라고 하기";
    public const string FixRequest = "화면을 그리지 못했습니다. 고쳐서 다시 보내 주세요.";
    public const string Unreadable = "[그리지 못한 화면]";
    public const string SendTip = "누르면 이 내용을 AI에게 보냅니다";
    public const string BusyTip = "AI가 답하는 중에는 누를 수 없습니다";
    public const string CloseModal = "닫기";
    public const string Filter = "찾기";
    public const string Pick = "고르세요";
    public const string CutOff = "… 너무 많아 여기까지만 그렸습니다";
    public const string BadImage = "그림을 읽지 못했습니다";
    public const string Image = "그림 주소 열기";
    public const string Video = "동영상 주소 열기";
    public const string Audio = "소리 주소 열기";
    public const string LinkTip = "브라우저로 엽니다: {0}";
    public const string LinkRefused = "열 수 없는 주소입니다(http·https 만 됩니다): {0}";
    public const string CheckRequired = "값을 넣으세요";
    public const string CheckNumeric = "숫자가 아니거나 범위를 벗어났습니다";
    public const string CheckLength = "글자 수가 맞지 않습니다";
    public const string CheckEmail = "이메일 주소가 아닙니다";
    public const string CheckPattern = "형식이 맞지 않습니다";
    public const string CheckOther = "값을 확인하세요";

    /// <summary>시험·글 표 점검용: 모든 글.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Header, ClosedHeader, Pending, Empty, Updated, Reveal, Failed, Truncated, ShowRaw, HideRaw, AskFix, FixRequest, Unreadable, SendTip, BusyTip, CloseModal, Filter, Pick,
        CutOff, BadImage, Image, Video, Audio, LinkTip, LinkRefused, CheckRequired, CheckNumeric, CheckLength, CheckEmail, CheckPattern, CheckOther,
    ];

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);

    /// <summary>검사에 걸린 까닭: AI 가 쓴 글이 있으면 그 글, 없으면 검사 종류에 맞는 앱 글.</summary>
    public static string Check(A2uiCheckFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return string.IsNullOrWhiteSpace(failure.Message)
            ? L(failure.Code switch
            {
                "required" => CheckRequired,
                "numeric" => CheckNumeric,
                "length" => CheckLength,
                "email" => CheckEmail,
                "regex" => CheckPattern,
                _ => CheckOther,
            })
            : failure.Message;
    }
}
