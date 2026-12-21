using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>사람 말로 바꾼 도구 카드 한 줄: <paramref name="Title"/> 은 도구 이름, <paramref name="Detail"/> 은 핵심 인자(없으면 null).</summary>
public sealed record ToolCardLine(string Title, string? Detail);

/// <summary>
/// 도구 카드 문구 표(순수 C#). 드라이버가 넘긴 인자 요약(LLM 이 보낸 글 그대로이며 리터럴은 이미 <c>:vN</c> 으로 가려져 있다)에서
/// 도구별 핵심 인자를 골라 한 줄로 만들고, 게이트 사유 코드를 사람 말로 바꾼다.
/// 값은 길이·개수만 내보내고 풀어 쓰지 않는다(원래 값을 되돌리는 일이 없다).
/// </summary>
public static partial class ToolCardText
{
    [GeneratedRegex(@":v\d+", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex("\"(?<key>[A-Za-z_]+)\"\\s*:\\s*\"(?<value>(?:[^\"\\\\]|\\\\.)*)", RegexOptions.CultureInvariant)]
    private static partial Regex PartialStringPattern();

    /// <summary>도구 이름과 인자 요약으로 카드 한 줄을 만든다. 모르는 도구는 이름 그대로, 인자를 읽지 못해도 제목은 낸다.</summary>
    public static ToolCardLine Describe(string toolName, string argumentsSummary)
    {
        ArgumentNullException.ThrowIfNull(toolName);
        var args = Arguments.Parse(argumentsSummary);
        return toolName switch
        {
            AgentToolNames.DescribeObject => new("객체 구조 조회", args.Text(AgentFields.ObjectName)),
            AgentToolNames.GetIndexInfo => new("인덱스 정보 조회", args.Text(AgentFields.Table)),
            AgentToolNames.GetTableStats => new("테이블 통계", Join(args.Text(AgentFields.Table), Columns(args))),
            AgentToolNames.GetHistogram => new("컬럼 히스토그램", Join(args.Text(AgentFields.Table), args.Text(AgentFields.Column), "."))
            ,
            AgentToolNames.GetCursorPlan => new("실제 실행 계획(커서)", Join(args.Text(AgentFields.SqlId), Child(args))),
            AgentToolNames.ExplainPlan => new("실행 계획(EXPLAIN)", SqlText(args)),
            AgentToolNames.GetSqlStats => new("SQL 수행 통계", args.Text(AgentFields.SqlId)),
            AgentToolNames.GetTuningContext => new("튜닝 정보 묶음", TuningContextDetail(args)),
            AgentToolNames.BenchmarkQueries => new("변형 성능 비교", BenchmarkDetail(args)),
            AgentToolNames.GetAwrPlanHistory => new("AWR 계획 이력", args.Text(AgentFields.SqlId)),
            AgentToolNames.GetAwrPlan => new("AWR 저장 계획", Join(args.Text(AgentFields.SqlId), args.Long(AgentFields.PlanHashValue)?.ToString(CultureInfo.InvariantCulture), " · plan ")),
            AgentToolNames.GetDependents => new("의존 객체 조회", args.Text(AgentFields.ObjectName)),
            AssistantToolNames.SearchOranda => new(L("Oranda 기능 찾기"), args.Text(AssistantFields.Query)),
            AssistantToolNames.ReadManual => new(L("도움말 읽기"), Join(args.Text(AssistantFields.Page), args.Text(AssistantFields.Section), " · ")),
            AssistantToolNames.RunMenuCommand => new(L("메뉴 실행"), CommandTitle(args.Text(AssistantFields.Id))),
            AssistantToolNames.ChangeSetting => new(L("설정 바꾸기"), Join(args.Text(AssistantFields.Key), args.Text(AssistantFields.Value), " → ")),
            AssistantToolNames.ListButtons => new(L("화면 단추 보기"), args.Text(AssistantFields.Window)),
            AssistantToolNames.PressButton => new(L("단추 누르기"), Join(args.Text(AssistantFields.Button), args.Text(AssistantFields.Window), " · ")),
            AssistantOpenNames.OpenWith => new(L("화면 채워 열기"), Join(OpenFormTitle(args.Text(AssistantOpenFields.Form)), args.Text(AssistantOpenFields.ObjectName), " · ")),
            _ => new(toolName, null),
        };
    }

    /// <summary>
    /// 인자 요약을 펼침 칸에 보일 글로 바꾼다. JSON 으로 읽히면 한 줄에 인자 하나(<c>이름: 값</c>, 글은 이스케이프를 풀어 줄바꿈 그대로),
    /// 읽히지 못하면(길어서 잘림) 받은 글 그대로. 가린 글(<c>:vN</c>)은 어느 쪽이든 그대로 남는다.
    /// </summary>
    public static string Expand(string argumentsSummary)
    {
        ArgumentNullException.ThrowIfNull(argumentsSummary);
        if (!TryParseObject(argumentsSummary, out var doc))
        {
            return argumentsSummary;
        }

        using (doc)
        {
            var sb = new StringBuilder();
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                var value = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : property.Value.GetRawText();
                sb.Append(property.Name).Append(": ").AppendLine(value);
            }

            return sb.ToString().TrimEnd();
        }
    }

    /// <summary>
    /// 게이트가 남긴 사유(<c>sql_unsafe</c>, <c>tool_failed: ORA-00942</c>, 뒤에 <c>, audit_failed</c> 가 붙을 수 있음)를 사람 말로.
    /// 사유가 없거나 의미가 없으면 null. 모르는 코드는 코드를 그대로 붙인 일반 문구.
    /// </summary>
    public static string? ReasonText(string? note)
    {
        // 앱 도구의 성공 메모(grade=now,status=done)는 사유가 아니다.
        if (string.IsNullOrWhiteSpace(note) || StatusOf(note) is not null)
        {
            return null;
        }

        // masked·audit_failed 는 따로 보이는 표시라 사유 문장으로 쓰지 않는다(예: "masked, substituted: db_link" 는 대체 사유).
        var first = note.Split(',').Select(p => p.Trim()).FirstOrDefault(p => p is not ("audit_failed" or "masked"));
        if (first is null)
        {
            return null;
        }

        var colon = first.IndexOf(':', StringComparison.Ordinal);
        var code = colon < 0 ? first : first[..colon];
        var kind = colon < 0 ? null : first[(colon + 1)..].Trim();

        var text = code switch
        {
            "sql_unsafe" => L("안전하다고 판정할 수 없는 SQL 이라 보내지 않음"),
            "sql_not_single_query" => L("SELECT 문 하나가 아니라서 보내지 않음"),
            "substituted" => "위험 함수·구문이라 다시 실행하지 않고 운영 커서 실측을 씀",
            "user_function_autonomous" => "자치 트랜잭션을 쓰는 함수를 불러 보내지 않음",
            "user_function_external" => "네트워크·파일·큐·작업 패키지나 DB 링크에 닿는 함수를 불러 보내지 않음",
            "user_function_unverified" => "부르는 함수가 안전한지 확인하지 못해 보내지 않음",
            "scope" => "이 요청의 범위 밖 객체라서 거부",
            "sql_id_scope" => "이 요청의 범위 밖 커서(sql_id)라서 거부",
            "no_statement" => L("대상 문장이 없어 거부"),
            "sql_schema_unresolved" => L("현재 스키마가 접속 사용자와 달라 객체를 확정할 수 없어 거부"),
            "level" => L("접속의 AI 허용 수준이 모자라 거부"),
            "environment" => L("운영 접속에서는 쓸 수 없는 도구라 거부"),
            "explain_plan_disabled" => L("접속 설정에서 EXPLAIN PLAN 이 꺼져 있어 거부"),
            "literal_mask_unavailable" => L("리터럴을 가릴 수 없어 거부"),
            "literal_unknown" => L("이 대화가 만들지 않은 자리표시 값을 써서 거부"),
            "session_mismatch" => "요청한 접속과 세션이 달라 거부",
            "connection" => L("현재 요청의 접속과 다른 접속이라 거부"),
            "invalid_arguments" => L("도구 인자 형식이 맞지 않아 거부"),
            "unknown_tool" => "알 수 없는 도구라 거부",
            "run_revoked" => "이미 끝난 실행이라 거부",
            "unsafe_result" => "결과에 내보낼 수 없는 내용이 있어 보내지 않음",
            "canceled" => "취소됨",
            "internal_error" => "내부 오류로 실패",
            "not_implemented" => L("아직 구현되지 않은 도구"),
            "tool_failed" or "tool_exception" => L("도구 실행 중 오류"),
            AgentErrorCodes.SettingsWindowOpen => L("설정 창이 열려 있어 바꾸지 않음"),
            AgentErrorCodes.SettingsReadOnly => L("설정 파일이 읽기 전용이라 바꾸지 않음"),
            AgentErrorCodes.InvalidValue => L("쓸 수 없는 값이라 바꾸지 않음"),
            AgentErrorCodes.NotAllowed => L("지금은 바꿀 수 없는 설정이라 바꾸지 않음"),
            AgentErrorCodes.SettingNotFound => L("AI 가 바꿀 수 있는 설정 중에 없는 항목"),
            AgentErrorCodes.ManualNotFound => L("도움말에 없는 쪽"),
            AgentErrorCodes.CommandDenied => L("AI 가 실행할 수 없는 메뉴라 실행하지 않음"),
            AgentErrorCodes.CommandDisabled => L("지금은 쓸 수 없는 메뉴라 실행하지 않음"),
            AgentErrorCodes.CommandNotFound => L("없는 메뉴라 실행하지 않음"),
            AgentErrorCodes.NoResult => L("탭에 결과나 오류가 없어 거부"),
            AgentErrorCodes.TabNotFound => L("대상 탭이 없어 거부"),
            AgentErrorCodes.ConnectionRequired => L("대화나 탭에 접속이 없어 거부"),
            AgentErrorCodes.Locked => L("이 대화의 접속이 아닌 탭이라 거부"),
            AgentErrorCodes.TabBusy => L("그 탭에서 다른 실행이 진행 중이라 거부"),
            AgentErrorCodes.FileExists => L("같은 이름의 파일이 있어 저장하지 않음"),
            AgentErrorCodes.PathInvalid => L("저장할 수 없는 경로라 저장하지 않음"),
            AgentErrorCodes.TableRequired => L("INSERT 문을 넣을 표가 정해지지 않아 저장하지 않음"),
            AgentErrorCodes.BindInvalid => L("바인드 값이 목록 형식과 맞지 않아 거부"),
            AgentErrorCodes.ResultTooLarge => L("글이나 결과가 너무 커서 거부"),
            _ => "사유 코드 " + code,
        };
        return string.IsNullOrEmpty(kind) ? text : $"{text} ({kind})";
    }

    /// <summary>허용된 앱 도구 호출이 앱에서 실제로 어디까지 갔는가.</summary>
    internal enum ActionState
    {
        /// <summary>앱을 움직이는 도구가 아니다(DB 도구·찾기·읽기): 게이트 판단만 보인다.</summary>
        NotAnAction,

        /// <summary>실행했거나 바꿨다.</summary>
        Done,

        /// <summary>명령을 시작만 했고 아직 끝나지 않았다. 끝난 것은 이 카드에 알리지 않는다.</summary>
        Started,

        /// <summary>이미 그 값이라 바꾸지 않았다.</summary>
        Unchanged,

        /// <summary>아직 하지 않았다: 사람이 확인 카드의 단추를 눌러야 한다.</summary>
        Waiting,

        /// <summary>상태를 받지 못했다: 일부 CLI 드라이버는 Oranda 에 닿지 않은 호출도 오류 표시가 없으면 허용으로 낸다.</summary>
        Unconfirmed,
    }

    /// <summary>메뉴 실행·설정 바꾸기·단추 누르기는 처리자가 <see cref="AssistantStatus"/> 를 메모에 남겼을 때만 한 일로 본다.</summary>
    internal static ActionState ActionOf(string tool, string? note) =>
        tool is not (AssistantToolNames.RunMenuCommand or AssistantToolNames.ChangeSetting or AssistantToolNames.PressButton or AssistantOpenNames.OpenWith) ? ActionState.NotAnAction : StatusOf(note) switch
        {
            AssistantStatus.Done when IsRunning(note) => ActionState.Started,
            AssistantStatus.Done or AssistantStatus.Changed => ActionState.Done,
            AssistantStatus.Unchanged => ActionState.Unchanged,
            AssistantStatus.NeedsUser => ActionState.Waiting,
            _ => ActionState.Unconfirmed,
        };

    /// <summary>게이트 판단 「허용」 대신 보일 글. 「허용」 그대로면 null.</summary>
    internal static string? ActionVerdict(ActionState action) => action switch
    {
        ActionState.Unchanged => L("이미 그 상태"),
        ActionState.Started => L("시작함"),
        ActionState.Waiting => L("확인 기다림"),
        ActionState.Unconfirmed => L("확인 안 됨"),
        _ => null,
    };

    /// <summary>처리자의 성공 메모(<see cref="Oranda.Core.Ai.Gate.AgentToolOutput.AuditNote"/>, 예 <c>grade=confirm,status=needs_user</c>)의 첫 <c>status</c>. 뒤에는 설정 값의 글이 올 수 있어 첫 것만 본다.</summary>
    private static string? StatusOf(string? note) => FromStatus(note).FirstOrDefault()?["status=".Length..];

    /// <summary>메뉴 실행의 메모에서 <c>status</c> 바로 뒤에 <c>running=true</c> 가 왔는가(그 뒤의 글은 보지 않는다).</summary>
    private static bool IsRunning(string? note) => FromStatus(note).Skip(1).FirstOrDefault() == "running=true";

    private static IEnumerable<string> FromStatus(string? note) =>
        (note ?? string.Empty).Split(',').Select(p => p.Trim()).SkipWhile(p => !p.StartsWith("status=", StringComparison.Ordinal));

    /// <summary>앱 도구의 글: 카드는 바인딩으로 보여 화면 번역기가 바꾸지 않으므로 영어 화면이면 문구 표(literals-en.json)의 영어를 쓴다.</summary>
    private static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary><c>open_with</c> 의 화면 이름. 모르는 값은 그대로.</summary>
    private static string? OpenFormTitle(string? form) => form switch
    {
        AssistantOpenForms.Plan => L("실행 계획"),
        AssistantOpenForms.TableSpec => L("테이블 정의서"),
        AssistantOpenForms.DdlCompare => L("DDL 비교"),
        AssistantOpenForms.DataCompare => L("데이터 비교"),
        AssistantOpenForms.LockMonitor => L("Lock 모니터"),
        AssistantOpenForms.SqlMonitor => L("SQL 모니터"),
        AssistantOpenForms.ChangeJournal => L("변경 일지"),
        _ => form,
    };

    /// <summary>명령이나 도구 창의 이름. 제목 표에 없으면 id 그대로.</summary>
    private static string? CommandTitle(string? id) => id is null ? null
        : StringCatalog.Get(LiteralTranslator.Language, "Cmd." + id) ?? StringCatalog.Get(LiteralTranslator.Language, "Panel." + id) ?? id;

    private static string? Join(string? left, string? right, string separator = " ")
        => left is null ? right : right is null ? left : left + separator + right;

    private static string? Columns(Arguments args)
        => args.ArrayCount(AgentFields.Columns) is { } n ? string.Create(CultureInfo.InvariantCulture, $"(열 {n})") : null;

    private static string? Child(Arguments args)
        => args.Number("child") is { } n ? string.Create(CultureInfo.InvariantCulture, $"(자식 {n})") : null;

    private static string? SqlText(Arguments args)
        => args.TextLength(AgentFields.Sql) is { } sql ? SqlSummary(sql.Length, sql.Truncated, args.Text(AgentFields.Sql)) : null;

    private static string SqlSummary(int length, bool truncated, string? text)
    {
        var size = string.Create(CultureInfo.InvariantCulture, $"SQL {length:N0}자{(truncated ? " 이상" : string.Empty)}");
        var placeholders = text is null ? 0 : PlaceholderPattern().Matches(text).Select(m => m.Value).Distinct(StringComparer.Ordinal).Count();
        return placeholders == 0 ? size : size + string.Create(CultureInfo.InvariantCulture, $" · 자리표시 {placeholders}");
    }

    private static string? TuningContextDetail(Arguments args)
    {
        var sqlId = args.Text(AgentFields.SqlId);
        var sql = SqlText(args);
        return Join(sqlId, sql, " · ") ?? "요청의 대상 문장";
    }

    private static string? BenchmarkDetail(Arguments args)
    {
        var variants = args.ArrayCount(AgentFields.Variants);
        var repeat = args.Number("repeat");
        var parts = new List<string>();
        if (variants is { } v)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"변형 {v}개"));
        }

        if (repeat is { } r)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"반복 {r}회"));
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static bool TryParseObject(string json, out JsonDocument doc)
    {
        doc = null!;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            var parsed = JsonDocument.Parse(json);
            if (parsed.RootElement.ValueKind == JsonValueKind.Object)
            {
                doc = parsed;
                return true;
            }

            parsed.Dispose();
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>인자 요약에서 값을 읽는 도우미. JSON 이 온전하면 JSON 으로, 길어서 잘렸으면 앞에서부터 읽을 수 있는 글 인자만 정규식으로.</summary>
    private sealed class Arguments
    {
        private readonly Dictionary<string, JsonElement> _values = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _partial = new(StringComparer.Ordinal);

        private Arguments(JsonDocument? doc, string raw)
        {
            if (doc is not null)
            {
                foreach (var property in doc.RootElement.EnumerateObject())
                {
                    _values[property.Name] = property.Value;
                }

                return;
            }

            foreach (Match match in PartialStringPattern().Matches(raw))
            {
                _partial.TryAdd(match.Groups["key"].Value, Unescape(match.Groups["value"].Value));
            }
        }

        public static Arguments Parse(string raw) => new(TryParseObject(raw, out var doc) ? doc : null, raw);

        public string? Text(string name)
        {
            if (_values.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.String)
            {
                return element.GetString() is { Length: > 0 } s ? s : null;
            }

            return _partial.TryGetValue(name, out var partial) && partial.Length > 0 ? partial : null;
        }

        /// <summary>글 인자의 길이. 잘린 요약에서 읽은 글이면 <c>Truncated</c>(실제는 이보다 길다).</summary>
        public (int Length, bool Truncated)? TextLength(string name)
        {
            if (_values.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.String)
            {
                return (element.GetString()?.Length ?? 0, false);
            }

            return _partial.TryGetValue(name, out var partial) ? (partial.Length, true) : null;
        }

        public int? ArrayCount(string name)
            => _values.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.Array ? element.GetArrayLength() : null;

        public int? Number(string name)
            => _values.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out var n) ? n : null;

        /// <summary>큰 정수 인자(plan_hash_value 등).</summary>
        public long? Long(string name)
            => _values.TryGetValue(name, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var n) ? n : null;

        private static string Unescape(string value)
        {
            try
            {
                return JsonSerializer.Deserialize<string>("\"" + value + "\"") ?? value;
            }
            catch (JsonException)
            {
                return value; // 끝이 잘려 이스케이프가 덜 끝난 글
            }
        }
    }
}
