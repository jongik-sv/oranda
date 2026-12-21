using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using Oranda.App.Features.ChangeJournal;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Journal;
using Oranda.Core.Rollback;
using Oranda.Core.Shell;
using Oranda.App.Shell;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// <c>open_with</c> form <c>change_journal</c>(기능 11 「어제 뭐 바꿨지 / 롤백해줘」).
/// <list type="bullet">
/// <item>기간 요약: 이 대화 접속의 변경(DDL 보관본·DML 커밋 묶음)을 기간으로 골라 돌려준다. 저장소에 기간 조건이 없으므로 최근 <see cref="ReadLimit"/> 개를 읽어 거르고,
/// 그 안에서 기간 시작까지 닿지 못했으면 <c>truncated</c> 로 알린다.</item>
/// <item>원복: <c>group_id</c> 하나만 주면 그 묶음을 다시 읽어(이 대화 접속의 것인지, 원복 스크립트가 있는지) 변경 일지를 그 묶음으로 채우고 원복 스크립트 탭을 연다.
/// 원복 실행(<c>oranda.rollback.runScript</c>)은 부르지 않는다 — 늘 사람.</item>
/// </list>
/// 허용 수준 Metadata 미만이면 거부. 문장 글은 값 수준 「조회+행 값」 이고 운영 접속이 아닐 때만 보낸다(가림 규칙을 거쳐, 가리지 못하면 뺀다).
/// </summary>
internal sealed class OpenChangeJournalForm(IServiceProvider services) : IOpenWithForm
{
    /// <summary>저장소마다 읽는 최근 줄 수.</summary>
    public const int ReadLimit = 1000;

    /// <summary>돌려주는 변경 수 상한(넘으면 합계만).</summary>
    public const int MaxChanges = 200;

    /// <summary>묶음 하나에서 돌려주는 문장 수 상한.</summary>
    public const int MaxStatements = 20;

    /// <summary>문장 글 하나의 글자 수 상한.</summary>
    public const int MaxTextChars = 300;

    public string Form => AssistantOpenForms.ChangeJournal;

    public IReadOnlySet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        AssistantOpenFields.From,
        AssistantOpenFields.To,
        AssistantOpenFields.GroupId,
    };

    /// <summary>시험용: 저장소·변경 일지 창을 다루는 길.</summary>
    internal IJournalDesk Desk { get; init; } = new AppJournalDesk(services);

    /// <summary>지금 시각(시험이 고정한다).</summary>
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.Now;

    /// <summary>문장 글을 가리는 가리개(시험이 넣는다).</summary>
    internal ISqlLiteralMasker? Masker { get; init; } = services.GetService(typeof(ISqlLiteralMasker)) as ISqlLiteralMasker;

    public async Task<AgentToolOutput> OpenAsync(OpenWithCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var session = call.Session;
        if (OpenWithRules.RequireLevel(session, session.Profile, AiAccessLevel.Metadata, "the change journal") is { } low)
        {
            return low;
        }

        if (call.Args.ContainsKey(AssistantOpenFields.GroupId))
        {
            if (call.Args.ContainsKey(AssistantOpenFields.From) || call.Args.ContainsKey(AssistantOpenFields.To))
            {
                return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, "Pass group_id alone: it opens one group's rollback script, and from/to are for the list.");
            }

            return await RollbackAsync(session, call.Number(AssistantOpenFields.GroupId, 0, 1), ct).ConfigureAwait(true);
        }

        return await SummaryAsync(call, ct).ConfigureAwait(true);
    }

    private async Task<AgentToolOutput> SummaryAsync(OpenWithCall call, CancellationToken ct)
    {
        var session = call.Session;
        var profile = session.Profile;
        var now = Now();
        if (!TryTime(call.Text(AssistantOpenFields.To), endOfDay: true, out var to, out var badTo))
        {
            return badTo!;
        }

        if (!TryTime(call.Text(AssistantOpenFields.From), endOfDay: false, out var from, out var badFrom))
        {
            return badFrom!;
        }

        var end = to ?? now;
        var start = from ?? end.AddHours(-24);
        if (start > end)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, "from must not be after to.");
        }

        var read = await Desk.ReadAsync(ReadLimit, ct).ConfigureAwait(true);
        if (read.Errors.Count > 0 && read.Entries.Count == 0 && read.Groups.Count == 0)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not read: the change journal could not be read (" + string.Join("; ", read.Errors) + ").");
        }

        bool InPeriod(DateTimeOffset at) => at >= start && at <= end;
        var entries = read.Entries.Where(e => e.ProfileId == profile.Id && InPeriod(e.CapturedAt)).ToList();
        var groups = read.Groups.Where(g => g.ProfileId == profile.Id && InPeriod(g.EndedAt ?? g.StartedAt)).ToList();

        // 최근 몇 개만 읽었으므로, 꽉 찬 쪽의 가장 옛 줄이 기간 시작보다 뒤면 그보다 앞 변경은 못 봤다.
        var truncated = (read.Entries.Count >= ReadLimit && read.Entries.Min(e => e.CapturedAt) > start)
            || (read.Groups.Count >= ReadLimit && read.Groups.Min(g => g.EndedAt ?? g.StartedAt) > start);

        var level = OpenWithRules.LevelOf(session, profile);
        // 운영이면 문장 글을 빼는 규칙은 get_history 와 한 곳이다(AssistantRunPolicy.SendsRunSqlText, 사용자 결정 2026-12-21).
        var production = !AssistantRunPolicy.SendsRunSqlText(profile.Environment);
        var withText = !production && AiAccessPolicy.DataLevel(level, session.Context.LocalAi) >= AiAccessLevel.QueryRows;
        var dropped = 0;
        var changes = entries.Select(e => (At: e.CapturedAt, Node: Entry(e)))
            .Concat(groups.Select(g => (At: g.EndedAt ?? g.StartedAt, Node: Group(g))))
            .OrderBy(c => c.At)
            .ToList();
        var list = new JsonArray();
        foreach (var change in changes.Take(MaxChanges))
        {
            list.Add(change.Node);
        }

        var note = production
            ? "Statement texts are not included: this is a production connection. "
            : !withText
                ? "Statement texts are not included: the AI access level of this connection is below Query and rows. "
                : dropped > 0 ? string.Create(CultureInfo.InvariantCulture, $"{dropped} statement texts were left out because their literals could not be hidden. ") : string.Empty;
        return OpenWithResults.Ok(Form, AssistantStatus.Done, new JsonObject
        {
            ["connection"] = profile.Name,
            ["from"] = start.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            ["to"] = end.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            ["ddl_changes"] = entries.Count,
            ["dml_groups"] = groups.Count,
            ["rows_total"] = groups.Sum(g => g.RowsTotal),
            ["returned"] = list.Count,
            ["truncated"] = truncated,
            ["changes"] = list,
            ["next"] = note
                + (truncated ? "Only the newest changes were read, so changes near the start of the period may be missing; say so. " : string.Empty)
                + (list.Count < changes.Count ? string.Create(CultureInfo.InvariantCulture, $"Only the first {list.Count} of {changes.Count} changes are listed. ") : string.Empty)
                + "To undo a DML group whose can_rollback is true, call again with only its group_id; the rollback script opens in a new tab and is not run, and only the user runs it. "
                + "DDL changes have no rollback script: the change journal keeps the definition from before each change.",
        });

        JsonObject Entry(JournalEntry e)
        {
            var node = new JsonObject
            {
                ["at"] = e.CapturedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ["kind"] = e.Cause == JournalCause.Compile ? "COMPILE" : "DDL",
                ["object"] = e.Owner + "." + e.Name,
                ["object_type"] = e.ObjectType,
            };
            if (e.IsFailure)
            {
                node["outcome"] = "the previous definition could not be kept";
            }

            if (Text(e.StatementSummary) is { } text)
            {
                node["text"] = text;
            }

            return node;
        }

        JsonObject Group(RollbackGroup g)
        {
            var item = new RollbackGroupItem(g);
            var statements = new JsonArray();
            foreach (var s in g.Statements.OrderBy(s => s.Seq).Take(MaxStatements))
            {
                var st = new JsonObject
                {
                    ["verb"] = s.Verb.ToString().ToUpperInvariant(),
                    ["table"] = s.Table is { } t ? RollbackGroupItem.Name(t) : null,
                    ["rows"] = s.RowsAffected,
                };
                if (Text(s.Summary) is { } text)
                {
                    st["text"] = text;
                }

                statements.Add(st);
            }

            return new JsonObject
            {
                ["group_id"] = g.Id,
                ["at"] = (g.EndedAt ?? g.StartedAt).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                ["kind"] = "DML",
                ["tables"] = new JsonArray([.. g.Tables.Select(t => (JsonNode?)RollbackGroupItem.Name(t))]),
                ["rows"] = g.RowsTotal,
                ["outcome"] = Outcome(g),
                ["can_rollback"] = item.CanOpenScript,
                ["rollback_script"] = ScriptState(g.State),
                ["statements"] = statements,
                ["more_statements"] = Math.Max(0, g.Statements.Count - MaxStatements),
            };
        }

        string? Text(string? raw)
        {
            if (!withText || string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var one = raw.ReplaceLineEndings(" ").Trim();
            one = one.Length <= MaxTextChars ? one : one[..MaxTextChars] + " …";
            var safe = OpenWithRules.ForAi(session, profile, one, Masker);
            if (safe is null)
            {
                dropped++;
            }

            return safe;
        }
    }

    private async Task<AgentToolOutput> RollbackAsync(AgentSession session, int groupId, CancellationToken ct)
    {
        var profile = session.Profile;
        var group = await Desk.GroupAsync(groupId, ct).ConfigureAwait(true);
        if (group is null)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments,
                $"No DML group #{groupId} is in the change journal. List the changes first (call without group_id) and use a group_id from there.");
        }

        if (group.ProfileId != profile.Id)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.Connection,
                $"Not opened: group #{groupId} was made on connection \"{group.ProfileName}\", not on this chat's connection \"{profile.Name}\".");
        }

        if (!new RollbackGroupItem(group).CanOpenScript)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed,
                $"Not opened: group #{groupId} has no rollback script ({ScriptState(group.State)}"
                + (string.IsNullOrWhiteSpace(group.StateReason) ? string.Empty : ": " + group.StateReason.Trim()) + ").");
        }

        var opened = await Desk.OpenRollbackAsync(groupId, ct).ConfigureAwait(true);
        if (!opened.Opened)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "The rollback script did not open: " + (opened.Error ?? "the change journal is not available") + ".");
        }

        return OpenWithResults.Ok(Form, AssistantStatus.Done, new JsonObject
        {
            ["group_id"] = groupId,
            ["tables"] = new JsonArray([.. group.Tables.Select(t => (JsonNode?)RollbackGroupItem.Name(t))]),
            ["rows"] = group.RowsTotal,
            ["rollback_script"] = ScriptState(group.State),
            ["listed"] = opened.Listed,
            ["next"] = (opened.Listed
                    ? "The change journal shows the group with its rollback preview, and its rollback script is open in a new SQL tab. "
                    : "The rollback script is open in a new SQL tab; the change journal's current filter does not list the group. ")
                + "Nothing was run. Only the user runs it, after reading it; rows changed again since then can make it fail or undo later work."
                + (group.State == RollbackScriptState.Confirmed ? string.Empty : " The script is not confirmed complete; say so."),
        });
    }

    /// <summary>시각 하나를 읽는다. 날짜만이면 시작은 그날 0시, 끝은 그날 끝. 이 PC 시간대.</summary>
    private static bool TryTime(string? text, bool endOfDay, out DateTimeOffset? value, out AgentToolOutput? refusal)
    {
        value = null;
        refusal = null;
        if (text is null)
        {
            return true;
        }

        if (DateTime.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var day))
        {
            var local = new DateTimeOffset(day.Date, TimeZoneInfo.Local.GetUtcOffset(day.Date));
            value = endOfDay ? local.AddDays(1).AddTicks(-1) : local;
            return true;
        }

        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
        {
            value = parsed;
            return true;
        }

        refusal = AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, $"'{text}' is not a date or time. Use an ISO form such as 2026-12-20 or 2026-12-20T09:00.");
        return false;
    }

    private static string Outcome(RollbackGroup g) => g.EndKind switch
    {
        TransactionEndKind.Commit => "committed",
        TransactionEndKind.Rollback or TransactionEndKind.RollbackToSavepoint => "rolled back",
        _ when g.State == RollbackScriptState.Open => "open (not committed yet)",
        _ => "unknown",
    };

    private static string ScriptState(RollbackScriptState state) => state switch
    {
        RollbackScriptState.Confirmed => "ready",
        RollbackScriptState.Incomplete => "incomplete",
        RollbackScriptState.Unverified => "needs checking",
        RollbackScriptState.Invalid => "invalid (the work was rolled back)",
        RollbackScriptState.Open => "not yet (open transaction)",
        _ => "not made",
    };
}

/// <summary>변경 일지 읽기 결과. 저장소 하나가 실패하면 그 까닭이 <see cref="Errors"/> 에 남는다.</summary>
internal sealed record JournalRead(IReadOnlyList<JournalEntry> Entries, IReadOnlyList<RollbackGroup> Groups, IReadOnlyList<string> Errors);

/// <summary>원복 스크립트를 열었는가. <see cref="Listed"/> = 변경 일지 목록에서 그 묶음을 골랐다.</summary>
internal readonly record struct JournalOpened(bool Listed, bool Opened, string? Error);

/// <summary>변경 일지 저장소·창을 다루는 길(시험에서는 가짜). UI 스레드에서 부른다.</summary>
internal interface IJournalDesk
{
    /// <summary>저장소마다 최근 <paramref name="limit"/> 줄(모든 접속).</summary>
    Task<JournalRead> ReadAsync(int limit, CancellationToken ct);

    /// <summary>DML 묶음 하나. 없으면 null.</summary>
    Task<RollbackGroup?> GroupAsync(long id, CancellationToken ct);

    /// <summary>변경 일지를 그 묶음으로 채우고 원복 스크립트 탭을 연다. 실행하지 않는다.</summary>
    Task<JournalOpened> OpenRollbackAsync(long groupId, CancellationToken ct);
}

/// <summary>앱의 변경 일지 저장소와 창.</summary>
internal sealed class AppJournalDesk(IServiceProvider services) : IJournalDesk
{
    /// <summary>변경 일지 창을 여는 메뉴 명령.</summary>
    public const string OpenCommand = "oranda.view.changeJournal";

    public async Task<JournalRead> ReadAsync(int limit, CancellationToken ct)
    {
        var errors = new List<string>();
        IReadOnlyList<JournalEntry> entries = [];
        IReadOnlyList<RollbackGroup> groups = [];
        if (services.GetService(typeof(IChangeJournalStore)) is IChangeJournalStore journal)
        {
            try
            {
                entries = await journal.SearchAsync(new JournalQuery { Limit = limit }, ct).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add("DDL journal: " + ex.Message);
            }
        }

        if (services.GetService(typeof(IRollbackStore)) is IRollbackStore rollback)
        {
            try
            {
                groups = await rollback.SearchAsync(new RollbackQuery { Limit = limit }, ct).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Add("DML groups: " + ex.Message);
            }
        }

        return new JournalRead(entries, groups, errors);
    }

    public Task<RollbackGroup?> GroupAsync(long id, CancellationToken ct) =>
        services.GetService(typeof(IRollbackStore)) is IRollbackStore rollback ? rollback.GetAsync(id, ct) : Task.FromResult<RollbackGroup?>(null);

    public async Task<JournalOpened> OpenRollbackAsync(long groupId, CancellationToken ct)
    {
        if (services.GetService(typeof(ICommandRegistry)) is ICommandRegistry registry && services.GetService(typeof(ContextKeyService)) is ContextKeyService keys)
        {
            await registry.ExecuteAsync(OpenCommand, keys, null, ct).ConfigureAwait(true);
            if (Application.Current is not null)
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, ct); // 창이 만들어지고 붙을 때까지
            }
        }

        if (ChangeJournalViewModel.Active is not { } journal)
        {
            return new JournalOpened(false, false, "the change journal window could not be opened");
        }

        var (listed, opened, error) = await journal.OpenRollbackForAsync(groupId, ct).ConfigureAwait(true);
        return new JournalOpened(listed, opened, error);
    }
}
