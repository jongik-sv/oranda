using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.External.Editor;
using Oranda.App.Features.Ai.External.Run;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;
using Oranda.Core.History;
using Oranda.Core.Storage;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>
/// 앱 안 대화의 <c>get_history</c>(「아까 실행한 SQL 찾아줘」): 대화의 접속 하나의 실행 이력만 최근 것부터 준다(DB 를 부르지 않는다).
/// <list type="bullet">
/// <item>SQL 글은 <c>sql_text</c> 칸에 원문 그대로 넣는다. 가리는 대화면 관문이 대화 사전으로 가린다(같은 자리표시라 모델이 그 글로 쓴 SQL 도 되돌아온다).
/// 외부 처리자처럼 버리는 사전으로 미리 가리지 않는다: 그 자리표시가 대화 사전의 것과 섞이면 되돌릴 때 다른 값이 된다.</item>
/// <item><c>contains</c> 는 모델이 볼 글로 찾는다: 가리는 대화면 대화 사전으로 가린 글에서 찾는다(가린 값을 찾기 말로 더듬어 있고 없음을 알 수 없게).</item>
/// <item>운영 접속도 같다(사용자 결정 2026-12-22 「SQL 은 빼지 말자」): 가린 글을 받아 고친 SQL 을 같은 자리표시로 new_tab 에 쓰면 관문이 원래 값으로 되돌린다.
/// 가려야 하는데 가리지 못하면 글을 빼고 찾기 말을 무시하며 결과에 적는다(<see cref="AssistantRunPolicy.SendsRunSqlText"/>, 변경 일지와 같은 규칙).</item>
/// <item>저장소가 이미 비밀(암호 등)을 가렸다. 한 항목 글은 <see cref="MaxSqlChars"/> 자에서 자른다.</item>
/// </list>
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class GetHistoryAssistantHandler(AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    internal const int MaxSqlChars = 2000;

    /// <summary>찾기 말·출처로 거를 때 저장소에서 읽는 행(조건이 저장소 질의에 다 들어가지 않는다).</summary>
    private const int Scan = 500;

    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.GetHistory;

    internal IHistoryStore? History { get; set; } = services.GetService(typeof(IHistoryStore)) as IHistoryStore;

    internal ISqlLiteralMasker? Masker { get; set; } = services.GetService(typeof(ISqlLiteralMasker)) as ISqlLiteralMasker;

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = invocation.Arguments;
        var limit = AppToolArgs.Number(args, AppFields.Limit, 10, 1, 50);
        var contains = AppToolArgs.Text(args, "contains") is { } c && c.Trim().Length > 0 ? c.Trim() : null;
        HistorySource? source = null;
        if (AppToolArgs.Text(args, AppFields.Source) is { Length: > 0 } sourceText)
        {
            source = AssistantHistoryNames.TryParseSource(sourceText, out var parsed)
                ? parsed
                : throw new AppToolArgumentException(AppFields.Source, "must be editor, script, grid_edit, schema_browser, monitor, extension, agent, data_copy or table_editor");
        }

        DateTimeOffset? since = null;
        if (AppToolArgs.Text(args, AppFields.Since) is { Length: > 0 } sinceText)
        {
            since = DateTimeOffset.TryParse(sinceText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
                ? at
                : throw new AppToolArgumentException(AppFields.Since, "must be an ISO 8601 time");
        }

        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        if (scope.Connection is not { } connection)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ConnectionRequired, AssistantRunMessages.ChatNoConnection);
        }

        if (History is not { } history)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NotImplemented, AssistantRunMessages.HistoryMissing);
        }

        // 운영 접속이어도 SQL 글을 보낸다(사용자 결정 2026-12-22, 변경 일지와 같은 규칙 한 곳): 가리는 대화면 대화 사전으로 가린 글이다.
        // 가려야 하는데 못 가리면(사전·가리개 없음) 글을 빼고 찾기 말도 쓰지 않는다: 앱 쪽 원문에서 찾아 맞은 것만 주면 글 없이도 값을 더듬을 수 있다.
        // 사전이 없는 가리는 대화는 관문이 먼저 거부하므로(literal_mask_unavailable) 여기서는 가리개가 없을 때만 닿는다.
        var withText = AssistantRunPolicy.SendsRunSqlText(scope.MaskLiterals, scope.Literals is not null && Masker is not null);
        var containsIgnored = !withText && contains is not null;
        if (containsIgnored)
        {
            contains = null;
        }

        var vault = withText && scope.MaskLiterals ? scope.Literals : null;

        var query = new HistoryQuery { ProfileId = connection.ProfileId, From = since, Limit = contains is null && source is null ? limit : Scan };
        var entries = new JsonArray();
        foreach (var entry in await history.SearchAsync(query, ct).ConfigureAwait(false))
        {
            if (entries.Count >= limit)
            {
                break;
            }

            if (entry.ProfileId != connection.ProfileId || (source is not null && entry.Source != source))
            {
                continue;
            }

            if (contains is not null && !Seen(entry.SqlText, vault).Contains(contains, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            entries.Add(Entry(entry, withText));
        }

        var result = new JsonObject { ["entries"] = entries };
        if (!withText)
        {
            result["sql_text_omitted"] = true;
            if (containsIgnored)
            {
                result["contains_ignored"] = true;
            }

            result["note"] = containsIgnored ? AssistantRunMessages.HistoryUnmaskedContainsIgnored : AssistantRunMessages.HistoryUnmaskedNoText;
        }

        return AppToolOutputs.OkWithRows(result, entries.Count) with { ProfileId = connection.ProfileId };
    });

    /// <summary>모델이 볼 글: 가리는 대화면 대화 사전으로 가린 글(관문이 같은 사전으로 가리므로 같은 글), 아니면 원문.</summary>
    private string Seen(string sql, LiteralVault? vault)
    {
        if (vault is null)
        {
            return sql;
        }

        try
        {
            return Masker!.MaskPredicate(sql, vault);
        }
        catch (Exception)
        {
            return ISqlLiteralMasker.RedactedPlaceholder;
        }
    }

    private static JsonObject Entry(HistoryEntry entry, bool withText)
    {
        var clipped = entry.SqlText.Length > MaxSqlChars;
        var json = new JsonObject
        {
            ["id"] = entry.Id,
            ["at"] = entry.ExecutedAt.ToString("O", CultureInfo.InvariantCulture),
            ["source"] = AssistantHistoryNames.Snake(entry.Source.ToString()),
            ["status"] = AssistantHistoryNames.Snake(entry.Status.ToString()),
        };
        if (entry.ElapsedMs is { } elapsed)
        {
            json["elapsed_ms"] = elapsed;
        }

        if (withText)
        {
            json["sql_text"] = clipped ? entry.SqlText[..MaxSqlChars] + "…" : entry.SqlText;
            if (clipped || entry.SqlTruncated)
            {
                json["sql_truncated"] = true;
            }
        }

        if (entry.ErrorCode is { Length: > 0 } code)
        {
            json["error_code"] = code;
        }

        return json;
    }
}

/// <summary>
/// 앱 안 대화의 <c>open_history</c>: <c>get_history</c> 가 준 id 의 SQL 원문을 대화의 접속에 새 탭으로 연다(실행하지 않음).
/// 글은 이력 저장소에서 앱이 직접 읽으므로 모델을 거치지 않는다(가린 값도 원래 값으로 열린다). 대화의 접속 이력이 아니면 없는 것으로 본다.
/// 새 탭 규칙은 <c>new_tab</c> 과 같다(운영 접속이면 DML·DDL·PL/SQL 거부, 「AI·」 제목, 1분 10개).
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class OpenHistoryAssistantHandler(ExternalEditorService service, AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly ExternalEditorService _service = service ?? throw new ArgumentNullException(nameof(service));
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AssistantRunTools.OpenHistory;

    internal IHistoryStore? History { get; set; } = services.GetService(typeof(IHistoryStore)) as IHistoryStore;

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var id = AppToolArgs.Number(invocation.Arguments, "id", 0, 1);
        var title = AppToolArgs.Text(invocation.Arguments, AppFields.Title);
        var (scope, _) = await AssistantRunTargets.ScopeAsync(_cards.Runs, invocation.Session.RunId, Profiles, ct).ConfigureAwait(false);
        if (scope.Connection is not { } connection)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ConnectionRequired, AssistantRunMessages.ChatNoConnection);
        }

        if (History is not { } history)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NotImplemented, AssistantRunMessages.HistoryMissing);
        }

        // 저장소는 실행 시각 순이라 id 이하 중 맨 앞이 그 id 라는 보장이 없다(시계·가져온 이력): id 이하를 넉넉히 읽어 찾는다.
        var found = (await history.SearchAsync(new HistoryQuery { ProfileId = connection.ProfileId, BeforeId = id + 1, Limit = 500 }, ct).ConfigureAwait(false))
            .FirstOrDefault(e => e.Id == id && e.ProfileId == connection.ProfileId);
        if (found is null)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, AssistantRunMessages.HistoryNotFound);
        }

        var output = await ExternalRunSupport.OnUiAsync(() => Task.FromResult(NewTabAssistantHandler.Open(_service, scope, found.SqlText, title))).ConfigureAwait(false);
        if (found.SqlTruncated && !output.IsError && output.Result is { } result)
        {
            result["sql_truncated"] = true;
        }

        return output;
    });
}

/// <summary>이력 출처·상태 낱말(외부 <c>get_history</c> 와 같은 snake_case).</summary>
internal static class AssistantHistoryNames
{
    public static string Snake(string name)
    {
        var text = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0)
            {
                text.Append('_');
            }

            text.Append(char.ToLowerInvariant(name[i]));
        }

        return text.ToString();
    }

    public static bool TryParseSource(string text, out HistorySource source)
    {
        var key = text.Replace("_", string.Empty, StringComparison.Ordinal).Replace("-", string.Empty, StringComparison.Ordinal).Trim();
        foreach (var value in Enum.GetValues<HistorySource>())
        {
            if (string.Equals(value.ToString(), key, StringComparison.OrdinalIgnoreCase))
            {
                source = value;
                return true;
            }
        }

        source = default;
        return false;
    }
}
