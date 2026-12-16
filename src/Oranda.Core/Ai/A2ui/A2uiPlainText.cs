using System.Text;
using System.Text.Json.Nodes;

namespace Oranda.Core.Ai.A2ui;

/// <summary>
/// 화면을 글로 푼다: 복사·내보내기·보고서처럼 그릴 수 없는 곳에서 JSON 대신 쓴다. 단추는 <c>[글]</c>, 입력은 <c>이름: 값</c>,
/// 고르기는 <c>(•)</c>·<c>[x]</c> 로 적는다.
/// </summary>
public static class A2uiPlainText
{
    /// <summary>답 글 전체에서 블록만 글로 바꾼다. 블록이 없으면 온 글 그대로.</summary>
    /// <param name="answer">답 글.</param>
    /// <param name="unreadable">읽지 못한 블록 자리에 쓸 글.</param>
    public static string Flatten(string answer, string unreadable = "[A2UI]")
    {
        ArgumentNullException.ThrowIfNull(answer);
        if (!A2uiSplitter.MayHaveBlock(answer))
        {
            return answer;
        }

        var parts = A2uiSplitter.Split(answer);
        if (!parts.Any(p => p.IsBlock))
        {
            return answer;
        }

        var conversation = new A2uiConversation();
        var texts = new List<string>();
        foreach (var part in parts)
        {
            if (part.Text is { } text)
            {
                texts.Add(text);
                continue;
            }

            var block = part.Closed ? conversation.Apply(part.Json!) : null;
            texts.AddRange(block is { Error: null } ? block.Created.Concat(block.Updated).Select(s => Render(s)) : [unreadable]);
        }

        return string.Join("\n\n", texts.Where(t => t.Length > 0));
    }

    /// <summary>화면 하나를 지금 값으로 푼다.</summary>
    public static string Render(A2uiSurface surface)
    {
        ArgumentNullException.ThrowIfNull(surface);
        var writer = new Writer(surface);
        return surface.Root is { } root ? string.Join('\n', writer.Lines(root, new A2uiScope(surface), 0)) : string.Empty;
    }

    private sealed class Writer(A2uiSurface surface)
    {
        private int _count;

        public List<string> Lines(string? id, A2uiScope scope, int depth) =>
            id is not null && surface.Find(id) is { } component ? Lines(component, scope, depth) : [];

        public List<string> Lines(A2uiComponent c, A2uiScope scope, int depth)
        {
            if (depth > A2uiLimits.Depth || ++_count > A2uiLimits.RenderedComponents)
            {
                return [];
            }

            switch (c.Type)
            {
                case "Text":
                    return Split(scope.Text(c["text"]));
                case "Image":
                    return Split("[" + Join(scope.Text(c["description"]), Url(scope.Text(c["url"]))) + "]");
                case "Video" or "AudioPlayer":
                    return Split("[" + Join(scope.Text(c["description"]), Url(scope.Text(c["url"]))) + "]");
                case "Divider":
                    return ["---"];
                case "Card":
                    return Lines(c["child"].AsText(), scope, depth + 1);
                case "Modal":
                    return [.. Lines(c["trigger"].AsText(), scope, depth + 1), .. Indent(Lines(c["content"].AsText(), scope, depth + 1))];
                case "Button":
                    return ["[" + string.Join(' ', Lines(c["child"].AsText(), scope, depth + 1)) + "]"];
                case "Row":
                    return Row(Children(c, scope, depth));
                case "Column" or "List":
                    return [.. Children(c, scope, depth).SelectMany(lines => lines)];
                case "Tabs":
                    return
                    [
                        .. ((JsonArray)c["tabs"]!).OfType<JsonObject>().SelectMany(tab =>
                            (List<string>)["[" + scope.Text(tab["title"]) + "]", .. Indent(Lines(tab["child"].AsText(), scope, depth + 1))]),
                    ];
                case "CheckBox":
                    return [(scope.Flag(Value(c, scope)) ? "[x] " : "[ ] ") + scope.Text(c["label"])];
                case "ChoicePicker":
                    return Choices(c, scope);
                case "TextField" or "Slider" or "DateTimeInput":
                    return [Join(scope.Text(c["label"]), scope.Text(Value(c, scope)))];
                default:
                    return [];
            }
        }

        private IEnumerable<List<string>> Children(A2uiComponent c, A2uiScope scope, int depth)
        {
            switch (c["children"])
            {
                case JsonArray ids:
                    return [.. ids.Select(id => Lines(id.AsText(), scope, depth + 1))];
                case JsonObject template when template["path"].AsText() is { } path && scope.Read(path) is JsonArray items:
                    return [.. Enumerable.Range(0, Math.Min(items.Count, A2uiLimits.ListItems)).Select(i => Lines(template["componentId"].AsText(), scope.Item(path, i), depth + 1))];
                default:
                    return [];
            }
        }

        private static List<string> Row(IEnumerable<List<string>> children)
        {
            var cells = children.Where(c => c.Count > 0).ToList();
            return cells.All(c => c.Count == 1) && cells.Count > 0
                ? [string.Join("  ", cells.Select(c => c[0]))]
                : [.. cells.SelectMany(c => c)];
        }

        private static List<string> Choices(A2uiComponent c, A2uiScope scope)
        {
            var chosen = scope.Strings(Value(c, scope));
            var many = c["variant"].AsText() == "multipleSelection";
            var label = scope.Text(c["label"]);
            var options = ((JsonArray)c["options"]!).OfType<JsonObject>().Select(o =>
                (chosen.Contains(o["value"].ToDisplay(), StringComparer.Ordinal) ? many ? "[x] " : "(•) " : many ? "[ ] " : "( ) ") + scope.Text(o["label"]));
            return [.. label.Length > 0 ? (string[])[label] : [], .. Indent([.. options])];
        }

        private static JsonNode? Value(A2uiComponent c, A2uiScope scope) => scope.Evaluate(c["value"]) ?? c[A2uiSurface.DefaultKey];

        private static string Join(string label, string value) => label.Length == 0 ? value : label + ": " + value;

        /// <summary><c>data:</c> 주소는 글로 쓸모가 없고 길다.</summary>
        private static string Url(string url) => url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? "data:…" : url;

        private static List<string> Split(string text) => [.. text.ReplaceLineEndings("\n").Split('\n')];

        private static List<string> Indent(List<string> lines) => lines.ConvertAll(l => "  " + l);
    }
}
