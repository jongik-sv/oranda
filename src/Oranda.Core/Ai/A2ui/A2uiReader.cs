using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>블록의 JSON(메시지 배열 또는 메시지 하나)을 A2UI v1.0 메시지로 읽고 검사한다. 틀린 곳이 있으면 첫 까닭만 돌려준다.</summary>
public static class A2uiReader
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 64,
    };

    private static readonly string[] Envelopes =
        ["createSurface", "updateComponents", "updateDataModel", "deleteSurface", "callRendererFunction", "agentFunctionResponse"];

    public static A2uiReadResult Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > A2uiLimits.BlockCharacters)
        {
            return Fail(new A2uiError(A2uiError.LimitExceeded, $"The block is longer than {A2uiLimits.BlockCharacters} characters."));
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: Options);
            Touch(root);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            return Fail(new A2uiError(A2uiError.InvalidJson, "The block is not valid JSON: " + ex.Message));
        }

        var items = root is JsonArray array ? array.ToList() : [root];
        if (items.Count == 0)
        {
            return Fail(new A2uiError(A2uiError.ValidationFailed, "The block holds no messages.", Path: "/"));
        }

        var messages = new List<A2uiMessage>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var prefix = root is JsonArray ? "/" + i : string.Empty;
            if (ReadMessage(items[i], prefix, messages) is { } error)
            {
                return Fail(error);
            }
        }

        return new A2uiReadResult(messages, null);
    }

    private static A2uiReadResult Fail(A2uiError error) => new([], error);

    /// <summary><see cref="JsonObject"/> 는 처음 볼 때 이름 겹침을 알린다: 나중에 그리다 던지지 않게 여기서 모두 훑는다.</summary>
    private static void Touch(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (_, value) in o)
                {
                    Touch(value);
                }

                break;
            case JsonArray a:
                foreach (var value in a)
                {
                    Touch(value);
                }

                break;
        }
    }

    private static A2uiError? ReadMessage(JsonNode? node, string prefix, List<A2uiMessage> messages)
    {
        if (node is not JsonObject message)
        {
            return Invalid("Each message must be a JSON object.", prefix);
        }

        if (message["version"] is { } version && version.AsText() is not ("1.0" or "v1.0"))
        {
            return Invalid("Only A2UI version \"1.0\" is supported.", prefix + "/version");
        }

        var names = Envelopes.Where(message.ContainsKey).ToList();
        if (names.Count != 1)
        {
            return Invalid("A message must have exactly one of: createSurface, updateComponents, updateDataModel, deleteSurface.", prefix);
        }

        var name = names[0];
        var path = prefix + "/" + name;
        if (name is "callRendererFunction" or "agentFunctionResponse")
        {
            return Invalid($"{name} is not supported by this renderer.", path);
        }

        if (message[name] is not JsonObject body)
        {
            return Invalid($"{name} must be an object.", path);
        }

        if (body["surfaceId"].AsText() is not { Length: > 0 } surfaceId)
        {
            return Invalid("surfaceId is required and must be a string.", path + "/surfaceId");
        }

        switch (name)
        {
            case "createSurface":
            {
                var components = new List<A2uiComponent>();
                if (body.ContainsKey("components") && ReadComponents(body["components"], surfaceId, path, components) is { } error)
                {
                    return error;
                }

                if (body["dataModel"] is { } model and not JsonObject)
                {
                    return Invalid($"dataModel must be an object, got {Kind(model)}.", path + "/dataModel", surfaceId);
                }

                messages.Add(new A2uiCreateSurface(surfaceId, components, body["dataModel"]?.DeepClone(), body["sendDataModel"].AsBoolean() == true));
                return null;
            }

            case "updateComponents":
            {
                var components = new List<A2uiComponent>();
                if (ReadComponents(body["components"], surfaceId, path, components) is { } error)
                {
                    return error;
                }

                messages.Add(new A2uiUpdateComponents(surfaceId, components));
                return null;
            }

            case "updateDataModel":
                if (!body.ContainsKey("value"))
                {
                    return Invalid("value is required (use null to delete the value at path).", path + "/value", surfaceId);
                }

                messages.Add(new A2uiUpdateDataModel(surfaceId, body["path"].AsText() ?? "/", body["value"]?.DeepClone()));
                return null;

            default:
                messages.Add(new A2uiDeleteSurface(surfaceId));
                return null;
        }
    }

    private static A2uiError? ReadComponents(JsonNode? node, string surfaceId, string path, List<A2uiComponent> components)
    {
        path += "/components";
        if (node is not JsonArray { Count: > 0 } array)
        {
            return Invalid("components must be a non-empty array.", path, surfaceId);
        }

        if (array.Count > A2uiLimits.Components)
        {
            return new A2uiError(A2uiError.LimitExceeded, $"A surface can hold at most {A2uiLimits.Components} components.", surfaceId, path);
        }

        for (var i = 0; i < array.Count; i++)
        {
            var at = path + "/" + i;
            if (array[i] is not JsonObject item)
            {
                return Invalid("A component must be an object.", at, surfaceId);
            }

            if (item["id"].AsText() is not { Length: > 0 } id)
            {
                return Invalid("id is required and must be a string.", at + "/id", surfaceId);
            }

            if (item["component"].AsText() is not { Length: > 0 } type)
            {
                return Invalid("component is required and must be the name of a catalog component.", at + "/component", surfaceId);
            }

            var component = new A2uiComponent(id, type, (JsonObject)item.DeepClone());
            if (A2uiCatalog.Validate(component, at, surfaceId) is { } error)
            {
                return error;
            }

            components.Add(component);
        }

        return null;
    }

    private static A2uiError Invalid(string message, string path, string? surfaceId = null) =>
        new(A2uiError.ValidationFailed, message, surfaceId, path.Length == 0 ? "/" : path);

    internal static string Kind(JsonNode? node) => node switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        _ => node.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            _ => "boolean",
        },
    };
}
