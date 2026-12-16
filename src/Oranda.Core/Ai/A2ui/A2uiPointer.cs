using System.Globalization;
using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>데이터 모델 자리(JSON Pointer, RFC 6901). <c>/</c> 로 시작하면 뿌리부터, 아니면 지금 범위부터다.</summary>
public static class A2uiPointer
{
    /// <summary>배열 자리에 쓸 때 늘릴 수 있는 길이.</summary>
    private const int MaxIndex = 10_000;

    /// <summary>범위 안의 자리를 뿌리 기준 자리로 만든다. 겹친 빗금과 끝 빗금을 정리한다.</summary>
    public static string Resolve(string scope, string path)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(path);
        var text = path.StartsWith('/') ? path : path is "" or "." ? scope : scope + "/" + path;
        return "/" + string.Join('/', text.Split('/', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>이름 하나를 자리 조각으로 쓸 수 있게 한다.</summary>
    public static string Escape(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
    }

    public static JsonNode? Get(JsonNode? root, string path)
    {
        var node = root;
        foreach (var key in Keys(path))
        {
            node = node switch
            {
                JsonObject o => o[key],
                JsonArray a when Index(key) is { } i && i < a.Count => a[i],
                _ => null,
            };
            if (node is null)
            {
                return null;
            }
        }

        return node;
    }

    /// <summary>값을 쓴다. null 이면 그 이름을 지운다. 값은 복사해 넣는다.</summary>
    public static bool Set(ref JsonNode? root, string path, JsonNode? value)
    {
        var keys = Keys(path);
        if (keys.Length == 0)
        {
            root = value?.DeepClone() ?? new JsonObject();
            return true;
        }

        root ??= new JsonObject();
        var node = root;
        for (var i = 0; i < keys.Length - 1; i++)
        {
            var next = node switch
            {
                JsonObject o => o[keys[i]],
                JsonArray a when Index(keys[i]) is { } at && at < a.Count => a[at],
                _ => null,
            };
            if (next is null)
            {
                if (value is null)
                {
                    return true; // 지울 것이 없다
                }

                next = Index(keys[i + 1]) is not null ? new JsonArray() : new JsonObject();
                if (!Put(node, keys[i], next))
                {
                    return false;
                }
            }

            node = next;
        }

        return Put(node, keys[^1], value?.DeepClone());
    }

    private static bool Put(JsonNode node, string key, JsonNode? value)
    {
        switch (node)
        {
            case JsonObject o when value is null:
                o.Remove(key);
                return true;
            case JsonObject o:
                o[key] = value;
                return true;
            case JsonArray a when key == "-":
                a.Add(value);
                return true;
            case JsonArray a when Index(key) is { } i:
                while (a.Count <= i)
                {
                    a.Add(null);
                }

                a[i] = value;
                return true;
            default:
                return false; // 글·수 아래에는 쓸 수 없다
        }
    }

    private static string[] Keys(string path) =>
    [
        .. path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(k => k.Contains('~') ? k.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal) : k),
    ];

    private static int? Index(string key) =>
        int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i <= MaxIndex ? i : null;
}
