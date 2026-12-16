using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>화면 부품 하나(평면 목록의 한 줄). <paramref name="Properties"/> 는 온 JSON 객체 그대로다.</summary>
public sealed record A2uiComponent(string Id, string Type, JsonObject Properties)
{
    public JsonNode? this[string name] => Properties[name];

    /// <summary>AI 가 바인딩 없이 적은 입력의 처음 값(앱이 자리를 정해 묶은 입력에만 있다). 그리는 쪽이 그 자리가 비었을 때 데이터 모델에 넣는다.</summary>
    public JsonNode? InitialValue => Properties[A2uiSurface.DefaultKey];
}

/// <summary>AI 가 보낸 A2UI 메시지 하나. 봉투마다 형식이 하나다.</summary>
public abstract record A2uiMessage(string SurfaceId);

public sealed record A2uiCreateSurface(string SurfaceId, IReadOnlyList<A2uiComponent> Components, JsonNode? DataModel, bool SendDataModel) : A2uiMessage(SurfaceId);

public sealed record A2uiUpdateComponents(string SurfaceId, IReadOnlyList<A2uiComponent> Components) : A2uiMessage(SurfaceId);

public sealed record A2uiUpdateDataModel(string SurfaceId, string Path, JsonNode? Value) : A2uiMessage(SurfaceId);

public sealed record A2uiDeleteSurface(string SurfaceId) : A2uiMessage(SurfaceId);

/// <summary>
/// 화면을 그릴 수 없는 까닭. <paramref name="Code"/>·<paramref name="Path"/>·<paramref name="Message"/> 는 AI 에게 돌려보내는 규격의 값이라 영어다
/// (사용자에게는 앱이 우리말 머리글과 함께 보인다).
/// </summary>
public sealed record A2uiError(string Code, string Message, string? SurfaceId = null, string? Path = null)
{
    public const string ValidationFailed = "VALIDATION_FAILED";
    public const string InvalidJson = "INVALID_JSON";
    public const string LimitExceeded = "LIMIT_EXCEEDED";
}

/// <summary>A2UI 가 앱을 멈추거나 화면을 뒤덮지 못하게 하는 한도.</summary>
public static class A2uiLimits
{
    public const int BlockCharacters = 256 * 1024;
    public const int Components = 500;
    public const int Depth = 50;
    public const int ListItems = 200;

    /// <summary>화면 하나에 그리는 부품 수(목록 틀이 되풀이한 것 포함). 여러 부모가 한 자식을 가리키면 부품 수가 적어도 폭발할 수 있다.</summary>
    public const int RenderedComponents = 2_000;
}

/// <summary>블록 하나를 읽은 결과: 메시지들 또는 까닭 하나(블록은 통째로 적용하거나 전혀 적용하지 않는다).</summary>
public sealed record A2uiReadResult(IReadOnlyList<A2uiMessage> Messages, A2uiError? Error);
