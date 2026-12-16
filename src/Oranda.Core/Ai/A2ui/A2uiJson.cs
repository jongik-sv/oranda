using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>A2UI 값(JSON 노드)을 글·수·참거짓으로 읽는 규칙(v1.0 「Type conversion」·「DynamicBoolean coercion」).</summary>
public static class A2uiJson
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>JSON 글자열이면 그 글, 아니면 null.</summary>
    public static string? AsText(this JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    /// <summary>JSON 참거짓이면 그 값, 아니면 null.</summary>
    public static bool? AsBoolean(this JsonNode? node) => node is JsonValue value
        ? value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => null,
        }
        : null;

    /// <summary>수이거나 수로 읽히는 글이면 그 수.</summary>
    public static double? AsNumber(this JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        var text = value.GetValueKind() switch
        {
            JsonValueKind.Number => value.ToJsonString(),
            JsonValueKind.String => value.GetValue<string>(),
            _ => null,
        };
        return double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number)
            ? number
            : null;
    }

    /// <summary>화면에 보일 글: null 은 빈 글, 객체·배열은 JSON.</summary>
    public static string ToDisplay(this JsonNode? node) => node switch
    {
        null => string.Empty,
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        _ => node.ToJsonString(Compact),
    };

    /// <summary>참거짓으로 바꾼다: 검사 결과 객체는 <c>valid</c>, 글은 「true」 만 참, 0 이 아닌 수는 참, 나머지는 거짓.</summary>
    public static bool ToBoolean(this JsonNode? node) => node switch
    {
        JsonObject o => o["valid"].AsBoolean() == true,
        JsonValue value => value.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.String => string.Equals(value.GetValue<string>(), "true", StringComparison.OrdinalIgnoreCase),
            JsonValueKind.Number => value.AsNumber() is { } number && number != 0,
            _ => false,
        },
        _ => false,
    };

    /// <summary>글 목록으로 바꾼다: 배열은 줄마다, 글 하나는 한 줄.</summary>
    public static IReadOnlyList<string> ToStrings(this JsonNode? node) => node switch
    {
        null => [],
        JsonArray array => [.. array.Select(ToDisplay)],
        _ => node.ToDisplay() is { Length: > 0 } text ? [text] : [],
    };

    public static string Write(this JsonNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ToJsonString(Compact);
    }
}
