using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Manual;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Rollback;
using Oranda.Core.Settings;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Ai.Assistant.Search;

/// <summary>
/// <c>search_oranda</c>(설계 2026-12-16 ai-menu-help §3): 메뉴 명령·설정·매뉴얼 절을 한 번에 찾아, 앞의 것부터 지금 상태와 함께 준다.
/// 지금 쓸 수 없는 명령·바꿀 수 없는 설정은 빼지 않고 <c>disabled_reason</c> 을 붙인다: 빼면 AI 가 그런 기능이 없다고 답한다.
/// 까닭·이름·값은 화면 언어다(AI 가 사용자에게 그대로 옮긴다). 설명(<c>what</c>·<c>when</c>)은 한국어뿐이다.
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class SearchOrandaHandler : IAssistantToolHandler
{
    /// <summary>세 목록을 합친 결과의 최대 글자 수. 넘으면 세 목록을 똑같이 한 줄씩 줄인다.</summary>
    internal const int MaxResultChars = 20_000;

    private const int DefaultLimit = 8;
    private const int MaxLimit = 10;

    /// <summary>관문과 같은 꼴로 센다: 한글을 여섯 글자짜리 표기로 바꾸지 않는다.</summary>
    internal static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IServiceProvider _services;
    private readonly AssistantSettingWriter _writer;

    // 기능을 켜고 끄면 레지스트리가 목록을 새로 만든다. 같은 목록이면 앞의 색인을 쓴다.
    // 동시에 부르면 두 번 만들 수는 있어도, 참조 하나로 바꾸므로 짝이 안 맞는 색인은 보이지 않는다.
    private Built? _built;

    public SearchOrandaHandler(IServiceProvider services, SettingsService settings)
    {
        _services = services;
        _writer = new AssistantSettingWriter(
            settings,
            () => SettingsWindowOpen(),
            () => (services.GetService(typeof(IRollbackStore)) as IRollbackStore)?.CanStoreScripts ?? false,
            static _ => { }); // 읽기만 한다
    }

    public string ToolName => AssistantToolNames.SearchOranda;

    /// <summary>본문을 UI 스레드로 넘긴다(시험 = 바로). 문맥 키·앞에 있는 문서·설정 창은 UI 상태다.</summary>
    internal Func<Func<AgentToolOutput>, Task<AgentToolOutput>> OnUiThread { get; init; } = static body =>
        Application.Current is null || Dispatcher.UIThread.CheckAccess() ? Task.FromResult(body()) : Dispatcher.UIThread.InvokeAsync(body).GetTask();

    /// <summary>설정 창이 열려 있는가(시험이 바꾼다).</summary>
    internal Func<bool> SettingsWindowOpen { get; init; } = static () => SettingsWindow.Current is not null;

    public ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return AppToolOutputs.Guard(async () =>
        {
            var query = AppToolArgs.RequiredText(invocation.Arguments, AssistantFields.Query);
            var limit = AppToolArgs.Number(invocation.Arguments, AssistantFields.Limit, DefaultLimit, 1, MaxLimit);

            // 색인 만들기와 찾기는 화면을 만지지 않으므로 부른 스레드에서 한다.
            var commands = Catalog().Commands(query, limit);
            var settings = AssistantCatalog.Settings(query, limit);
            var manual = AssistantCatalog.Manual(query, limit);
            ct.ThrowIfCancellationRequested();
            return await OnUiThread(() => AgentToolOutput.Ok(Result(commands, settings, manual))).ConfigureAwait(false);
        });
    }

    private AssistantCatalog Catalog()
    {
        var commands = (_services.GetService(typeof(ICommandRegistry)) as ICommandRegistry)?.Commands ?? [];
        var panels = (_services.GetService(typeof(IToolPanelRegistry)) as IToolPanelRegistry)?.Panels ?? [];
        if (_built is { } built && ReferenceEquals(built.Commands, commands) && ReferenceEquals(built.Panels, panels))
        {
            return built.Catalog;
        }

        var catalog = new AssistantCatalog(commands, AssistantToolWindows.All(_services));
        _built = new Built(commands, panels, catalog);
        return catalog;
    }

    private JsonObject Result(IReadOnlyList<CatalogCommand> commands, IReadOnlyList<SettingEntry> settings, IReadOnlyList<ManualSection> manual)
    {
        var menu = AssistantMenuCommands.From(_services);
        var commandLines = commands.Select(c => menu?.Find(c.Id) is { } item ? Line(menu, item, c.Help) : null).OfType<JsonObject>().ToList();
        var settingLines = settings.Select(Line).ToList();
        var manualLines = manual.Select(Line).ToList();

        return Fit(commandLines, settingLines, manualLines, MaxResultChars);
    }

    /// <summary>세 목록을 한 결과로. <paramref name="maxChars"/> 를 넘으면 세 목록의 뒤를 똑같이 줄인다(맨 앞 한 줄씩은 남긴다).</summary>
    internal static JsonObject Fit(List<JsonObject> commands, List<JsonObject> settings, List<JsonObject> manual, int maxChars)
    {
        var count = Math.Max(commands.Count, Math.Max(settings.Count, manual.Count));
        var result = Lists();
        while (count > 1 && result.ToJsonString(Json).Length > maxChars)
        {
            count--;
            result = Lists();
        }

        if (count == 0)
        {
            result["note"] = "Nothing in Oranda matches. Search again with other Korean menu words; if that finds nothing either, say that you did not find it.";
        }

        return result;

        JsonObject Lists() => new()
        {
            ["commands"] = First(commands, count),
            ["settings"] = First(settings, count),
            ["manual"] = First(manual, count),
        };
    }

    private static JsonArray First(List<JsonObject> lines, int count) => new([.. lines.Take(count).Select(l => l.DeepClone())]);

    private static JsonObject Line(AssistantMenuCommands menu, AssistantMenuItem item, CommandHelp? help)
    {
        var line = new JsonObject { ["id"] = item.Id, ["title"] = item.Title };
        Put(line, "menu_path", item.MenuPath);
        Put(line, "shortcut", menu.Shortcut(item));
        Put(line, "what", help?.What);
        Put(line, "when", help?.When);
        line["grade"] = AssistantCommandGrades.ToWire(item.Grade);

        // run_menu_command 가 실행 직전에 보는 것과 같은 판단이고 같은 말이다: 앞 화면 규칙의 까닭은 영어(reason: 키), 다른 까닭은 화면 언어.
        var reason = menu.WhyNotUsable(item);
        line["enabled"] = reason is null;
        Put(line, "disabled_reason", menu.ForAgent(item, reason)?.Explain(tabArgument: false) ?? reason);
        Put(line, AssistantFields.State, menu.State(item));
        if (help is not null && ManualLibrary.FindSection(help.Page, help.Section) is { } section)
        {
            line["manual"] = Line(section);
        }

        return line;
    }

    private JsonObject Line(SettingEntry entry)
    {
        var line = new JsonObject
        {
            ["key"] = entry.Key,
            ["label"] = SettingText.Label(entry),
            ["tab"] = SettingText.Tab(entry),
            ["current"] = SettingText.Value(entry, _writer.Current(entry)),
            ["default"] = SettingText.Value(entry, entry.Get(new AppSettings())),
            ["allowed"] = Allowed(entry),
        };
        Put(line, "unit", entry.Unit);
        line["grade"] = entry.Grade == SettingGrade.Confirm ? "confirm" : "now";
        Put(line, "disabled_reason", (_writer.Blocked() ?? _writer.Unavailable(entry))?.Reason);
        if (ManualLibrary.FindSection(entry.Page, entry.Section) is { } section)
        {
            line["manual"] = Line(section);
        }

        return line;
    }

    /// <summary><c>change_setting</c> 의 <c>value</c> 로 그대로 쓸 수 있는 값. 고르는 값은 「값 = 화면 이름」.</summary>
    private static string Allowed(SettingEntry entry)
    {
        var values = entry.Kind switch
        {
            SettingKind.Toggle => "true, false",
            SettingKind.Choice => string.Join(", ", (entry.Choices ?? []).Select(c => c.Value + " = " + SettingText.Value(entry, c.Value))),
            SettingKind.Text => "name of a font installed on this PC",
            _ => SettingValueParser.RangeText(entry),
        };
        return entry.Nullable ? values + ", default" : values;
    }

    private static JsonObject Line(ManualSection section) => new()
    {
        ["page"] = section.Page,
        ["section"] = ManualLibrary.FindPage(section.Page) is { } page ? ManualLibrary.NameOf(page, section) : section.Heading,
        ["url"] = section.Url,
    };

    private static void Put(JsonObject line, string name, string? text)
    {
        if (!string.IsNullOrEmpty(text))
        {
            line[name] = text;
        }
    }

    private sealed record Built(IReadOnlyList<CommandDefinition> Commands, IReadOnlyList<ToolPanelDefinition> Panels, AssistantCatalog Catalog);
}
