using System.Globalization;
using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>검사에 걸린 까닭 하나. <paramref name="Message"/> 가 없으면 <paramref name="Code"/>(함수 이름)로 앱이 글을 정한다.</summary>
public sealed record A2uiCheckFailure(string Code, string? Message, bool IsError = true);

/// <summary>
/// 값을 읽는 범위: 화면의 데이터 모델과 지금 자리(목록 틀 안이면 그 줄). 글자 그대로의 값, <c>@path</c>, <c>@call</c> 을 값으로 바꾼다.
/// </summary>
public sealed class A2uiScope
{
    /// <summary>함수가 함수를 부르는 깊이.</summary>
    private const int MaxNesting = 30;

    private int _nesting;

    public A2uiScope(A2uiSurface surface, string path = "/", int? index = null)
    {
        ArgumentNullException.ThrowIfNull(surface);
        Surface = surface;
        Path = path;
        Index = index;
    }

    public A2uiSurface Surface { get; }

    /// <summary>뿌리 기준 지금 자리.</summary>
    public string Path { get; }

    /// <summary>목록 틀 안이면 몇 번째 줄인가(0부터).</summary>
    public int? Index { get; }

    /// <summary>목록 틀의 한 줄 범위.</summary>
    public A2uiScope Item(string listPath, int index) =>
        new(Surface, A2uiPointer.Resolve(A2uiPointer.Resolve(Path, listPath), index.ToString(CultureInfo.InvariantCulture)), index);

    /// <summary>바인딩이면 뿌리 기준 자리, 아니면 null.</summary>
    public string? BoundPath(JsonNode? value) =>
        value is JsonObject o && o["@path"].AsText() is { } path ? A2uiPointer.Resolve(Path, path) : null;

    public JsonNode? Read(string path) => Surface.Get(A2uiPointer.Resolve(Path, path));

    /// <summary>값으로 바꾼다. 배열·객체 안의 바인딩도 바꾼다(누를 때 보내는 <c>context</c>).</summary>
    public JsonNode? Evaluate(JsonNode? value)
    {
        switch (value)
        {
            case JsonObject o when o["@path"].AsText() is { } path:
                return Read(path)?.DeepClone();
            case JsonObject o when o["@call"].AsText() is { } name:
                return Call(name, o["args"] as JsonObject);
            case JsonObject o:
                var copy = new JsonObject();
                foreach (var (key, item) in o)
                {
                    copy[key.StartsWith("@@", StringComparison.Ordinal) ? key[1..] : key] = Evaluate(item);
                }

                return copy;
            case JsonArray a:
                return new JsonArray([.. a.Select(Evaluate)]);
            default:
                return value?.DeepClone();
        }
    }

    public string Text(JsonNode? value) => Evaluate(value).ToDisplay();

    public double? Number(JsonNode? value) => Evaluate(value).AsNumber();

    public bool Flag(JsonNode? value) => Evaluate(value).ToBoolean();

    public IReadOnlyList<string> Strings(JsonNode? value) => Evaluate(value).ToStrings();

    internal JsonNode? Call(string name, JsonObject? args)
    {
        if (_nesting >= MaxNesting)
        {
            return null;
        }

        _nesting++;
        try
        {
            return A2uiFunctions.Call(this, name, args ?? []);
        }
        finally
        {
            _nesting--;
        }
    }

    /// <summary>부품의 <c>@checks</c> 중 걸린 것. 모두 지나면 빈 목록.</summary>
    public IReadOnlyList<A2uiCheckFailure> FailedChecks(A2uiComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        if (component["@checks"] is not JsonArray rules)
        {
            return [];
        }

        var failures = new List<A2uiCheckFailure>();
        foreach (var rule in rules.OfType<JsonObject>())
        {
            var condition = rule["condition"];
            var result = Evaluate(condition);
            if (result.ToBoolean())
            {
                continue;
            }

            var own = rule["message"].AsText();
            var given = (result as JsonObject)?["message"].AsText();
            var code = (condition as JsonObject)?["@call"].AsText() ?? string.Empty;
            var isPath = code.Length == 0;
            var severity = (result as JsonObject)?["severity"].AsText();
            failures.Add(new A2uiCheckFailure(code, isPath ? given ?? own : own ?? given, severity is null or "error"));
        }

        return failures;
    }
}
