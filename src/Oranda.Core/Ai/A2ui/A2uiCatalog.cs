using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Oranda.Core.Ai.A2ui;

/// <summary>속성 값의 꼴.</summary>
internal enum A2uiKind
{
    /// <summary>글 · <c>@path</c> · <c>@call</c>.</summary>
    Text,
    Number,
    Flag,
    Strings,
    Child,
    Children,
    Choice,
    Options,
    Tabs,
    Action,
    Icon,

    /// <summary>바인딩이 아닌 참거짓·수(표시 힌트).</summary>
    Hint,
}

internal sealed record A2uiProperty(string Name, A2uiKind Kind, bool Required = false, params string[] Values);

/// <summary>
/// 앱이 그리는 부품과 함수의 표. A2UI v1.0 기본 카탈로그를 따르고, 온 부품을 그리기 전에 검사한다.
/// 모르는 속성과 모르는 표시 힌트 값은 무시한다(그림만 조금 다르다). 빠진 필수 속성·틀린 꼴·모르는 부품은 거절한다.
/// </summary>
public static class A2uiCatalog
{
    public const string Id = "https://a2ui.org/specification/v1_0/catalogs/basic/catalog.json";

    private static readonly FrozenDictionary<string, A2uiProperty[]> Components = new Dictionary<string, A2uiProperty[]>(StringComparer.Ordinal)
    {
        ["Text"] = [new("text", A2uiKind.Text, true), new("variant", A2uiKind.Choice, false, "caption", "body")],
        ["Image"] = [new("url", A2uiKind.Text, true), new("description", A2uiKind.Text), new("variant", A2uiKind.Hint), new("fit", A2uiKind.Hint)],
        ["Icon"] = [new("name", A2uiKind.Icon, true)],
        ["Video"] = [new("url", A2uiKind.Text, true)],
        ["AudioPlayer"] = [new("url", A2uiKind.Text, true), new("description", A2uiKind.Text)],
        ["Row"] = [new("children", A2uiKind.Children, true), new("justify", A2uiKind.Hint), new("align", A2uiKind.Hint)],
        ["Column"] = [new("children", A2uiKind.Children, true), new("justify", A2uiKind.Hint), new("align", A2uiKind.Hint)],
        ["List"] = [new("children", A2uiKind.Children, true), new("direction", A2uiKind.Hint), new("align", A2uiKind.Hint)],
        ["Card"] = [new("child", A2uiKind.Child, true)],
        ["Tabs"] = [new("tabs", A2uiKind.Tabs, true)],
        ["Modal"] = [new("trigger", A2uiKind.Child, true), new("content", A2uiKind.Child, true)],
        ["Divider"] = [new("axis", A2uiKind.Hint)],
        ["Button"] = [new("child", A2uiKind.Child, true), new("action", A2uiKind.Action, true), new("variant", A2uiKind.Hint)],
        ["TextField"] = [new("label", A2uiKind.Text, true), new("value", A2uiKind.Text), new("placeholder", A2uiKind.Text), new("variant", A2uiKind.Choice, false, "shortText", "longText", "number")],
        ["CheckBox"] = [new("label", A2uiKind.Text, true), new("value", A2uiKind.Flag)],
        ["ChoicePicker"] =
        [
            new("options", A2uiKind.Options, true), new("value", A2uiKind.Strings), new("label", A2uiKind.Text),
            new("variant", A2uiKind.Choice, false, "multipleSelection", "mutuallyExclusive"), new("displayStyle", A2uiKind.Hint), new("filterable", A2uiKind.Hint),
        ],
        ["Slider"] = [new("value", A2uiKind.Number), new("max", A2uiKind.Number, true), new("min", A2uiKind.Number), new("label", A2uiKind.Text), new("steps", A2uiKind.Hint)],
        ["DateTimeInput"] = [new("value", A2uiKind.Text), new("label", A2uiKind.Text), new("min", A2uiKind.Text), new("max", A2uiKind.Text), new("enableDate", A2uiKind.Hint), new("enableTime", A2uiKind.Hint)],
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>함수 이름 → 꼭 있어야 하는 인자.</summary>
    private static readonly FrozenDictionary<string, string[]> FunctionTable = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["required"] = ["value"],
        ["regex"] = ["value", "pattern"],
        ["length"] = ["value"],
        ["numeric"] = ["value"],
        ["email"] = ["value"],
        ["formatString"] = ["value"],
        ["formatNumber"] = ["value"],
        ["formatCurrency"] = ["value", "currency"],
        ["formatDate"] = ["value", "format"],
        ["pluralize"] = ["value", "other"],
        ["and"] = ["values"],
        ["or"] = ["values"],
        ["not"] = ["value"],
        ["openUrl"] = ["url"],
        ["@index"] = [],
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>사용자 입력을 데이터 모델에 쓰는 부품.</summary>
    private static readonly FrozenSet<string> Inputs = new[] { "TextField", "CheckBox", "ChoicePicker", "Slider", "DateTimeInput" }.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlyCollection<string> ComponentNames => Components.Keys;

    public static IReadOnlyCollection<string> FunctionNames => FunctionTable.Keys;

    public static bool IsInput(string type) => Inputs.Contains(type);

    /// <summary>부품 하나를 검사한다. 맞으면 null.</summary>
    public static A2uiError? Validate(A2uiComponent component, string path, string surfaceId)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (!Components.TryGetValue(component.Type, out var properties))
        {
            return Invalid($"Unknown component '{component.Type}'. Use one of: {string.Join(", ", Components.Keys.Order(StringComparer.Ordinal))}.", path + "/component", surfaceId);
        }

        if (component.Type == "TextField" && component["variant"].AsText() == "obscured")
        {
            return Invalid("TextField variant 'obscured' is not allowed: never ask the user for passwords or other secrets.", path + "/variant", surfaceId);
        }

        foreach (var property in properties)
        {
            var at = path + "/" + property.Name;
            if (component[property.Name] is not { } value)
            {
                if (property.Required)
                {
                    return Invalid($"{component.Type}.{property.Name} is required.", at, surfaceId);
                }

                continue;
            }

            if (Check(property, value) is { } problem)
            {
                return Invalid($"{component.Type}.{property.Name}: {problem}", at, surfaceId);
            }
        }

        if (component["@checks"] is { } checks)
        {
            if (checks is not JsonArray rules || rules.Any(r => r is not JsonObject rule || !IsExpression(rule["condition"])))
            {
                return Invalid("@checks must be an array of {\"condition\": {\"@call\": …} or {\"@path\": …}, \"message\": …}.", path + "/@checks", surfaceId);
            }
        }

        return CheckCalls(component.Properties, inAction: false) is { } call ? Invalid(call, path, surfaceId) : null;
    }

    private static string? Check(A2uiProperty property, JsonNode value) => property.Kind switch
    {
        A2uiKind.Text => IsExpression(value) || value is JsonValue ? null : Expected("a string, {\"@path\": …} or {\"@call\": …}", value),
        A2uiKind.Number => IsExpression(value) || value.AsNumber() is not null ? null : Expected("a number, {\"@path\": …} or {\"@call\": …}", value),
        A2uiKind.Flag => IsExpression(value) || value is JsonValue ? null : Expected("a boolean, {\"@path\": …} or {\"@call\": …}", value),
        A2uiKind.Strings => IsExpression(value) || value is JsonValue || (value is JsonArray list && list.All(v => v is JsonValue)) ? null : Expected("an array of strings or {\"@path\": …}", value),
        A2uiKind.Child => value.AsText() is { Length: > 0 } ? null : Expected("the id of one component", value),
        A2uiKind.Children => IsChildList(value) ? null : Expected("an array of component ids or {\"componentId\": …, \"path\": …}", value),
        A2uiKind.Choice => property.Values.Contains(value.AsText(), StringComparer.Ordinal) ? null : "expected one of " + string.Join(", ", property.Values) + ".",
        A2uiKind.Options => value is JsonArray { Count: > 0 } options && options.All(o => o is JsonObject option && option["value"] is JsonValue && option["label"] is { } label && (label is JsonValue || IsExpression(label)))
            ? null
            : "expected a non-empty array of {\"label\": …, \"value\": \"…\"}.",
        A2uiKind.Tabs => value is JsonArray { Count: > 0 } tabs && tabs.All(t => t is JsonObject tab && tab["title"] is not null && tab["child"].AsText() is { Length: > 0 })
            ? null
            : "expected a non-empty array of {\"title\": …, \"child\": \"component id\"}.",
        A2uiKind.Action => IsAction(value) ? null : "expected {\"event\": {\"name\": …, \"context\": {…}}} or {\"functionCall\": {\"@call\": \"openUrl\", …}}.",
        A2uiKind.Icon => value.AsText() is not null || IsExpression(value) || (value is JsonObject icon && icon["svgPath"] is not null) ? null : Expected("an icon name", value),
        _ => null,
    };

    private static string Expected(string what, JsonNode value) => value is JsonObject o && (o.ContainsKey("path") || o.ContainsKey("call"))
        ? $"expected {what}; bindings and calls are written with \"@path\" and \"@call\"."
        : $"expected {what}, got {A2uiReader.Kind(value)}.";

    internal static bool IsExpression(JsonNode? value) =>
        value is JsonObject o && (o["@path"].AsText() is not null || o["@call"].AsText() is { Length: > 0 });

    private static bool IsChildList(JsonNode value) => value switch
    {
        JsonArray ids => ids.All(id => id.AsText() is { Length: > 0 }),
        JsonObject template => template["componentId"].AsText() is { Length: > 0 } && template["path"].AsText() is not null,
        _ => false,
    };

    private static bool IsAction(JsonNode value) => value is JsonObject action
        && ((action["event"] is JsonObject e && e["name"].AsText() is { Length: > 0 } && e["context"] is null or JsonObject)
            || (action["functionCall"] is JsonObject call && call["@call"].AsText() == "openUrl"));

    /// <summary>모르는 함수·빠진 인자·못 쓰는 정규식을 찾는다. <c>openUrl</c> 은 사용자가 누르는 <c>action</c> 안에서만 된다.</summary>
    private static string? CheckCalls(JsonNode? node, bool inAction)
    {
        switch (node)
        {
            case JsonArray array:
                return array.Select(v => CheckCalls(v, inAction)).FirstOrDefault(p => p is not null);
            case JsonObject o:
                if (o["@call"].AsText() is { } name)
                {
                    if (!FunctionTable.TryGetValue(name, out var required))
                    {
                        return $"Unknown function '{name}'. Use one of: {string.Join(", ", FunctionTable.Keys.Order(StringComparer.Ordinal))}.";
                    }

                    if (name == "openUrl" && !inAction)
                    {
                        return "openUrl can only be used in a Button action.";
                    }

                    var args = o["args"] as JsonObject;
                    if (required.FirstOrDefault(a => args?.ContainsKey(a) != true) is { } missing)
                    {
                        return $"Function '{name}' needs args.{missing}.";
                    }

                    if (name == "regex" && !A2uiFunctions.IsUsablePattern(args!["pattern"].AsText()))
                    {
                        return $"The regex pattern is not usable (at most {A2uiFunctions.MaxPattern} characters, no backreferences).";
                    }
                }

                return o.Select(p => CheckCalls(p.Value, inAction || p.Key is "functionCall")).FirstOrDefault(p => p is not null);
            default:
                return null;
        }
    }

    private static A2uiError Invalid(string message, string path, string surfaceId) => new(A2uiError.ValidationFailed, message, surfaceId, path);
}
