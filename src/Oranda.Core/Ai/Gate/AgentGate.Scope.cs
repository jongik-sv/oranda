using System.Text.Json.Nodes;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Execution;
using Oranda.Core.Sessions;

namespace Oranda.Core.Ai.Gate;

// 범위 검사(설계 §5.1-3): 범위 = (A) 대상 문장의 참조 객체 ∪ (B) 그 상대(인덱스 표·FK 부모/자식·뷰 기반 표) ∪ (C) 접속의 「보낼 범위」.
public sealed partial class AgentGate
{
    private const string ObjectOutOfScope = "The requested object is not available in the scope of this request.";

    private static readonly string[] ObjectArguments = [AgentFields.ObjectName, AgentFields.Table];

    /// <summary>인자의 객체 이름·sql_id·SQL 글을 범위에 대 본다. 모두 통과하면 null. 객체 이름 인자는 해석된 <c>OWNER.NAME</c> 으로 바꾼다.</summary>
    private async ValueTask<GateOutcome?> CheckScopeAsync(
        AgentSession session, ISession db, AgentToolDefinition tool, CallState state, CancellationToken ct)
    {
        var clean = state.Clean;
        var hasSql = TryGetString(clean, AgentFields.Sql, out var sql);
        var hasSqlId = TryGetString(clean, AgentFields.SqlId, out var sqlId);
        var executes = tool.Name is AgentToolNames.BenchmarkQueries or AppToolNames.Query; // 문장을 실제로 실행하는 도구(나머지는 계획·통계 조회)

        if (tool.Name == AgentToolNames.GetTuningContext
            && !hasSql
            && !hasSqlId
            && string.IsNullOrWhiteSpace(session.Context.StatementText))
        {
            return Deny("no_statement", "There is no statement to work on; pass sql or sql_id, or start from an editor statement.");
        }

        // 외부 허가(보낼 범위 = 접속 전체)의 DDL·소스·인자 도구는 패키지·프로시저·시퀀스도 대상이라, 표·뷰·동의어만 푸는 이름 풀기를 거치지 않는다.
        // 범위가 접속 전체라 거를 것이 없고, 처리자가 자기 풀이(객체 목록 + 동의어)로 찾는다(Resolved 에 넣지 않는다).
        var skipObjectResolution = session.Run.External && session.Send.AllObjects
            && tool.Name is AppToolNames.GetDdl or AppToolNames.GetSource or AppToolNames.GetProcedureArgs;

        // 앱 안 일반 대화의 표 구조 조회(describe_object)는 접속 전체다(사용자 결정 2026-12-21, 「주문 테이블 테스트 데이터 만들어」): 이름은 풀지만 문장 범위는 보지 않는다.
        // 외부 허가가 Metadata 에서 접속 전체를 보는 것과 같은 규칙이다. 없는 객체는 그대로 scope 거부이고, 다른 DB 도구와 튜닝·외부 실행의 범위는 그대로다.
        var wholeConnection = OpensAssistantTools(session) && tool.Name == AgentToolNames.DescribeObject;
        foreach (var argument in ObjectArguments)
        {
            if (skipObjectResolution || !TryGetString(clean, argument, out var name))
            {
                continue;
            }

            // 없는 객체와 범위 밖 객체를 같은 응답으로 돌려 존재 여부를 알려 주지 않는다.
            var resolved = await _extractor.ResolveAsync(db, name, session.Context.CurrentSchema, ct).ConfigureAwait(false);
            if (resolved is null || (!wholeConnection && !await IsInScopeAsync(session, db, resolved, ct).ConfigureAwait(false)))
            {
                return Deny("scope", ObjectOutOfScope);
            }

            // 처리자가 원래 글을 다시 풀지 않도록 검사에 쓴 실제 객체 이름으로 바꾼다.
            clean[argument] = JsonValue.Create(resolved.Owner + "." + resolved.Name);
            state.Resolved[argument] = resolved;
        }

        if (hasSqlId && !session.IsKnownSqlId(sqlId))
        {
            return Deny("sql_id_scope", "This sql_id is not known to this request; only the statement of the request and sql_ids returned by tools can be queried.");
        }

        // run_ddl 은 SELECT 검사를 거치지 않는다. 외부 허가는 범위가 접속 전체이고, 처리자와 정책 규칙 0 이 허용 목록(AgentDdl)으로 본다.
        if (hasSql && !(tool.Name == AppToolNames.RunDdl && session.Run.External && session.Send.AllObjects))
        {
            var check = await CheckSqlAsync(session, db, state, executes, sql, string.Empty, ct).ConfigureAwait(false);
            if (check.Denial is not null)
            {
                return check.Denial;
            }

            // 처리자가 읽는 객체가 검사한 객체와 같도록, 풀어 쓴 글이 있으면 그 글을 넘긴다.
            clean[AgentFields.Sql] = check.Sql;
            state.StatementsChecked = true;
        }
        else if (tool.Name == AgentToolNames.GetTuningContext && !hasSqlId)
        {
            // sql 도 sql_id 도 없으면 처리자는 요청의 대상 문장을 쓴다. 그 글도 sql 인자와 똑같이 검사해 sql 에 채워 넘긴다.
            var check = await CheckSqlAsync(session, db, state, executes, session.Context.StatementText ?? string.Empty, " (statement of the request)", ct).ConfigureAwait(false);
            if (check.Denial is not null)
            {
                return check.Denial;
            }

            clean[AgentFields.Sql] = check.Sql;
            state.StatementsChecked = true;
        }

        if (clean[AgentFields.Variants] is JsonArray variants)
        {
            foreach (var item in variants)
            {
                if (item is not JsonObject variant || !TryGetString(variant, "label", out var label))
                {
                    return Deny("invalid_arguments", "Each variant needs a string label.");
                }

                // sql 을 뺀 변형은 요청의 대상 문장(원문)을 잰다: get_tuning_context 와 같이 리터럴을 되돌린 뒤에 채우고 같은 검사를 거친다.
                // 인자 길이 한도(MaxArgumentChars)는 LLM 이 보낸 글에만 걸리므로 긴 원문도 그대로 잴 수 있다.
                var where = $" (variant '{Clip(label, 40)}')";
                if (!TryGetString(variant, AgentFields.Sql, out var variantSql))
                {
                    if (string.IsNullOrWhiteSpace(session.Context.StatementText))
                    {
                        return Deny("no_statement", $"The variant '{Clip(label, 40)}' has no sql and this request has no statement; pass sql.");
                    }

                    variantSql = session.Context.StatementText;
                    where = $" (variant '{Clip(label, 40)}', statement of the request)";
                }

                var check = await CheckSqlAsync(session, db, state, executes, variantSql, where, ct).ConfigureAwait(false);
                if (check.Denial is not null)
                {
                    return check.Denial;
                }

                variant[AgentFields.Sql] = check.Sql;
                state.Substitutions.Add(check.Substitute);
            }

            state.StatementsChecked = variants.Count > 0;
        }

        return null;
    }

    /// <summary>
    /// SQL 글 하나: 문장 1개·SELECT·확실한 분류·잠금/DB 링크/금지 호출 없음·참조 객체 전부 범위 안.
    /// 어긋나면 각각 <c>sql_not_single_query</c>·<c>sql_unsafe</c>·<c>scope</c>.
    /// 실행 도구에서는 DB 링크·시퀀스·오라클 제공 패키지·분류 못 한 호출·위험 함수를 거부하지 않고 커서 실측 대체(<see cref="SqlCheck.Substitute"/>)로 돌린다.
    /// </summary>
    private async ValueTask<SqlCheck> CheckSqlAsync(
        AgentSession session, ISession db, CallState state, bool executes, string sql, string where, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sql))
        {
            return SqlCheck.Denied(Deny("sql_not_single_query", $"The SQL{where} must be a single non-empty SELECT statement."));
        }

        var info = await _extractor.AnalyzeAsync(db, sql, session.Context.CurrentSchema, ct).ConfigureAwait(false);
        if (info.StatementCount != 1 || info.Kind != StatementKind.Query || info.IsUncertain)
        {
            return SqlCheck.Denied(Deny("sql_not_single_query", $"The SQL{where} must be a single SELECT statement."));
        }

        string? substitute = null;
        // 커서 실측으로 대체할 수 있는 것은 벤치마크뿐이다. query 는 대체할 길이 없으므로 대체 사유가 생기면 거부한다.
        var canSubstitute = executes && state.CanSubstitute;
        if (info.HasLockingClause || ((info.HasRemoteReference || HasUnvettedCall(info)) && !canSubstitute))
        {
            return SqlCheck.Denied(Deny("sql_unsafe", $"The SQL{where} must not use FOR UPDATE, database links, sequence references, Oracle-supplied packages (DBMS_*, UTL_*) or URL types."));
        }

        if (info.HasRemoteReference)
        {
            substitute = "db_link";
        }
        else if (HasUnvettedCall(info))
        {
            substitute = "sql_unsafe";
        }

        foreach (var reference in info.Objects)
        {
            if (!await IsInScopeAsync(session, db, reference, ct).ConfigureAwait(false))
            {
                return SqlCheck.Denied(Deny("scope", $"The SQL{where} references an object outside the scope of this request."));
            }
        }

        // 사용자 함수·패키지 함수(감사 요약에 개수를 남긴다). 해석·조회만 하는 도구는 확인 없이 허용한다(운영에서 튜닝하려면 래핑 패키지·자치 로그 함수가 든 문장의 계획도 봐야 한다).
        // 문장을 실제로 실행하는 도구는 함수가 닿는 PL/SQL 객체를 확인한다: 안전하면 읽기 전용 트랜잭션 안에서 실행하고,
        // 아니면(자치·외부·확인 불가) 실행하지 않고 커서 실측으로 대체한다. 사용자가 시작 창에서 「위험 함수도 실행」 을 켰으면 그래도 읽기 전용으로 실행한다.
        if (info.UserFunctions is { Count: > 0 } functions)
        {
            state.UserFunctionCount += functions.Count;
            if (executes && substitute is null)
            {
                var verdict = _userFunctions is null
                    ? UserFunctionVerdict.Unverified
                    : await _userFunctions.CheckAsync(db, functions, session.Context.CurrentSchema, ct).ConfigureAwait(false);
                if (verdict == UserFunctionVerdict.Safe || session.Context.AllowRiskyFunctions)
                {
                    state.ReadOnlyExecution = true;
                }
                else
                {
                    substitute = verdict switch
                    {
                        UserFunctionVerdict.Autonomous => "user_function_autonomous",
                        UserFunctionVerdict.External => "user_function_external",
                        _ => "user_function_unverified",
                    };
                }
            }
        }

        // 대체: 문장을 실행하지 않고 처리자가 글에서 sql_id 를 계산해 공유 풀의 실측만 읽는다. 원래 글(사용자 앱이 실행한 글)을 넘긴다.
        if (substitute is not null)
        {
            return canSubstitute
                ? new SqlCheck(null, sql, substitute)
                : SqlCheck.Denied(Deny("sql_unsafe", $"The SQL{where} calls a function that could not be verified as read-only; it is not executed."));
        }

        // 추출기가 준 풀어 쓴 글은 분석한 글이 아니다. 처리자에게 넘기기 전에 그 글을 다시 분석해 같은 문장(1개·SELECT·깨끗·같은 참조 객체)인지 확인한다.
        if (!string.IsNullOrWhiteSpace(info.NormalizedSql))
        {
            var again = await _extractor.AnalyzeAsync(db, info.NormalizedSql, session.Context.CurrentSchema, ct).ConfigureAwait(false);
            if (again.StatementCount != 1
                || again.Kind != StatementKind.Query
                || again.IsUncertain
                || again.HasLockingClause
                || again.HasRemoteReference
                || HasUnvettedCall(again)
                || !SameObjects(info.Objects, again.Objects))
            {
                return SqlCheck.Denied(Deny("sql_unsafe", $"The normalized form of the SQL{where} does not match the analyzed statement."));
            }

            return new SqlCheck(null, info.NormalizedSql);
        }

        // 풀어 쓴 글이 없으면 처리자가 이름을 다시 풀게 된다. 현재 스키마가 접속 사용자와 다르면 검사한 객체와 달라질 수 있어 거부한다.
        var schema = session.Context.CurrentSchema;
        if (!string.IsNullOrWhiteSpace(schema) && !string.Equals(schema, session.Profile.User, StringComparison.OrdinalIgnoreCase))
        {
            return SqlCheck.Denied(Deny("sql_schema_unresolved", "The statement depends on a non-default current schema; unsupported."));
        }

        return new SqlCheck(null, sql);
    }

    /// <summary>금지 호출이 있거나, 내장이 아닌 호출이 있는데 사용자 함수 후보로 분류되지 않았다(예전 분류기·알 수 없는 호출은 닫힌 쪽으로 거부).</summary>
    private static bool HasUnvettedCall(AgentStatementInfo info) =>
        info.HasForbiddenCall || (info.CallsUserFunction && info.UserFunctions is not { Count: > 0 });

    private static bool SameObjects(IReadOnlyList<AgentObjectRef> left, IReadOnlyList<AgentObjectRef> right)
    {
        var keys = new HashSet<string>(left.Select(o => o.Key), StringComparer.OrdinalIgnoreCase);
        return keys.SetEquals(right.Select(o => o.Key));
    }

    /// <summary>SQL 글 하나의 검사 결과: 거부(있으면)와 처리자에게 넘길 글.</summary>
    /// <summary>SQL 검사 결과. <paramref name="Substitute"/> 가 있으면 처리자는 그 문장을 실행하지 않고 커서 실측으로 대체한다(값 = 사유 코드).</summary>
    private sealed record SqlCheck(GateOutcome? Denial, string Sql, string? Substitute = null)
    {
        public static SqlCheck Denied(GateOutcome denial) => new(denial, string.Empty);
    }

    private async ValueTask<bool> IsInScopeAsync(AgentSession session, ISession db, AgentObjectRef reference, CancellationToken ct)
    {
        if (session.Send.Matches(reference.Owner, reference.Name))
        {
            return true;
        }

        var statementScope = await GetStatementScopeAsync(session, db, ct).ConfigureAwait(false);
        return statementScope.Contains(reference.Key);
    }

    /// <summary>
    /// (A)+(B): 대상 문장의 참조 객체와 그 상대의 <see cref="AgentObjectRef.Key"/> 집합. 한 실행(<see cref="AgentSession"/>)당 한 번만 계산한다.
    /// 성공한 결과만 남긴다 — 실패하거나 취소되면 다음 호출이 다시 계산하지만, 이번 호출은 다시 시도하지 않고 그 예외로 끝난다
    /// (추출기가 스스로 낸 취소가 무한 재시도가 되지 않게).
    /// </summary>
    private async ValueTask<HashSet<string>> GetStatementScopeAsync(AgentSession session, ISession db, CancellationToken ct)
    {
        var holder = _scopes.GetValue(session, static _ => new ScopeHolder());
        Task<HashSet<string>> pending;
        lock (holder.Gate)
        {
            holder.Pending ??= ComputeStatementScopeAsync(session, db, ct);
            pending = holder.Pending;
        }

        try
        {
            return await pending.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            lock (holder.Gate)
            {
                if (ReferenceEquals(holder.Pending, pending))
                {
                    holder.Pending = null;
                }
            }

            throw;
        }
    }

    private async Task<HashSet<string>> ComputeStatementScopeAsync(AgentSession session, ISession db, CancellationToken ct)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var text = session.Context.StatementText;
        if (string.IsNullOrWhiteSpace(text))
        {
            return keys;
        }

        var info = await _extractor.AnalyzeAsync(db, text, session.Context.CurrentSchema, ct).ConfigureAwait(false);
        foreach (var reference in info.Objects)
        {
            keys.Add(reference.Key);
        }

        if (info.Objects.Count > 0)
        {
            var related = await _extractor.GetRelatedAsync(db, info.Objects, ct).ConfigureAwait(false);
            foreach (var reference in related)
            {
                keys.Add(reference.Key);
            }
        }

        return keys;
    }

    private sealed class ScopeHolder
    {
        public Lock Gate { get; } = new();

        public Task<HashSet<string>>? Pending { get; set; }
    }
}
