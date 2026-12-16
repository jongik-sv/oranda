using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>화면에서 AI 로 보내는 이어 말하기: 대화에 보일 짧은 글과 AI 가 받는 글(짧은 글 + 규격의 JSON).</summary>
/// <param name="Display">대화의 사용자 줄에 보이는 글.</param>
/// <param name="Text">AI 에게 보내는 글 전체.</param>
public sealed record A2uiOutbound(string Display, string Text)
{
    /// <summary>누른 화면을 글로 푼 것. 앞 대화를 잇지 않는 차례(기타 CLI, 위키 대화 사이)에만 덧붙인다: AI 가 자기가 만든 화면을 기억하지 못한다.</summary>
    public string Panel { get; init; } = string.Empty;

    public const string OpenTag = "<a2ui-event>";
    public const string CloseTag = "</a2ui-event>";

    /// <summary>함께 보내는 데이터 모델의 한도(글자). 넘으면 <c>context</c> 만 보낸다.</summary>
    private const int MaxDataModel = 32 * 1024;

    private const int MaxSummaryItems = 12;
    private const int MaxSummaryValue = 80;

    /// <summary>
    /// 단추의 <c>action.event</c> 를 규격의 <c>action</c> 메시지로 만든다. 묶인 값은 누른 순간의 값이다.
    /// <c>event</c> 가 없으면(링크 열기) null.
    /// </summary>
    /// <param name="component">누른 단추.</param>
    /// <param name="scope">단추가 놓인 범위(목록 틀 안이면 그 줄).</param>
    /// <param name="label">단추 글. <c>userMessage</c> 가 없을 때 대화에 보인다.</param>
    /// <param name="now">누른 때.</param>
    public static A2uiOutbound? Action(A2uiComponent component, A2uiScope scope, string label, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(component);
        ArgumentNullException.ThrowIfNull(scope);
        if ((component["action"] as JsonObject)?["event"] is not JsonObject e || e["name"].AsText() is not { } name)
        {
            return null;
        }

        var context = scope.Evaluate(e["context"]) as JsonObject ?? [];
        var message = e["userMessage"] is { } own ? scope.Text(own).Trim() : string.Empty;
        var action = new JsonObject
        {
            ["name"] = name,
            ["surfaceId"] = scope.Surface.Id,
            ["sourceComponentId"] = component.Id,
            ["timestamp"] = now.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        };
        if (message.Length > 0)
        {
            action["userMessage"] = message;
        }

        action["context"] = context;
        var lines = new JsonObject { ["version"] = "1.0", ["action"] = action }.Write();
        var sendsAll = false;
        if (scope.Surface.SendDataModel && scope.Surface.Data is { } data)
        {
            var model = new JsonObject { ["version"] = "1.0", ["surfaces"] = new JsonObject { [scope.Surface.Id] = data.DeepClone() } }.Write();
            if (model.Length <= MaxDataModel)
            {
                lines += "\n" + model;
                sendsAll = true;
            }
        }

        var display = message.Length > 0 ? message : label.Trim().Length > 0 ? label.Trim() : name;
        var summary = Summary(context.Count > 0 || !sendsAll ? context : scope.Surface.Data as JsonObject ?? []);
        return Wrap(summary.Length == 0 ? display : display + "\n" + summary, lines) with { Panel = A2uiPlainText.Render(scope.Surface) };
    }

    /// <summary>그리지 못한 블록의 까닭을 규격의 <c>error</c> 메시지로 돌려보낸다.</summary>
    /// <param name="error">까닭.</param>
    /// <param name="display">대화에 보일 글(AI 에게도 같은 글로 부탁한다).</param>
    public static A2uiOutbound Error(A2uiError error, string display)
    {
        ArgumentNullException.ThrowIfNull(error);
        var body = new JsonObject
        {
            ["code"] = error.Code,
            ["surfaceId"] = error.SurfaceId ?? string.Empty,
            ["path"] = error.Path ?? "/",
            ["message"] = error.Message,
        };
        return Wrap(display, new JsonObject { ["version"] = "1.0", ["error"] = body }.Write());
    }

    private static A2uiOutbound Wrap(string display, string json) =>
        new(display, display + "\n\n" + OpenTag + "\n" + json + "\n" + CloseTag);

    /// <summary>보낸 값을 사용자가 알 수 있게 <c>이름: 값</c> 줄로 적는다(길면 줄인다).</summary>
    private static string Summary(JsonObject context)
    {
        var result = new StringBuilder();
        foreach (var (key, value) in context.Take(MaxSummaryItems))
        {
            var text = value is JsonArray list && list.All(v => v is not (JsonObject or JsonArray))
                ? string.Join(", ", list.ToStrings())
                : value.ToDisplay();
            text = text.ReplaceLineEndings(" ");
            if (text.Length == 0)
            {
                continue;
            }

            result.Append(result.Length == 0 ? string.Empty : "\n").Append(key).Append(": ")
                .Append(text.Length > MaxSummaryValue ? text[..MaxSummaryValue] + "…" : text);
        }

        return result.ToString();
    }
}
