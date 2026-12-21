using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Oranda.Core.Ai.Schemas;

namespace Oranda.Core.Ai.Gate;

// 인자 정리(스키마에 선언된 키만 정확히 골라 새 객체로 복사)와 감사 기록용 인자 요약.
public sealed partial class AgentGate
{
    /// <summary>인자 문자열 한 개의 최대 길이. 넘으면 거부한다(분석기·DB 세션에 거대한 글을 보내지 않는다).</summary>
    private const int MaxArgumentChars = 20_000;

    /// <summary>스키마 글 → 읽은 스키마. 이름이 아니라 글로 찾는다: 앱 안 실행 도구(AssistantRunTools)는 외부 도구와 이름이 같고 인자가 다르다.</summary>
    private static readonly ConcurrentDictionary<string, ToolSchema> Schemas = new(StringComparer.Ordinal);

    /// <summary>
    /// 호출 인자를 도구 스키마(<see cref="AgentToolDefinition.InputSchemaJson"/>)에 맞춰 <paramref name="clean"/> 에 옮긴다.
    /// 스키마에 선언된 최상위 키를 대소문자까지 정확히 맞춰 복사본으로 담고, 선언되지 않은 키(대소문자만 다른 키 포함)·빠진 필수 키·틀린 타입은 거부한다.
    /// 거부해도 선언된 키는 <paramref name="clean"/> 에 남겨 감사 기록의 인자 요약에 쓴다. 통과하면 null.
    /// </summary>
    private static GateOutcome? CleanArguments(AgentToolDefinition tool, JsonNode? arguments, JsonObject clean)
    {
        JsonObject source;
        if (arguments is null)
        {
            source = [];
        }
        else if (arguments is JsonObject obj)
        {
            source = obj;
        }
        else
        {
            return Deny("invalid_arguments", "The tool arguments must be a JSON object.");
        }

        var schema = Schemas.GetOrAdd(tool.InputSchemaJson, ToolSchema.Parse);
        var given = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        string? undeclared = null;
        foreach (var pair in source)
        {
            given[pair.Key] = pair.Value;
            if (undeclared is null && !schema.ByName.ContainsKey(pair.Key))
            {
                undeclared = pair.Key;
            }
        }

        // 스키마 순서대로 옮긴다. 선택 키의 null 은 「없음」으로 본다(모델이 비워 둔 칸을 null 로 채우는 일이 흔하다).
        foreach (var property in schema.Properties)
        {
            if (given.TryGetValue(property.Name, out var value) && value is not null)
            {
                clean[property.Name] = value.DeepClone();
            }
        }

        if (undeclared is not null)
        {
            return Deny("invalid_arguments", $"Unknown argument '{Clip(undeclared, 40)}'. Use only the arguments declared by the tool schema, spelled exactly.");
        }

        foreach (var property in schema.Properties)
        {
            if (!clean.TryGetPropertyValue(property.Name, out var value))
            {
                if (property.Required)
                {
                    return Deny("invalid_arguments", $"The argument '{property.Name}' is required.");
                }

                continue;
            }

            if (property.Validate(value) is { } problem)
            {
                return Deny("invalid_arguments", $"The argument '{property.Name}' {problem}.");
            }

            // 글 한도: 스키마의 maxLength(앱 도구의 긴 글 인자) 또는 기본 MaxArgumentChars.
            var limit = property.MaxLength ?? MaxArgumentChars;
            if (HasLongString(value, limit))
            {
                return Deny("invalid_arguments", $"The argument '{property.Name}' contains a text longer than {limit} characters.");
            }

            if (property.Name == AgentFields.SqlId && !(value is JsonValue id && id.TryGetValue<string>(out var idText) && SqlIdPattern().IsMatch(idText)))
            {
                return Deny("invalid_arguments", "The argument 'sql_id' must be 13 lowercase letters or digits.");
            }
        }

        return null;
    }

    [GeneratedRegex(@"\A[0-9a-z]{13}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SqlIdPattern();

    /// <summary>SQL 글을 인자로 받거나(<c>sql</c>·<c>variants[].sql</c>) 결과에 SQL 글·술어를 싣는 도구. 리터럴 가림이 필요하면 사전이 있어야 쓸 수 있다.</summary>
    private static bool TouchesSql(string toolName) =>
        toolName is AgentToolNames.ExplainPlan or AgentToolNames.GetCursorPlan or AgentToolNames.GetTuningContext or AgentToolNames.BenchmarkQueries
            or AgentToolNames.GetAwrPlan or AppToolNames.Query or AppToolNames.GetDdl or AppToolNames.GetSource;

    /// <summary>
    /// <c>sql</c>·<c>variants[].sql</c> 의 자리표시(<c>:v1</c>)를 원래 글로 되돌려 <paramref name="clean"/> 에 넣는다.
    /// 사전의 모양인데 사전에 없는 자리표시가 있으면 <c>literal_unknown</c> 으로 거부한다(LLM 이 지어낸 값을 실행하지 않는다).
    /// </summary>
    private GateOutcome? RestoreLiterals(CallState state, LiteralVault vault)
    {
        var clean = state.Clean;
        state.PlaceholderCount = 0;
        if (TryGetString(clean, AgentFields.Sql, out var sql))
        {
            // 감사 요약은 LLM 이 보낸 가린 글 기준이다: 되돌리기 전에 길이와 자리표시 사용 수를 적어 둔다.
            state.MaskedSqlLength = sql.Length;
            state.PlaceholderCount += CountPlaceholders(sql, vault);
            var restored = _masker!.Restore(sql, vault);
            if (!restored.Succeeded)
            {
                return UnknownLiteral(restored);
            }

            clean[AgentFields.Sql] = JsonValue.Create(restored.Text);
        }

        if (clean[AgentFields.Variants] is JsonArray variants)
        {
            foreach (var item in variants)
            {
                if (item is JsonObject variant && TryGetString(variant, AgentFields.Sql, out var variantSql))
                {
                    state.PlaceholderCount += CountPlaceholders(variantSql, vault);
                    var restored = _masker!.Restore(variantSql, vault);
                    if (!restored.Succeeded)
                    {
                        return UnknownLiteral(restored);
                    }

                    variant[AgentFields.Sql] = JsonValue.Create(restored.Text);
                }
            }
        }

        return null;
    }

    /// <summary>글에 나온 이 사전의 자리표시(<c>:v1</c> 꼴) 개수. 같은 자리표시가 여러 번 나오면 나온 만큼 센다.</summary>
    private static int CountPlaceholders(string text, LiteralVault vault) =>
        Regex.Count(text, @"(?<![\w:]):" + Regex.Escape(vault.Prefix) + @"\d+(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static GateOutcome UnknownLiteral(SqlRestoreResult restored) =>
        Deny(
            "literal_unknown",
            $"The SQL uses the placeholder '{Clip(restored.UnknownPlaceholder, 40)}' that this request did not create; use only the placeholders that appear in the statement you were given.");

    private static bool HasLongString(JsonNode? node, int limit)
    {
        switch (node)
        {
            case JsonValue value:
                return value.TryGetValue<string>(out var text) && text.Length > limit;
            case JsonArray array:
                return array.Any(item => HasLongString(item, limit));
            case JsonObject obj:
                return obj.Any(pair => HasLongString(pair.Value, limit));
            default:
                return false;
        }
    }

    /// <summary>
    /// 감사 기록 <c>arguments</c> 열의 요약: <c>키=값</c> 쉼표 나열. SQL 글은 절대 넣지 않고 <c>sql=&lt;N chars&gt;</c> 로 길이만, 변형 배열은 개수만 적는다.
    /// 객체 인자는 해석된 <c>OWNER.NAME</c>(없으면 원래 값 앞 100자)이다. 전체 400자 제한.
    /// </summary>
    /// <param name="bindsNamesOnly">
    /// 참이면 <c>binds</c> 를 값 없이 <c>{이름:형식}</c> 로 적는다(운영 접속, 결정 ② 2026-11-24 — 예: <c>binds={PAK_PST_DD:date}</c>).
    /// 형식 = <c>{"value","type"}</c> 의 type, 아니면 값의 꼴(글 varchar2·숫자 number·참거짓 boolean·null).
    /// </param>
    private static string? SummarizeArguments(CallState state, bool bindsNamesOnly = false)
    {
        if (state.Clean.Count == 0 && !state.LiteralMasking && !state.LocalAi && !state.ReportedOutsideGrant && state.UserFunctionCount == 0 && state.FirstSubstitution is null)
        {
            return null;
        }

        // 가림 표시는 400자 제한에 잘리지 않도록 맨 앞에 둔다.
        var parts = new List<string>();
        if (state.LocalAi)
        {
            parts.Add("data=local_ai");
        }

        if (state.ReportedOutsideGrant)
        {
            parts.Add("connection=outside_grant");
        }

        if (state.UserFunctionCount > 0)
        {
            parts.Add("user_functions=" + state.UserFunctionCount.ToString(CultureInfo.InvariantCulture));
        }

        if (state.FirstSubstitution is not null)
        {
            parts.Add("substituted=cursor_stats");
        }

        if (state.LiteralMasking)
        {
            parts.Add("literals=masked");
            if (state.PlaceholderCount is { } placeholders)
            {
                parts.Add("placeholders=" + placeholders.ToString(CultureInfo.InvariantCulture));
            }
        }

        foreach (var pair in state.Clean)
        {
            var key = pair.Key;
            var value = pair.Value;
            string text;
            if (key == AgentFields.Sql)
            {
                // 되돌린 뒤의 길이는 원문 길이를 드러낸다: 가림이 켜져 있으면 LLM 이 보낸 가린 글의 길이를 적는다.
                text = state.MaskedSqlLength is { } maskedLength ? $"<{maskedLength} chars>"
                    : value is JsonValue v && v.TryGetValue<string>(out var sql) ? $"<{sql.Length} chars>" : "<invalid>";
            }
            else if (key == AgentFields.Variants)
            {
                text = value is JsonArray array ? array.Count.ToString(CultureInfo.InvariantCulture) : "<invalid>";
            }
            else if (key == AppFields.Binds && bindsNamesOnly)
            {
                text = Clip(BindNamesAndTypes(value), AuditValueMaxChars);
            }
            else if ((key == AgentFields.ObjectName || key == AgentFields.Table) && state.Resolved.TryGetValue(key, out var resolved))
            {
                text = Clip(resolved.Owner + "." + resolved.Name, AuditValueMaxChars);
            }
            else
            {
                text = Clip(Render(value), AuditValueMaxChars);
            }

            parts.Add(key + "=" + text);
        }

        var summary = string.Join(", ", parts);
        return summary.Length > AuditArgumentsMaxChars ? summary[..AuditArgumentsMaxChars] : summary;
    }

    /// <summary>
    /// 앱 도구 4개(<see cref="AssistantTools"/>)의 감사 요약. 사람이 대화에 친 글이 모델을 거쳐 인자로 올 수 있으므로 <c>query</c>·<c>value</c>·<c>section</c> 은
    /// 길이만 적고, <c>id</c>·<c>key</c>·<c>page</c> 는 식별자 꼴일 때만 그대로 적는다(바뀐 값은 처리자가 <see cref="AgentToolOutput.AuditNote"/> 로 남긴다).
    /// 이 도구들의 인자는 가리지 않으므로 <c>literals=masked</c> 를 붙이지 않는다.
    /// </summary>
    private static string? SummarizeAssistantArguments(CallState state)
    {
        var parts = new List<string>();
        if (state.LocalAi)
        {
            parts.Add("data=local_ai");
        }

        foreach (var pair in state.Clean)
        {
            parts.Add(pair.Key + "=" + AssistantAuditText(pair.Key, pair.Value));
        }

        return parts.Count == 0 ? null : Clip(string.Join(", ", parts), AuditArgumentsMaxChars);
    }

    // 거부된 호출의 인자도 여기로 오므로 형이 틀린 값은 내용을 적지 않는다.
    private static string AssistantAuditText(string key, JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return "<invalid>";
        }

        if (key == AssistantFields.Limit)
        {
            return value.TryGetValue<int>(out var number) ? number.ToString(CultureInfo.InvariantCulture) : "<invalid>";
        }

        if (!value.TryGetValue<string>(out var text))
        {
            return "<invalid>";
        }

        return key is AssistantFields.Id or AssistantFields.Key or AssistantFields.Page && AssistantIdPattern().IsMatch(text)
            ? text
            : $"<{text.Length} chars>";
    }

    // 상한은 AuditValueMaxChars 와 같다(자르지 않고 길이로 적는다).
    [GeneratedRegex(@"\A[A-Za-z0-9._/\-]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AssistantIdPattern();

    /// <summary><c>binds</c> 의 이름과 형식만(값 없음): <c>{ID:number,FROM_DT:date}</c>. 객체가 아니면 <c>&lt;invalid&gt;</c>.</summary>
    internal static string BindNamesAndTypes(JsonNode? binds)
    {
        if (binds is not JsonObject obj)
        {
            return "<invalid>";
        }

        static string TypeOf(JsonNode? value) => value switch
        {
            JsonObject typed when typed["type"] is JsonValue t && t.TryGetValue<string>(out var name) => name.Trim().ToLowerInvariant(),
            JsonObject typed => TypeOf(typed["value"]),
            null => "null",
            JsonValue v => v.GetValueKind() switch
            {
                JsonValueKind.String => "varchar2",
                JsonValueKind.Number => "number",
                JsonValueKind.True or JsonValueKind.False => "boolean",
                _ => "null",
            },
            _ => "invalid",
        };

        return "{" + string.Join(",", obj.Select(p => p.Key.Trim().TrimStart(':') + ":" + TypeOf(p.Value))) + "}";
    }

    private static string Render(JsonNode? node) => node switch
    {
        null => string.Empty,
        JsonValue value when value.TryGetValue<string>(out var s) => s,
        JsonArray array => string.Join('|', array.Select(Render)),
        _ => node.ToJsonString(),
    };

    /// <summary>스키마에서 게이트가 쓰는 부분: 최상위 속성의 타입·필수·범위.</summary>
    private sealed class ToolSchema
    {
        private ToolSchema(IReadOnlyList<SchemaProperty> properties)
        {
            Properties = properties;
            ByName = properties.ToDictionary(p => p.Name, StringComparer.Ordinal);
        }

        public IReadOnlyList<SchemaProperty> Properties { get; }

        public Dictionary<string, SchemaProperty> ByName { get; }

        public static ToolSchema Parse(string json)
        {
            var root = JsonNode.Parse(json)!.AsObject();
            var required = new HashSet<string>(StringComparer.Ordinal);
            if (root["required"] is JsonArray requiredArray)
            {
                foreach (var item in requiredArray)
                {
                    required.Add(item!.GetValue<string>());
                }
            }

            var properties = new List<SchemaProperty>();
            foreach (var pair in root["properties"]!.AsObject())
            {
                properties.Add(SchemaProperty.Parse(pair.Key, pair.Value!.AsObject(), required.Contains(pair.Key)));
            }

            return new ToolSchema(properties);
        }
    }

    private sealed class SchemaProperty
    {
        private SchemaProperty(string name, string type, bool required)
        {
            Name = name;
            Type = type;
            Required = required;
        }

        public string Name { get; }

        public string Type { get; }

        public bool Required { get; }

        private string? ItemType { get; init; }

        private long? Minimum { get; init; }

        private long? Maximum { get; init; }

        private int? MinItems { get; init; }

        private int? MaxItems { get; init; }

        /// <summary>글 최대 길이(<c>maxLength</c>). 없으면 게이트 기본 한도.</summary>
        public int? MaxLength { get; init; }

        /// <summary>글 값이 이 중 하나여야 한다(<c>enum</c>). 없으면 null.</summary>
        private IReadOnlyList<string>? Allowed { get; init; }

        public static SchemaProperty Parse(string name, JsonObject node, bool required) =>
            new(name, node["type"]?.GetValue<string>() ?? "string", required)
            {
                ItemType = node["items"]?["type"]?.GetValue<string>(),
                Minimum = node["minimum"]?.GetValue<long>(),
                Maximum = node["maximum"]?.GetValue<long>(),
                MinItems = node["minItems"]?.GetValue<int>(),
                MaxItems = node["maxItems"]?.GetValue<int>(),
                MaxLength = node["maxLength"]?.GetValue<int>(),
                Allowed = node["enum"] is JsonArray values && node["type"]?.GetValue<string>() is null or "string"
                    ? [.. values.Select(v => v!.GetValue<string>())]
                    : null,
            };

        /// <summary>값이 스키마에 맞는지 본다. 어긋나면 「…해야 한다」 꼴의 영어 구절, 맞으면 null.</summary>
        public string? Validate(JsonNode? value)
        {
            switch (Type)
            {
                case "string":
                    if (!IsString(value))
                    {
                        return "must be a string";
                    }

                    return Allowed is { } allowed && !allowed.Contains(value!.GetValue<string>(), StringComparer.Ordinal)
                        ? "must be one of: " + string.Join(", ", allowed)
                        : null;
                case "boolean":
                    return value is JsonValue b && b.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? null : "must be true or false";
                case "integer":
                    if (!TryGetInteger(value, out var number))
                    {
                        return "must be an integer";
                    }

                    return (Minimum is { } min && number < min) || (Maximum is { } max && number > max)
                        ? $"is out of range ({Minimum?.ToString(CultureInfo.InvariantCulture)}..{Maximum?.ToString(CultureInfo.InvariantCulture)})"
                        : null;
                case "array":
                    return ValidateArray(value);
                case "object":
                    return value is JsonObject ? null : "must be an object";
                default:
                    return null;
            }
        }

        private string? ValidateArray(JsonNode? value)
        {
            if (value is not JsonArray array)
            {
                return "must be an array";
            }

            if ((MinItems is { } min && array.Count < min) || (MaxItems is { } max && array.Count > max))
            {
                return $"must have between {MinItems} and {MaxItems} items";
            }

            if (ItemType == "string" && array.Any(item => !IsString(item)))
            {
                return "must contain only strings";
            }

            // benchmark_queries 의 변형: 문자열 label(필수)과 문자열 sql(선택: 빼면 게이트가 요청의 대상 문장으로 채운다)만.
            // 스키마의 items.required 를 따로 읽지 않으므로 그 모양(required = ["label"])을 여기서 검사한다.
            if (Name == AgentFields.Variants)
            {
                foreach (var item in array)
                {
                    if (item is not JsonObject variant
                        || !IsString(variant["label"])
                        || variant.Any(pair => pair.Key is not ("label" or AgentFields.Sql))
                        || (variant.ContainsKey(AgentFields.Sql) && !IsString(variant[AgentFields.Sql])))
                    {
                        return "must contain objects with a string field 'label' and an optional string field 'sql' (omit sql to use the statement of the request)";
                    }
                }
            }

            return null;
        }

        private static bool IsString(JsonNode? node) => node is JsonValue v && v.GetValueKind() == JsonValueKind.String;

        private static bool TryGetInteger(JsonNode? node, out long number)
        {
            number = 0;
            return node is JsonValue v
                && v.GetValueKind() == JsonValueKind.Number
                && long.TryParse(v.ToJsonString(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out number);
        }
    }
}
