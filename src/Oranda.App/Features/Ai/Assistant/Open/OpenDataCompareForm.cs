using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.DataCompare;
using Oranda.App.Features.DataCopy;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;

namespace Oranda.App.Features.Ai.Assistant.Open;

/// <summary>
/// <c>open_with</c> form <c>data_compare</c>(기능 8): 데이터 비교 창을 두 테이블(이 대화의 접속 ↔ 다른 접속, DB 링크 없이 앱이 두 접속을 따로 읽는다)로 채워
/// 비교하고, 다르면 맞추는 스크립트를 새 SQL 탭에 쓴다. 스크립트는 실행하지 않는다(사람이 검토하고 실행한다).
/// 행 값을 읽는 일이라 늘 확인 카드로 사람이 눌러야 하고, AI 에게는 행 값 없이 건수만 돌려준다(두 쪽 허용 수준 Metadata 이상).
/// 누른 뒤의 건수는 AI 에게 갈 길이 없으므로 같은 값으로 다시 부르면 그 결과를 돌려준다.
/// </summary>
internal sealed class OpenDataCompareForm(IServiceProvider services) : IOpenWithForm
{
    public const string CommandId = DataCompareCommands.OpenCommandId;

    internal static readonly TimeSpan Keep = TimeSpan.FromMinutes(30);

    private readonly ConcurrentDictionary<string, (DateTimeOffset At, DataCompareOutcome Outcome)> _pressed = new(StringComparer.Ordinal);

    public string Form => AssistantOpenForms.DataCompare;

    public IReadOnlySet<string> Fields { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        AssistantOpenFields.Object, AssistantOpenFields.OtherConnection, AssistantOpenFields.OtherObject, AssistantOpenFields.KeyColumns,
        AssistantOpenFields.Where, AssistantOpenFields.DeleteExtra, AssistantOpenFields.ScriptFor,
    };

    /// <summary>시험용: 접속 목록과 창을 다루는 길.</summary>
    internal IDataCompareDesk Desk { get; init; } = new AppDataCompareDesk(services);

    internal TimeProvider Time { get; init; } = TimeProvider.System;

    public async Task<AgentToolOutput> OpenAsync(OpenWithCall call, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        var session = call.Session;
        var here = session.Profile;
        var objectText = call.Text(AssistantOpenFields.Object) ?? throw new AppToolArgumentException(AssistantOpenFields.Object, "is required for form data_compare");
        var scriptForThis = call.Text(AssistantOpenFields.ScriptFor) switch
        {
            null or "other" => false,
            "this" => true,
            _ => throw new AppToolArgumentException(AssistantOpenFields.ScriptFor, "must be one of: other, this"),
        };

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

        var hereTable = OpenDdlCompareForm.Ref(objectText, here, "TABLE");
        var thereTable = OpenDdlCompareForm.Ref(call.Text(AssistantOpenFields.OtherObject) ?? objectText, there, "TABLE");
        if (here.Id == there.Id && hereTable == thereTable)
        {
            return AppToolOutputs.Deny(AgentErrorCodes.InvalidArguments,
                "Both sides are the same table on the same connection. Pass other_connection, other_object or both.");
        }

        foreach (var profile in here.Id == there.Id ? [here] : new[] { here, there })
        {
            if (OpenWithRules.RequireLevel(session, profile, AiAccessLevel.Metadata, "comparing table data") is { } low)
            {
                return low;
            }
        }

        // 원본 = 기준, 대상 = 스크립트가 바꿀 쪽.
        var request = scriptForThis
            ? new DataCompareRequest(there, thereTable, here, hereTable)
            : new DataCompareRequest(here, hereTable, there, thereTable);
        var where = call.Text(AssistantOpenFields.Where) is { } w ? OpenWithRules.Restore(session, w) : null;
        request = request with
        {
            Where = where,
            Keys = [.. call.Texts(AssistantOpenFields.KeyColumns).Select(k => k.Trim('"').ToUpperInvariant())],
            DeleteExtra = call.Flag(AssistantOpenFields.DeleteExtra, false),
        };

        var key = request.Key;
        if (_pressed.TryGetValue(key, out var kept) && Time.GetUtcNow() - kept.At < Keep)
        {
            return Result(request, kept.Outcome);
        }

        var note = string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenWithText.L(OpenWithText.DataCompareNote), request.Target.Profile.Name)
            + (where is null ? string.Empty : " WHERE " + where);
        var extra = new JsonObject
        {
            ["next"] = "After the user presses the card's run button, call open_with again with the same values to get the counts. Do not say the tables were compared before that.",
        };
        return OpenWithResults.AskUser(services, session, Form, CommandId, OpenWithText.DataCompareTitle,
            token => PressedAsync(request, token),
            note, $"{request.Source.Profile.Name} {Name(request.Source.Table)} → {request.Target.Profile.Name} {Name(request.Target.Table)}",
            (AssistantOpenNames.OpenWith, Form, key), extra);
    }

    private async Task<AssistantRunResult> PressedAsync(DataCompareRequest request, CancellationToken ct)
    {
        var outcome = await Desk.RunAsync(request, ct).ConfigureAwait(true);
        if (outcome.Failure is { } failure)
        {
            return new AssistantRunResult(AssistantRunStatus.NotUsable, failure);
        }

        _pressed[request.Key] = (Time.GetUtcNow(), outcome);
        return new AssistantRunResult(AssistantRunStatus.Done);
    }

    /// <summary>건수만(행 값 없음).</summary>
    private AgentToolOutput Result(DataCompareRequest request, DataCompareOutcome outcome)
    {
        var differ = outcome.OnlyInSource + outcome.OnlyInTarget + outcome.Changed;
        var result = new JsonObject
        {
            ["source"] = $"{request.Source.Profile.Name} · {Name(request.Source.Table)}",
            ["target"] = $"{request.Target.Profile.Name} · {Name(request.Target.Table)}",
            ["source_rows"] = outcome.SourceRows,
            ["target_rows"] = outcome.TargetRows,
            ["same"] = outcome.Same,
            ["only_in_source"] = outcome.OnlyInSource,
            ["only_in_target"] = outcome.OnlyInTarget,
            ["changed"] = outcome.Changed,
            ["script_opened"] = outcome.ScriptOpened,
            ["next"] = differ == 0
                ? "The compared columns are the same on both sides."
                : outcome.ScriptOpened
                    ? "A script that makes the target match the source is in a new SQL tab of the target connection. It was not run: the user reviews and runs it."
                    : "No script was opened (no chosen kind of difference to fix). Row values are not given to you; the user sees them in the window.",
        };
        if (request.DeleteExtra is false && outcome.OnlyInTarget > 0)
        {
            result["delete_extra_off"] = "Rows only in the target are not deleted by the script unless delete_extra is true.";
        }

        return OpenWithResults.Ok(Form, AssistantStatus.Done, result, outcome.SourceRows + outcome.TargetRows);
    }

    private static string Name(DbObjectRef table) => $"{table.Owner}.{table.Name}";
}

/// <summary>비교할 두 쪽: 원본(기준)·대상(스크립트가 바꿀 쪽).</summary>
internal sealed record DataCompareRequest(ConnectionProfile SourceProfile, DbObjectRef SourceTable, ConnectionProfile TargetProfile, DbObjectRef TargetTable)
{
    public string? Where { get; init; }

    public IReadOnlyList<string> Keys { get; init; } = [];

    public bool DeleteExtra { get; init; }

    public (ConnectionProfile Profile, DbObjectRef Table) Source => (SourceProfile, SourceTable);

    public (ConnectionProfile Profile, DbObjectRef Table) Target => (TargetProfile, TargetTable);

    /// <summary>같은 부탁인지 가리는 열쇠.</summary>
    public string Key => string.Join('|', SourceProfile.Id, SourceTable, TargetProfile.Id, TargetTable, Where, string.Join(',', Keys), DeleteExtra);
}

/// <summary>비교 한 번의 건수. <see cref="Failure"/> 가 있으면 비교하지 못했다(화면 언어 글, 카드에 보인다).</summary>
internal sealed record DataCompareOutcome(long SourceRows, long TargetRows, long Same, int OnlyInSource, int OnlyInTarget, int Changed, bool ScriptOpened, string? Failure = null);

/// <summary>데이터 비교가 쓰는 접속 목록·창. UI 스레드에서 부른다.</summary>
internal interface IDataCompareDesk
{
    Task<IReadOnlyList<ConnectionProfile>> ProfilesAsync(CancellationToken ct);

    /// <summary>창을 열어 채우고 비교한 뒤, 다르면 스크립트를 새 탭에 연다(실행하지 않는다).</summary>
    Task<DataCompareOutcome> RunAsync(DataCompareRequest request, CancellationToken ct);
}

/// <summary>앱의 데이터 비교 창(<see cref="DataCompareCommands.ShowAsync"/>, 하나만).</summary>
internal sealed class AppDataCompareDesk(IServiceProvider services) : IDataCompareDesk
{
    public Task<IReadOnlyList<ConnectionProfile>> ProfilesAsync(CancellationToken ct) => new DataCopyServices(services).LoadProfilesAsync(ct);

    public async Task<DataCompareOutcome> RunAsync(DataCompareRequest request, CancellationToken ct)
    {
        var window = await DataCompareCommands.ShowAsync(services, ct).ConfigureAwait(true);
        if (window.DataContext is not DataCompareViewModel vm)
        {
            return Failed(OpenWithText.L(OpenWithText.DataCompareNoWindow));
        }

        if (vm.IsBusy)
        {
            return Failed(OpenWithText.L(OpenWithText.DataCompareBusy));
        }

        // 이미 열린 창이면 접속 목록이 오래됐을 수 있다.
        await vm.InitializeAsync(ct).ConfigureAwait(true);
        return await RunAsync(vm, request).ConfigureAwait(true);
    }

    /// <summary>창 모델을 채우고 비교한다(시험은 이 길을 바로 부른다).</summary>
    internal static async Task<DataCompareOutcome> RunAsync(DataCompareViewModel vm, DataCompareRequest request)
    {
        if (vm.IsBusy)
        {
            return Failed(OpenWithText.L(OpenWithText.DataCompareBusy));
        }

        if (!Fill(vm, request))
        {
            return Failed(OpenWithText.L(OpenWithText.DataCompareNoConnection));
        }

        await vm.CompareAsync().ConfigureAwait(true);
        if (vm.StatusIsError || vm.LastResult is not { } result)
        {
            return Failed(vm.StatusText);
        }

        var differ = result.OnlyInSource.Count + result.OnlyInTarget.Count + result.Changed.Count;
        var opened = differ > 0 && vm.OpenScript();
        return new DataCompareOutcome(result.SourceRows, result.TargetRows, result.Same, result.OnlyInSource.Count, result.OnlyInTarget.Count, result.Changed.Count, opened);
    }

    /// <summary>원본·대상 접속과 표·조건·키·스크립트 갈래를 창 모델에 넣는다. 접속이 목록에 없으면 false.</summary>
    internal static bool Fill(DataCompareViewModel vm, DataCompareRequest request)
    {
        var source = vm.Connections.FirstOrDefault(c => c.Profile.Id == request.SourceProfile.Id);
        var target = vm.Connections.FirstOrDefault(c => c.Profile.Id == request.TargetProfile.Id);
        if (source is null || target is null)
        {
            return false;
        }

        vm.SourceConnection = source;
        vm.TargetConnection = target;
        vm.SourceOwner = request.SourceTable.Owner;
        vm.SourceTable = request.SourceTable.Name;
        vm.TargetOwner = request.TargetTable.Owner;
        vm.TargetTable = request.TargetTable.Name;
        vm.SourceWhere = request.Where ?? string.Empty;
        vm.TargetWhere = request.Where ?? string.Empty;
        vm.KeyColumns = string.Join(", ", request.Keys);
        vm.IncludeInsert = true;
        vm.IncludeUpdate = true;
        vm.IncludeDelete = request.DeleteExtra;
        return true;
    }

    private static DataCompareOutcome Failed(string why) => new(0, 0, 0, 0, 0, 0, false, why);
}
