using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;
using Oranda.App.Features.LockMonitor;
using Oranda.App.Features.LockMonitor.Ai;
using Oranda.App.Features.SqlMonitor;
using Oranda.App.Shell;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Features;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Monitoring;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// <c>open_with</c> 의 모니터 form 들(기능 6 「지금 누가 락 잡고 있어 / 느린 SQL 뭐야」)이 함께 쓰는 규칙.
/// 서버 성능 뷰만 읽는다(창이 이미 하는 읽기). 세션 종료(KILL)는 이 도구가 열지 않는다 — 늘 사람이 락 모니터 창에서 누른다.
/// 이름(사용자·OS 사용자·머신·프로그램·모듈)은 값 수준이 「조회」 미만이거나 이 접속이 리터럴을 가리면(운영·가림 켬, 클라우드) 자리표시로 바꾼다.
/// </summary>
internal static class MonitorRules
{
    /// <summary>이름을 자리표시로 바꿀 때 쓰는 수준: 가림이 필요하면 「메타데이터」(값 수준 「조회」 미만)로 본다.</summary>
    public static AiAccessLevel NameLevel(AgentSession session, ConnectionProfile profile) =>
        OpenWithRules.MasksLiterals(session, profile) ? AiAccessLevel.Metadata : OpenWithRules.LevelOf(session, profile);

    /// <summary>이름을 자리표시로 바꾸는가(<see cref="LockExplainPrompt.Aliases(LockExplainInput, AiAccessLevel, bool)"/> 와 같은 기준).</summary>
    public static bool AliasesNames(AgentSession session, ConnectionProfile profile) =>
        AiAccessPolicy.DataLevel(NameLevel(session, profile), session.Context.LocalAi) < AiAccessLevel.Query;

    /// <summary>모니터가 다른 접속에 열려 있을 때.</summary>
    public static AgentToolOutput OtherConnection(string window, ConnectionProfile monitor, ConnectionProfile chat) =>
        AppToolOutputs.Deny(AgentErrorCodes.Connection,
            $"Not read: the {window} is open on connection \"{monitor.Name}\", not on this chat's connection \"{chat.Name}\". "
            + $"Ask the user to open it on \"{chat.Name}\" (its open-with-another-connection button) or to start the chat on \"{monitor.Name}\".");

    /// <summary>KILL 은 사람만: 결과에 늘 붙인다.</summary>
    public const string KillRule =
        "You cannot end a session. Only the user can kill or disconnect a session, with the buttons of the lock monitor window, after checking with its owner; offer it only as their choice.";
}

/// <summary>
/// <c>open_with</c> form <c>lock_monitor</c>: 이 대화 접속의 락 모니터를 열거나(이미 열려 있으면 그 창의 마지막 읽기) 차단 사슬 전부를 요약해 돌려준다.
/// 허용 수준 Metadata 미만이면 거부. 사슬의 SQL 은 sql_id 만(SQL 글은 창이 고른 줄만 읽는다).
/// </summary>
internal sealed class OpenLockMonitorForm(IServiceProvider services) : IOpenWithForm
{
    public string Form => AssistantOpenForms.LockMonitor;

    public IReadOnlySet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal) { AssistantOpenFields.Refresh };

    /// <summary>시험용: 모니터 창을 다루는 길.</summary>
    internal IMonitorDesk Desk { get; init; } = new AppMonitorDesk(services);

    public async Task<AgentToolOutput> OpenAsync(OpenWithCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var session = call.Session;
        var profile = session.Profile;
        if (OpenWithRules.RequireLevel(session, profile, AiAccessLevel.Metadata, "the lock summary") is { } low)
        {
            return low;
        }

        var open = Desk.OpenLocks();
        var vm = open.FirstOrDefault(v => v.MonitorSession?.Profile.Id == profile.Id);
        string window;
        if (vm is null)
        {
            // 락 모니터는 창 하나를 다시 쓴다: 다른 접속에 열린 창을 이 접속으로 바꾸지 않는다(사람이 보던 창).
            if (open.FirstOrDefault(v => v.MonitorSession is not null) is { MonitorSession.Profile: { } other })
            {
                return MonitorRules.OtherConnection("lock monitor", other, profile);
            }

            vm = await Desk.StartLocksAsync(ct).ConfigureAwait(true);
            if (vm is null)
            {
                return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not read: the lock monitor could not be opened.");
            }

            window = "opened";
        }
        else if (call.Flag(AssistantOpenFields.Refresh, false) || vm.SnapshotAt is null)
        {
            await Desk.RefreshLocksAsync(vm, ct).ConfigureAwait(true);
            window = "refreshed";
        }
        else
        {
            window = "already_open";
        }

        if (Unreadable(vm, profile) is { } refused)
        {
            return refused;
        }

        var input = vm.AiAllChains();
        var aliases = LockExplainPrompt.Aliases(input, MonitorRules.NameLevel(session, profile), session.Context.LocalAi);
        var shown = input.Sessions.Take(LockExplainPrompt.MaxSessions).ToList();
        var text = new StringBuilder();
        foreach (var s in shown)
        {
            text.Append("session ").AppendLine(LockText.Key(s.Key));
            text.AppendLine(LockExplainPrompt.SessionText(s, aliases)).AppendLine();
        }

        var chains = input.Sessions.Count(s => s.BlockerKey is null);
        return OpenWithResults.Ok(Form, AssistantStatus.Done, new JsonObject
        {
            ["connection"] = profile.Name,
            ["window"] = window,
            ["collected_at"] = vm.SnapshotAt?.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            ["chains"] = chains,
            ["sessions"] = input.Sessions.Count,
            ["omitted_sessions"] = input.Sessions.Count - shown.Count,
            ["names"] = aliases is null ? "as_is" : "placeholders",
            ["chains_text"] = chains == 0 ? "No session is blocked by another session right now." : text.ToString().TrimEnd(),
            ["next"] = "Each chain starts with the holder (blocked_by none) and lists the sessions it blocks; SQL is given by sql_id only. "
                + (aliases is null ? string.Empty : "Names are placeholders (USER1, HOST1); say them as given and never guess the real names. ")
                + MonitorRules.KillRule,
        });
    }

    /// <summary>읽지 못한 창(세션 없음·다른 접속·권한 없음·오류)이면 거부. 「읽지 못함」 을 「락 없음」 으로 돌려주지 않는다.</summary>
    private static AgentToolOutput? Unreadable(LockMonitorViewModel vm, ConnectionProfile profile)
    {
        // 권한이 없으면 모니터가 세션을 닫는다: 세션보다 먼저 본다.
        if (vm.State == LockViewState.Denied)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.NotAllowed,
                "Not read: the account may not read the lock views (V$SESSION, V$LOCK). The lock monitor window shows what is missing.");
        }

        if (vm.MonitorSession?.Profile is not { } monitor)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not read: the lock monitor has no session (" + vm.StatusText + ").");
        }

        if (monitor.Id != profile.Id)
        {
            return MonitorRules.OtherConnection("lock monitor", monitor, profile);
        }

        if (vm.HasError)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not read: the lock monitor's last read failed (" + vm.ErrorText + ").");
        }

        return vm.SnapshotAt is null
            ? AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not read: the lock monitor has not read the server yet (" + vm.StatusText + ").")
            : null;
    }
}

/// <summary>
/// <c>open_with</c> form <c>sql_monitor</c>: 이 대화 접속의 SQL 모니터를 열거나(이미 열려 있으면 그 창의 목록) Top SQL 목록을 돌려준다.
/// 허용 수준 Metadata 면 통계와 sql_id 만, Plan 이상이면 SQL 글 앞부분도(가림 규칙을 거쳐, 가리지 못하면 뺀다).
/// </summary>
internal sealed class OpenSqlMonitorForm(IServiceProvider services) : IOpenWithForm
{
    /// <summary>돌려줄 줄 수 기본값.</summary>
    public const int DefaultTop = 20;

    /// <summary>돌려줄 줄 수 상한.</summary>
    public const int MaxTop = 50;

    /// <summary>SQL 글 앞부분의 글자 수 상한.</summary>
    public const int MaxTextChars = 300;

    private static readonly Dictionary<string, TopSqlOrder> Orders = new(StringComparer.OrdinalIgnoreCase)
    {
        ["elapsed"] = TopSqlOrder.ElapsedTime,
        ["cpu"] = TopSqlOrder.CpuTime,
        ["buffer_gets"] = TopSqlOrder.BufferGets,
        ["disk_reads"] = TopSqlOrder.DiskReads,
        ["executions"] = TopSqlOrder.Executions,
        ["elapsed_per_exec"] = TopSqlOrder.ElapsedPerExecution,
    };

    public string Form => AssistantOpenForms.SqlMonitor;

    public IReadOnlySet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        AssistantOpenFields.Refresh,
        AssistantOpenFields.OrderBy,
        AssistantOpenFields.Top,
    };

    /// <summary>시험용: 모니터 창을 다루는 길.</summary>
    internal IMonitorDesk Desk { get; init; } = new AppMonitorDesk(services);

    /// <summary>SQL 글을 가리는 가리개(시험이 넣는다).</summary>
    internal ISqlLiteralMasker? Masker { get; init; } = services.GetService(typeof(ISqlLiteralMasker)) as ISqlLiteralMasker;

    public async Task<AgentToolOutput> OpenAsync(OpenWithCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var session = call.Session;
        var profile = session.Profile;
        if (OpenWithRules.RequireLevel(session, profile, AiAccessLevel.Metadata, "the top SQL summary") is { } low)
        {
            return low;
        }

        TopSqlOrder? order = null;
        if (call.Text(AssistantOpenFields.OrderBy) is { } orderText)
        {
            if (!Orders.TryGetValue(orderText, out var parsed))
            {
                return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments, "order_by must be one of: " + string.Join(", ", Orders.Keys) + ".");
            }

            order = parsed;
        }

        var top = call.Number(AssistantOpenFields.Top, DefaultTop, 1, MaxTop);
        var open = Desk.OpenSql();
        var vm = open.FirstOrDefault(v => v.MonitorSession?.Profile.Id == profile.Id);
        string window;
        DateTimeOffset? before;
        if (vm is null)
        {
            if (open.FirstOrDefault(v => v.MonitorSession is not null) is { MonitorSession.Profile: { } other })
            {
                return MonitorRules.OtherConnection("SQL monitor", other, profile);
            }

            vm = await Desk.StartSqlAsync(ct).ConfigureAwait(true);
            if (vm is null)
            {
                return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not read: the SQL monitor could not be opened.");
            }

            window = "opened";
            before = null;
            if (order is { } wanted && vm.OrderBy != wanted && vm.ResultsAt is not null)
            {
                before = vm.ResultsAt;
                vm.OrderBy = wanted;
                await Desk.SearchSqlAsync(vm, ct).ConfigureAwait(true);
            }
        }
        else if (call.Flag(AssistantOpenFields.Refresh, false) || (order is { } wanted && vm.OrderBy != wanted) || vm.ResultsAt is null)
        {
            before = vm.ResultsAt;
            if (order is { } next)
            {
                vm.OrderBy = next;
            }

            await Desk.SearchSqlAsync(vm, ct).ConfigureAwait(true);
            window = "refreshed";
        }
        else
        {
            window = "already_open";
            before = null;
        }

        if (Unreadable(vm, profile, before) is { } refused)
        {
            return refused;
        }

        var withText = OpenWithRules.LevelOf(session, profile) >= AiAccessLevel.Plan;
        var aliases = MonitorRules.AliasesNames(session, profile) ? new AiAliasMap() : null;
        var dropped = 0;
        var list = new JsonArray();
        foreach (var row in vm.Results.Take(top).Select(i => i.Row))
        {
            var item = new JsonObject
            {
                ["sql_id"] = row.Cursor.SqlId,
                ["child"] = row.Cursor.ChildNumber,
                ["executions"] = row.Executions,
                ["elapsed_s"] = Math.Round(row.ElapsedSeconds, 3),
                ["cpu_s"] = Math.Round(row.CpuSeconds, 3),
                ["elapsed_per_exec_s"] = row.Executions > 0 ? Math.Round(row.ElapsedSeconds / row.Executions, 4) : null,
                ["buffer_gets"] = row.BufferGets,
                ["disk_reads"] = row.DiskReads,
                ["rows_processed"] = row.RowsProcessed,
                ["schema"] = row.ParsingSchema,
                ["module"] = aliases is null ? row.Module : aliases.Alias(AiAliasKind.Module, row.Module),
                ["last_active"] = row.LastActiveTime?.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            };
            if (withText && !string.IsNullOrWhiteSpace(row.SqlTextPreview))
            {
                var preview = row.SqlTextPreview.ReplaceLineEndings(" ").Trim();
                preview = preview.Length <= MaxTextChars ? preview : preview[..MaxTextChars] + " …";
                if (OpenWithRules.ForAi(session, profile, preview, Masker) is { } safe)
                {
                    item["text"] = safe;
                }
                else
                {
                    dropped++;
                }
            }

            list.Add(item);
        }

        var note = !withText
            ? "SQL texts are not included: the AI access level of this connection is Metadata (Plan or higher adds them). "
            : dropped > 0 ? string.Create(CultureInfo.InvariantCulture, $"{dropped} SQL texts were left out because their literals could not be hidden. ") : string.Empty;
        return OpenWithResults.Ok(Form, AssistantStatus.Done, new JsonObject
        {
            ["connection"] = profile.Name,
            ["window"] = window,
            ["order_by"] = Orders.First(o => o.Value == vm.OrderBy).Key,
            ["read_at"] = vm.ResultsAt?.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture),
            ["listed"] = vm.Results.Count,
            ["returned"] = list.Count,
            ["sql"] = list,
            ["next"] = note
                + "The numbers are totals since each cursor was loaded (elapsed_s and cpu_s in seconds). To look into one SQL, the user can select it in the SQL monitor window (plan, binds, tuning). "
                + MonitorRules.KillRule,
        });
    }

    /// <summary>읽지 못한 창이면 거부. 다시 읽었는데 목록 시각이 그대로면 그 읽기가 실패한 것이다(창의 상태 줄이 까닭).</summary>
    private static AgentToolOutput? Unreadable(SqlMonitorViewModel vm, ConnectionProfile profile, DateTimeOffset? before)
    {
        if (vm.MonitorSession?.Profile is not { } monitor || !vm.IsOpen)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not read: the SQL monitor has no session (" + vm.StatusText + ").");
        }

        if (monitor.Id != profile.Id)
        {
            return MonitorRules.OtherConnection("SQL monitor", monitor, profile);
        }

        if (vm.ResultsAt is null || (before is { } old && vm.ResultsAt == old))
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, "Not read: the SQL monitor could not read the shared pool (" + vm.StatusText + ").");
        }

        return null;
    }
}

/// <summary>락·SQL 모니터 창을 다루는 길(시험에서는 가짜). UI 스레드에서 부른다.</summary>
internal interface IMonitorDesk
{
    /// <summary>열려 있는 락 모니터 창들.</summary>
    IReadOnlyList<LockMonitorViewModel> OpenLocks();

    /// <summary>메뉴 명령으로 락 모니터를 열고 첫 읽기가 화면에 들어간 뒤의 창. 열지 못하면 null.</summary>
    Task<LockMonitorViewModel?> StartLocksAsync(CancellationToken ct);

    /// <summary>열린 락 모니터를 다시 읽는다(화면에 들어간 뒤 돌아온다).</summary>
    Task RefreshLocksAsync(LockMonitorViewModel vm, CancellationToken ct);

    /// <summary>열려 있는 SQL 모니터 창들.</summary>
    IReadOnlyList<SqlMonitorViewModel> OpenSql();

    /// <summary>메뉴 명령으로 SQL 모니터를 열고 첫 목록이 화면에 들어간 뒤의 창. 열지 못하면 null.</summary>
    Task<SqlMonitorViewModel?> StartSqlAsync(CancellationToken ct);

    /// <summary>열린 SQL 모니터를 다시 읽는다(화면에 들어간 뒤 돌아온다).</summary>
    Task SearchSqlAsync(SqlMonitorViewModel vm, CancellationToken ct);
}

/// <summary>앱의 락·SQL 모니터. 여는 일은 메뉴 명령에 맡긴다(창 닫힘에 세션 닫기·KILL 확인 창 같은 연결을 명령이 한다).</summary>
internal sealed class AppMonitorDesk(IServiceProvider services) : IMonitorDesk
{
    /// <summary>SQL 모니터를 여는 메뉴 명령.</summary>
    public const string SqlMonitorOpen = "oranda.monitor.sql";

    public IReadOnlyList<LockMonitorViewModel> OpenLocks() => Panels<LockMonitorViewModel>();

    public async Task<LockMonitorViewModel?> StartLocksAsync(CancellationToken ct)
    {
        await RunAsync(LockMonitorCommands.Open, ct).ConfigureAwait(true);
        return Front<LockMonitorViewModel>();
    }

    public async Task RefreshLocksAsync(LockMonitorViewModel vm, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vm);
        await vm.RefreshAsync(ct).ConfigureAwait(true);
        await SettleAsync(ct).ConfigureAwait(true);
    }

    public IReadOnlyList<SqlMonitorViewModel> OpenSql() => Panels<SqlMonitorViewModel>();

    public async Task<SqlMonitorViewModel?> StartSqlAsync(CancellationToken ct)
    {
        await RunAsync(SqlMonitorOpen, ct).ConfigureAwait(true);
        return Front<SqlMonitorViewModel>();
    }

    public async Task SearchSqlAsync(SqlMonitorViewModel vm, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(vm);
        await vm.SearchAsync(ct).ConfigureAwait(true);
        await SettleAsync(ct).ConfigureAwait(true);
    }

    /// <summary>모니터는 읽은 결과를 UI 스레드에 나중에 넣는다(PostToUi): 낮은 우선순위로 한 바퀴 돌려 들어간 뒤에 본다.</summary>
    private static async Task SettleAsync(CancellationToken ct)
    {
        if (Application.Current is not null)
        {
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background, ct);
        }
    }

    private async Task RunAsync(string commandId, CancellationToken ct)
    {
        if (services.GetService(typeof(ICommandRegistry)) is ICommandRegistry registry && services.GetService(typeof(ContextKeyService)) is ContextKeyService keys)
        {
            await registry.ExecuteAsync(commandId, keys, null, ct).ConfigureAwait(true);
            await SettleAsync(ct).ConfigureAwait(true);
        }
    }

    private List<T> Panels<T>()
        where T : class =>
        (services.GetService(typeof(IShellUi)) as IShellUi)?.Docking.Documents.Select(d => d.Panel).OfType<T>().ToList() ?? [];

    /// <summary>앞 문서가 그 창이면 그것, 아니면 열린 것 가운데 처음.</summary>
    private T? Front<T>()
        where T : class =>
        (services.GetService(typeof(IShellUi)) as IShellUi)?.Docking is { } docking
            ? docking.ActiveDocument?.Panel as T ?? docking.Documents.Select(d => d.Panel).OfType<T>().FirstOrDefault()
            : null;
}
