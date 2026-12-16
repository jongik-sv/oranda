using System.Text.Json;

namespace Oranda.Core.Ai.Manual;

/// <summary>
/// 명령 설명 한 줄(<c>site/command-help/&lt;영역&gt;.json</c> 의 항목).
/// </summary>
/// <param name="Id">명령 id(<c>oranda.view.themeDark</c>).</param>
/// <param name="Page">배정된 도움말 쪽 키(<c>scope.json</c> 의 page).</param>
/// <param name="Section">그 쪽의 h2 또는 h3 제목. 절 글에 명령 이름이 나와야 한다.</param>
/// <param name="What">무엇이 일어나는지 한 문장.</param>
/// <param name="When">쓸 수 있는 때(늘 되면 「언제나」).</param>
/// <param name="Words">사용자가 말할 법한 다른 말.</param>
public sealed record CommandHelp(string Id, string Page, string Section, string What, string When, IReadOnlyList<string> Words);

/// <summary>
/// 앱에 포함 리소스(<c>command-help/&lt;영역&gt;.json</c>)로 넣은 명령 설명표. 영역 = 명령 id 의 둘째 마디(<c>oranda.view.x</c> → <c>view.json</c>).
/// 처음 쓸 때 한 번 읽고(앱 시작에는 읽지 않는다) 스레드에 안전하다. 빈 <c>what</c>/<c>when</c>·겹친 id·영역이 다른 id 는
/// <see cref="InvalidOperationException"/> 으로 알린다.
/// </summary>
public static class CommandHelpTable
{
    private const string ResourcePrefix = "command-help/";

    private static readonly Lazy<IReadOnlyList<CommandHelp>> Loaded = new(LoadResources, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<Dictionary<string, CommandHelp>> ById = new(
        () => Loaded.Value.ToDictionary(h => h.Id, StringComparer.Ordinal), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>설명 전부(파일 이름 순, 파일 안 순서).</summary>
    public static IReadOnlyList<CommandHelp> All => Loaded.Value;

    /// <summary>명령 id 로 한 줄을 찾는다(없으면 null).</summary>
    public static CommandHelp? Find(string id) => ById.Value.GetValueOrDefault(id);

    /// <summary>한 파일을 읽는다. <paramref name="area"/> 는 파일 이름에서 확장자를 뺀 영역.</summary>
    public static IReadOnlyList<CommandHelp> Parse(string area, string json)
    {
        ArgumentNullException.ThrowIfNull(area);
        ArgumentNullException.ThrowIfNull(json);

        List<Raw?>? raws;
        try
        {
            raws = JsonSerializer.Deserialize<List<Raw?>>(json, Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"{area}.json 을 읽을 수 없다(최상위는 id·page·section·what·when·words 를 가진 객체의 배열): {ex.Message}", ex);
        }

        if (raws is null)
        {
            throw new InvalidOperationException($"{area}.json 이 비었다.");
        }

        var result = new List<CommandHelp>(raws.Count);
        foreach (var r in raws)
        {
            if (r is null)
            {
                throw new InvalidOperationException($"{area}.json: 배열에 null 항목이 있다.");
            }

            var id = r.Id?.Trim() ?? "";
            if (id.Length == 0)
            {
                throw new InvalidOperationException($"{area}.json: id 가 빈 줄이 있다.");
            }

            var parts = id.Split('.');
            if (parts.Length < 3 || parts[0] != "oranda" || !string.Equals(parts[1], area, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"{area}.json: {id} 는 이 파일의 영역이 아니다(id 의 둘째 마디가 파일 이름이어야 한다).");
            }

            foreach (var (field, value) in new[] { ("page", r.Page), ("section", r.Section), ("what", r.What), ("when", r.When) })
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    throw new InvalidOperationException($"{area}.json: {id} 의 {field} 가 비었다.");
                }
            }

            var words = (r.Words ?? []).Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).ToList();
            result.Add(new CommandHelp(id, r.Page!.Trim(), r.Section!.Trim(), r.What!.Trim(), r.When!.Trim(), words));
        }

        return result;
    }

    /// <summary>여러 파일(영역, 글)을 읽어 하나로 합친다. id 가 겹치면 알린다.</summary>
    public static IReadOnlyList<CommandHelp> Load(IEnumerable<(string Area, string Json)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var all = new List<CommandHelp>();
        foreach (var (area, json) in files)
        {
            foreach (var line in Parse(area, json))
            {
                if (!seen.Add(line.Id))
                {
                    throw new InvalidOperationException($"명령 설명 id 가 겹친다: {line.Id}");
                }

                all.Add(line);
            }
        }

        return all;
    }

    private static IReadOnlyList<CommandHelp> LoadResources()
    {
        var assembly = typeof(CommandHelpTable).Assembly;
        var files = new List<(string Area, string Json)>();
        foreach (var raw in assembly.GetManifestResourceNames())
        {
            var name = raw.Replace('\\', '/');
            if (name.StartsWith(ResourcePrefix, StringComparison.Ordinal) && name.EndsWith(".json", StringComparison.Ordinal))
            {
                files.Add((name[ResourcePrefix.Length..^".json".Length], ManualLibrary.ReadResource(assembly, raw)));
            }
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Area, b.Area));
        return Load(files);
    }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private sealed class Raw
    {
        public string? Id { get; set; }

        public string? Page { get; set; }

        public string? Section { get; set; }

        public string? What { get; set; }

        public string? When { get; set; }

        public List<string>? Words { get; set; }
    }
}
