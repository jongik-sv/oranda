using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.Execution;
using Oranda.App.Features.SqlEditor;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Connection;
using Oranda.Core.Transfer;

namespace Oranda.App.Features.Ai.Assistant.Run;

/// <summary>
/// 앱 안 대화의 <c>export_result</c>(사용자 결정 2026-12-21): 저장하지 않는다. 대화의 접속 탭이면 대화에 「저장…」 카드를 넣고 <c>needs_user</c> 를 바로 돌려준다.
/// 저장 경로는 늘 사람이 고른다: 누르면 운영체제 저장 대화상자를 열고, 고른 경로로 외부 연결의 <see cref="ExportResultHandler"/> 와 같은 길
/// (서버에서 다시 읽기·문장 가드·임시 파일 뒤 바꿔 넣기)로 쓴다. 행은 AI 에게 가지 않는다.
/// <list type="bullet">
/// <item>카드를 만들 때 결과가 없어도 된다(같은 차례의 「실행」 카드를 아직 누르지 않았다). 누를 때 결과가 없으면 까닭을 보이고 단추를 남긴다.</item>
/// <item>사람이 대화상자에서 이미 있는 파일을 바꾸겠다고 했으면 그 파일을 옆으로 옮겨 두고 쓴 뒤 지운다(실패하면 되돌린다).</item>
/// </list>
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class ExportResultCardHandler(AssistantCardHost cards, IServiceProvider services) : IAssistantToolHandler
{
    private readonly AssistantCardHost _cards = cards ?? throw new ArgumentNullException(nameof(cards));

    public string ToolName => AppToolNames.ExportResult;

    /// <summary>사람이 경로를 고른 뒤 부르는 내보내기 처리자(시험이 부품을 바꾼다).</summary>
    internal ExportResultHandler Exporter { get; set; } = new(services);

    internal IAssistantSavePicker Picker { get; set; } = AvaloniaAssistantSavePicker.Instance;

    internal SqlEditorHost? Host { get; set; }

    internal Func<Guid, CancellationToken, Task<ConnectionProfile?>> Profiles { get; set; } = (id, ct) => AssistantRunScopes.ProfileAsync(services, id, ct);

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct) => AppToolOutputs.Guard(async () =>
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var args = invocation.Arguments;
        var tabId = AppToolArgs.Text(args, AppFields.Tab);
        var format = AppToolArgs.RequiredText(args, AppFields.Format).Trim().ToLowerInvariant();
        if (!AppToolValues.ExportFormats.All.Contains(format))
        {
            throw new AppToolArgumentException(AppFields.Format, "must be xlsx, csv or sql");
        }

        AppToolArgs.Number(args, AppFields.Index, -1, 0); // 틀린 값은 지금 알린다(누를 때가 아니라)
        var all = AppToolArgs.Flag(args, AppFields.All, false);
        var runId = invocation.Session.RunId;
        var (scope, info) = await AssistantRunTargets.ScopeAsync(_cards.Runs, runId, Profiles, ct).ConfigureAwait(false);
        var passed = (JsonObject)args.DeepClone();
        return await ExternalRunSupport.OnUiAsync(() => Task.FromResult(Offer(runId, scope, info, tabId, format, all, passed))).ConfigureAwait(false);
    });

    private AgentToolOutput Offer(string runId, AssistantRunScope scope, AssistantRunInfo? info, string? tabId, string format, bool all, JsonObject args)
    {
        var target = AssistantRunTargets.Resolve(Host ?? SqlEditorHost.Current, scope, tabId);
        if (target.Denial is { } denied)
        {
            return denied;
        }

        var tab = target.Tab!;
        var card = new AssistantActionCard(
            ChatExportText.Title(FormatOf(format)),
            tab.Title,
            all ? AssistantRunText.L(AssistantRunText.SaveAll) : null,
            AssistantRunText.L(AssistantRunText.SaveNote),
            AssistantRunText.L(AssistantRunText.Save),
            ct => PressAsync(runId, info!, tab.TabId, format, all, args, ct),
            AssistantRunText.L(AssistantRunText.SaveDismissed))
        {
            Request = (ToolName, tab.TabId, format, all, args.ToJsonString()),
        };

        return _cards.TryAdd(runId, card)
            ? AssistantRunTargets.NeedsUser(tab, "save")
            : AppToolOutputs.Deny(AgentErrorCodes.ToolFailed, AssistantRunMessages.NoChat);
    }

    /// <summary>「저장…」: 탭·접속·결과를 다시 보고, 사람이 고른 경로로 쓴다.</summary>
    private async Task<AssistantActionResult> PressAsync(string runId, AssistantRunInfo info, Guid tabId, string format, bool all, JsonObject args, CancellationToken ct)
    {
        var scope = await AssistantRunTargets.ReloadAsync(runId, info, Profiles, ct).ConfigureAwait(true);
        var target = AssistantRunTargets.Resolve(Host ?? SqlEditorHost.Current, scope, tabId.ToString());
        if (target.Denial is { } denied)
        {
            return RunTabCardHandler.Describe(denied);
        }

        var tab = target.Tab!;
        if ((tab.ResultPane as ResultTabsViewModel)?.Tabs.Any(t => t.Pane?.Model is not null) != true)
        {
            return new(AssistantRunText.L(AssistantRunText.NoResultYet), false);
        }

        var folder = all && format == AppToolValues.ExportFormats.Csv;
        var path = folder
            ? await Picker.PickFolderAsync(ct).ConfigureAwait(true)
            : await Picker.PickFileAsync(AvaloniaAssistantSavePicker.SuggestedName(tab.Title, format), format, ct).ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path))
        {
            return new(string.Empty, false); // 대화상자를 닫았다: 아무 일도 없고 다시 누를 수 있다
        }

        var call = (JsonObject)args.DeepClone();
        call[AppFields.Tab] = tabId.ToString();
        call[AppFields.Out] = path;
        var output = await WriteReplacingAsync(path, folder, () => Exporter.ExecuteAsync(AssistantRunTargets.HumanCall(scope, target.Connection!, call), ct).AsTask()).ConfigureAwait(true);
        return Describe(output, path);
    }

    /// <summary>
    /// 사람이 대화상자에서 바꾸기로 한 파일: 옆 이름으로 옮겨 두고 쓴 뒤 지운다. 쓰지 못했으면 되돌린다(처리자는 있는 파일을 덮지 않는다).
    /// </summary>
    internal static async Task<AgentToolOutput> WriteReplacingAsync(string path, bool folder, Func<Task<AgentToolOutput>> write)
    {
        if (folder || !File.Exists(path))
        {
            return await write().ConfigureAwait(true);
        }

        var aside = Path.Combine(Path.GetDirectoryName(path)!, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".old");
        File.Move(path, aside);
        AgentToolOutput output;
        try
        {
            output = await write().ConfigureAwait(true);
        }
        catch
        {
            Restore(aside, path);
            throw;
        }

        if (output.IsError)
        {
            Restore(aside, path);
        }
        else
        {
            File.Delete(aside);
        }

        return output;
    }

    private static void Restore(string aside, string path)
    {
        if (!File.Exists(path))
        {
            File.Move(aside, path);
        }
    }

    /// <summary>내보내기 처리자의 결과를 카드 알림으로.</summary>
    internal static AssistantActionResult Describe(AgentToolOutput output, string path)
    {
        if (output.IsError)
        {
            return output.ErrorCode switch
            {
                AgentErrorCodes.NoResult => new(AssistantRunText.L(AssistantRunText.NoResultYet), false),
                AgentErrorCodes.FileExists => new(AssistantRunText.L(AssistantRunText.FileTaken), false),
                AgentErrorCodes.PathInvalid => new(AssistantRunText.L(AssistantRunText.BadPath), false),
                AgentErrorCodes.TableRequired => new(AssistantRunText.L(AssistantRunText.TableRequired), true),
                _ => RunTabCardHandler.Describe(output),
            };
        }

        var result = output.Result;
        var rows = result?["rows"] is JsonValue r && r.TryGetValue<long>(out var n) ? n : output.RowCount ?? 0;
        return (result?["status"] as JsonValue)?.GetValue<string>() == AppToolValues.ExportStatus.Written
            ? new(AssistantRunText.F(AssistantRunText.Saved, rows, Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))), true)
            : new(AssistantRunText.L(AssistantRunText.SaveCanceled), false);
    }

    /// <summary>도구 형식 → 카드 제목의 형식.</summary>
    private static TransferFormat FormatOf(string format) => format switch
    {
        AppToolValues.ExportFormats.Xlsx => TransferFormat.Xlsx,
        AppToolValues.ExportFormats.Sql => TransferFormat.Insert,
        _ => TransferFormat.Csv,
    };
}
