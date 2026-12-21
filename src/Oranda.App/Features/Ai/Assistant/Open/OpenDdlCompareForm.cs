using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.DataCopy;
using Oranda.App.Features.MyBatisWorkspace.Save;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// <c>open_with</c> form <c>ddl_compare</c>(기능 7 「개발이랑 운영 EMP DDL 비교해줘」): 이 대화의 접속과 다른 접속(또는 같은 접속의 다른 객체)의 DDL 을 읽어
/// 비교 창(줄 diff)을 열고, AI 에게는 표 구조의 차이를 돌려준다. 메타데이터만 읽으므로 두 접속 모두 허용 수준 Metadata 이상이면 된다(운영이어도 카드 없음,
/// 「운영 접속은 늘 카드」 는 실행·쓰기 등급 도구의 규칙이다). 다만 다른 접속이 열려 있지 않으면 연결(비밀번호 묻기)은 사람이 카드를 눌러야 한다.
/// 누른 뒤의 결과는 AI 에게 갈 길이 없으므로 같은 값으로 다시 부르면 그 비교를 돌려준다(DB 를 다시 읽지 않는다).
/// </summary>
internal sealed class OpenDdlCompareForm(IServiceProvider services) : IOpenWithForm
{
    public const string CommandId = "oranda.db.ddlExtract";

    /// <summary>카드로 만든 비교를 다시 부르기에 돌려주는 시간.</summary>
    internal static readonly TimeSpan Keep = TimeSpan.FromMinutes(30);

    private static readonly HashSet<string> Types = new(StringComparer.Ordinal)
    {
        "TABLE", "VIEW", "MATERIALIZED VIEW", "INDEX", "SEQUENCE", "SYNONYM", "TRIGGER", "PROCEDURE", "FUNCTION", "PACKAGE", "PACKAGE BODY", "TYPE", "TYPE BODY",
    };

    /// <summary>카드를 눌러 만든 비교(열쇠 → 언제, 결과).</summary>
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, DdlCompareOutcome Outcome)> _pressed = new(StringComparer.Ordinal);

    public string Form => AssistantOpenForms.DdlCompare;

    public IReadOnlySet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        AssistantOpenFields.Object, AssistantOpenFields.ObjectType, AssistantOpenFields.OtherConnection, AssistantOpenFields.OtherObject,
    };

    /// <summary>시험용: 접속·세션·창을 다루는 길.</summary>
    internal IDdlCompareDesk Desk { get; init; } = new AppDdlCompareDesk(services);

    internal TimeProvider Time { get; init; } = TimeProvider.System;

    public async Task<AgentToolOutput> OpenAsync(OpenWithCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var session = call.Session;
        var here = session.Profile;
        var objectText = call.Text(AssistantOpenFields.Object) ?? throw new AppToolArgumentException(AssistantOpenFields.Object, "is required for form ddl_compare");
        var type = (call.Text(AssistantOpenFields.ObjectType) ?? "TABLE").ToUpperInvariant();
        if (!Types.Contains(type))
        {
            throw new AppToolArgumentException(AssistantOpenFields.ObjectType, "must be one of: " + string.Join(", ", Types));
        }

        var there = here;
        if (call.Text(AssistantOpenFields.OtherConnection) is { } otherName)
        {
            var (found, refusal) = OpenWithRules.FindConnection(await Desk.ProfilesAsync(ct).ConfigureAwait(true), otherName);
            if (refusal is not null)
            {
                return refusal;
            }

            there = found!;
        }

        var left = Ref(objectText, here, type);
        var right = Ref(call.Text(AssistantOpenFields.OtherObject) ?? objectText, there, type);
        if (here.Id == there.Id && left == right)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments,
                "Both sides are the same object on the same connection. Pass other_connection, other_object or both.");
        }

        // 두 쪽 수준을 무엇이든 열기 전에 본다.
        foreach (var profile in here.Id == there.Id ? [here] : new[] { here, there })
        {
            if (OpenWithRules.RequireLevel(session, profile, AiAccessLevel.Metadata, "comparing DDL") is { } low)
            {
                return low;
            }
        }

        var key = string.Join('|', here.Id, there.Id, left, right);
        if (_pressed.TryGetValue(key, out var kept) && Time.GetUtcNow() - kept.At < Keep)
        {
            return Result(session, here, there, kept.Outcome, fromCard: true);
        }

        if (Desk.OpenSessionOf(here.Id) is not { } hereSession)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.Connection,
                $"Not opened: connection \"{here.Name}\" is not open in Oranda. Ask the user to connect it first.");
        }

        if (Desk.OpenSessionOf(there.Id) is not { } thereSession)
        {
            // 연결은 사람이: 비밀번호를 물을 수 있어 카드를 누를 때 연다.
            var extra = new JsonObject
            {
                ["next"] = "The other connection is not open. After the user presses the card's run button, call open_with again with the same values: it then returns the differences without asking again.",
            };
            return OpenWithResults.AskUser(services, session, Form, CommandId, OpenWithText.DdlCompareTitle,
                token => PressedAsync(key, here, there, left, right, token),
                string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenWithText.L(OpenWithText.DdlConnectNote), there.Name),
                $"{here.Name} ↔ {there.Name} · {left.Name}", (AssistantOpenNames.OpenWith, Form, key), extra);
        }

        var outcome = await CompareAsync(hereSession, thereSession, here, there, left, right, ct).ConfigureAwait(true);
        if (outcome.Failure is { } failure)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, failure);
        }

        Desk.Show(outcome);
        return Result(session, here, there, outcome, fromCard: false);
    }

    /// <summary>카드를 눌렀다: 다른 접속을 연결하고(사람이 비밀번호를 넣을 수 있다) 비교한 뒤 창을 연다. 연 세션은 닫는다.</summary>
    private async Task<AssistantRunResult> PressedAsync(string key, ConnectionProfile here, ConnectionProfile there, DbObjectRef left, DbObjectRef right, CancellationToken ct)
    {
        if (Desk.OpenSessionOf(here.Id) is not { } hereSession)
        {
            return new AssistantRunResult(AssistantRunStatus.NotUsable, OpenWithText.L(OpenWithText.DdlHereClosed));
        }

        var thereSession = Desk.OpenSessionOf(there.Id);
        var opened = thereSession is null;
        thereSession ??= await Desk.ConnectAsync(there, ct).ConfigureAwait(true);
        if (thereSession is null)
        {
            return new AssistantRunResult(AssistantRunStatus.NotUsable, OpenWithText.L(OpenWithText.DdlNotConnected));
        }

        try
        {
            var outcome = await CompareAsync(hereSession, thereSession, here, there, left, right, ct).ConfigureAwait(true);
            if (outcome.Failure is not null)
            {
                return new AssistantRunResult(AssistantRunStatus.NotUsable, OpenWithText.L(OpenWithText.DdlReadFailed));
            }

            _pressed[key] = (Time.GetUtcNow(), outcome);
            Desk.Show(outcome);
            return new AssistantRunResult(AssistantRunStatus.Done);
        }
        finally
        {
            if (opened)
            {
                await Desk.CloseAsync(thereSession).ConfigureAwait(true);
            }
        }
    }

    private async Task<DdlCompareOutcome> CompareAsync(
        ISession hereSession, ISession thereSession, ConnectionProfile here, ConnectionProfile there, DbObjectRef left, DbObjectRef right, CancellationToken ct)
    {
        if (Desk.Metadata is not { } meta)
        {
            return DdlCompareOutcome.Failed("Not opened: the metadata service is not available.");
        }

        var l = await ReadAsync(meta, hereSession, here, left, ct).ConfigureAwait(true);
        var r = await ReadAsync(meta, thereSession, there, right, ct).ConfigureAwait(true);
        if ((l.Failure ?? r.Failure) is { } failure)
        {
            return DdlCompareOutcome.Failed(failure);
        }

        return new DdlCompareOutcome(l.Side!, r.Side!, DdlCompareDiff.Lines(l.Side!, r.Side!), null);
    }

    private static async Task<(DdlSide? Side, string? Failure)> ReadAsync(IMetadataProvider meta, ISession session, ConnectionProfile profile, DbObjectRef target, CancellationToken ct)
    {
        try
        {
            var ddl = await meta.GetDdlAsync(session, target, new DdlOptions { SqlTerminator = true }, ct).ConfigureAwait(true);
            var table = target.ObjectType == "TABLE" ? await meta.GetTableAsync(session, target, ct).ConfigureAwait(true) : null;
            return (new DdlSide(profile.Name, target, ddl, table), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, $"Could not read the DDL of {target.Owner}.{target.Name} ({target.ObjectType}) on connection \"{profile.Name}\": {ex.Message}");
        }
    }

    /// <summary>AI 에게 줄 결과: 표면 구조 차이, 표가 아니면 줄 diff(가림이 필요하면 가린 글, 가리지 못하면 빼고).</summary>
    private AgentToolOutput Result(AgentSession session, ConnectionProfile here, ConnectionProfile there, DdlCompareOutcome outcome, bool fromCard)
    {
        var masks = OpenWithRules.MasksLiterals(session, here) || OpenWithRules.MasksLiterals(session, there);
        var (added, removed) = MapperLineDiff.Count(outcome.Lines);
        var result = new JsonObject
        {
            ["left"] = $"{here.Name} · {outcome.Left.Object.Owner}.{outcome.Left.Object.Name}",
            ["right"] = $"{there.Name} · {outcome.Right.Object.Owner}.{outcome.Right.Object.Name}",
            ["text_same"] = outcome.Lines.Count == 0,
            ["lines_only_left"] = removed,
            ["lines_only_right"] = added,
            ["window"] = fromCard ? "The user opened the comparison window with the card." : "The comparison window is open.",
        };
        if (outcome.Left.Table is { } lt && outcome.Right.Table is { } rt)
        {
            result["structure"] = DdlCompareDiff.Structure(lt, rt, withLiterals: !masks);
        }

        if (outcome.Lines.Count > 0)
        {
            var diff = DdlCompareDiff.Unified(outcome.Lines);
            var forAi = masks ? OpenWithRules.ForAi(session, OpenWithRules.MasksLiterals(session, here) ? here : there, diff, Desk.Masker) : diff;
            if (forAi is not null)
            {
                result["diff"] = forAi;
            }
            else
            {
                result["diff_withheld"] = "The DDL text could not be masked, so only the structure is given.";
            }
        }

        result["next"] = "Summarize the differences for the user from this result only; do not guess about parts that were not compared.";
        return OpenWithResults.Ok(Form, AssistantStatus.Done, result);
    }

    /// <summary>「OWNER.NAME」 또는 「NAME」(소유자 = 그 접속의 사용자). 따옴표는 벗기고, 따옴표 없는 이름은 대문자로.</summary>
    internal static DbObjectRef Ref(string text, ConnectionProfile profile, string type)
    {
        var parts = text.Trim().Split('.', 2, StringSplitOptions.TrimEntries);
        static string Name(string part) => part.Length > 1 && part[0] == '"' && part[^1] == '"' ? part[1..^1] : part.ToUpperInvariant();
        return parts.Length == 2
            ? new DbObjectRef(Name(parts[0]), Name(parts[1]), type)
            : new DbObjectRef(profile.User.ToUpperInvariant(), Name(parts[0]), type);
    }
}

/// <summary>비교 한 번의 결과. <see cref="Failure"/> 가 있으면 읽지 못했다(AI 에게 보낼 영어 글).</summary>
internal sealed record DdlCompareOutcome(DdlSide Left, DdlSide Right, IReadOnlyList<MapperDiffLine> Lines, string? Failure)
{
    public static DdlCompareOutcome Failed(string failure) =>
        new(new DdlSide(string.Empty, new DbObjectRef(string.Empty, string.Empty, string.Empty), string.Empty, null),
            new DdlSide(string.Empty, new DbObjectRef(string.Empty, string.Empty, string.Empty), string.Empty, null), [], failure);
}

/// <summary>DDL 비교가 쓰는 접속·세션·창. UI 스레드에서 부른다.</summary>
internal interface IDdlCompareDesk
{
    IMetadataProvider? Metadata { get; }

    ISqlLiteralMasker? Masker { get; }

    Task<IReadOnlyList<ConnectionProfile>> ProfilesAsync(CancellationToken ct);

    /// <summary>그 접속의 열린 작업 세션. 없으면 null.</summary>
    ISession? OpenSessionOf(Guid profileId);

    /// <summary>그 접속에 전용 세션을 연다(저장된 비밀번호, 없으면 사람에게 묻는다). 사람이 그만두면 null.</summary>
    Task<ISession?> ConnectAsync(ConnectionProfile profile, CancellationToken ct);

    Task CloseAsync(ISession session);

    /// <summary>비교 창을 연다.</summary>
    void Show(DdlCompareOutcome outcome);
}

/// <summary>앱의 길: 접속 목록·전용 세션은 데이터 복사와 같은 길(<see cref="DataCopyServices"/>).</summary>
internal sealed class AppDdlCompareDesk(IServiceProvider services) : IDdlCompareDesk
{
    private readonly DataCopyServices _copy = new(services);

    public IMetadataProvider? Metadata => services.GetService(typeof(IMetadataProvider)) as IMetadataProvider;

    public ISqlLiteralMasker? Masker => services.GetService(typeof(ISqlLiteralMasker)) as ISqlLiteralMasker;

    public Task<IReadOnlyList<ConnectionProfile>> ProfilesAsync(CancellationToken ct) => _copy.LoadProfilesAsync(ct);

    public ISession? OpenSessionOf(Guid profileId) =>
        SessionRouter.ForProfile(services, profileId) is { } s && s.Profile.Id == profileId ? s : null;

    public Task<ISession?> ConnectAsync(ConnectionProfile profile, CancellationToken ct) => _copy.OpenSessionAsync(profile, ct);

    public Task CloseAsync(ISession session) => ConnectionService.CloseAsync(session);

    public void Show(DdlCompareOutcome outcome)
    {
        var window = new DdlCompareWindow(outcome.Left, outcome.Right, outcome.Lines);
        if (MapperSaveUi.MainWindow() is { } owner)
        {
            window.Show(owner);
        }
    }
}
