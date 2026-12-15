using System.Text.Json;
using System.Text.Json.Serialization;

namespace Oranda.Core.Ai.Wiki.Register;

/// <summary>개인 SQL 위키 설정 파일(<c>oranda-wiki.json</c>).</summary>
/// <param name="Version">형식 버전.</param>
/// <param name="Kind">위키 종류. 항상 <c>karpathy</c>.</param>
/// <param name="Area">업무 이름.</param>
/// <param name="Modules">모듈 이름들. 읽을 때 <see cref="SqlWikiLayout.IsModuleName"/> 에 맞지 않는 이름은 뺀다(순서는 그대로).</param>
/// <param name="Db">DB 종류(<c>oracle</c> 또는 <c>tibero</c>).</param>
/// <param name="MainWikiFolder">참고할 팀 위키 폴더. 없으면 null.</param>
/// <param name="TimeoutSeconds">AI 실행 제한 시간(초).</param>
public sealed record SqlWikiConfig(
    int Version, string Kind, string Area, IReadOnlyList<string> Modules, string Db, string? MainWikiFolder, int TimeoutSeconds)
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>JSON 으로 쓴다(들여쓰기, camelCase).</summary>
    public static string Write(SqlWikiConfig config) => JsonSerializer.Serialize(config, WriteOptions).Replace("\r\n", "\n") + "\n";

    /// <summary>읽는다. 형식이 틀리면 null. 시간 제한이 없거나 범위 밖이면 기본값. 모듈 이름으로 쓸 수 없는 모듈은 뺀다.</summary>
    public static SqlWikiConfig? Read(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) return null;
            if (!r.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var version)) return null;
            var kind = Str(r, "kind");
            var area = Str(r, "area");
            var db = Str(r, "db");
            if (kind is null || area is null || db is null) return null;

            var modules = new List<string>();
            if (r.TryGetProperty("modules", out var m))
            {
                if (m.ValueKind != JsonValueKind.Array) return null;
                foreach (var item in m.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String) return null;
                    var name = item.GetString();
                    if (SqlWikiLayout.IsModuleName(name)) modules.Add(name!); // 손으로 고친 설정의 ../x·a b 같은 이름은 쓰지 않는다

                }
            }

            var timeout = AiWikiSettings.DefaultTimeoutSeconds;
            if (r.TryGetProperty("timeoutSeconds", out var t) && t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var sec)
                && sec >= AiWikiSettings.MinTimeoutSeconds && sec <= AiWikiSettings.MaxTimeoutSeconds)
                timeout = sec;

            return new SqlWikiConfig(version, kind, area, modules, db, Str(r, "mainWikiFolder"), timeout);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Str(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
}
