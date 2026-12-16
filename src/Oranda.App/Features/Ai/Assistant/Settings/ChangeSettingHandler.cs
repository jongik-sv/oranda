using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Threading;
using Oranda.App.Features.Localization;
using Oranda.App.Features.Update;
using Oranda.App.Shell;
using Oranda.App.Shell.Appearance;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Composition;
using Oranda.Core.Rollback;

namespace Oranda.App.Features.Ai.Assistant.Settings;

/// <summary>
/// <c>change_setting</c>(설계 2026-12-16 ai-menu-help §3.4): 등록표(<see cref="SettingCatalog"/>)의 설정 하나를 바꾼다.
/// 순서: 키 → 설정 창 열림 → 읽기 전용 → 값 → 설정 창이 흐리게 하는 칸 → 같은 값 → 등급. 「바로」는 카드를 먼저 넣고 바꾸며(되돌릴 길 없이 바꾸지 않는다),
/// 「확인」은 카드만 넣고 <c>needs_user</c> 를 바로 돌려준다.
/// 결과의 글(이름·값·언제 적용되나·경고)과 거부 까닭은 화면 언어다 — AI 가 사용자에게 그대로 옮긴다.
/// </summary>
[OrandaService(typeof(IAssistantToolHandler))]
internal sealed class ChangeSettingHandler : IAssistantToolHandler
{
    private const int AuditTextMaxChars = 100;

    private readonly SettingsService _settings;
    private readonly AssistantCardHost _cards;
    private readonly IShellText? _text;
    private readonly AssistantSettingWriter _writer;

    // 대화에 있는 카드. 약하게만 쥔다: 닫힌 대화의 카드를 붙잡지 않는다. UI 스레드에서만 쓴다.
    private readonly List<WeakReference<AssistantSettingCard>> _shown = [];

    public ChangeSettingHandler(SettingsService settings, AssistantCardHost cards, IServiceProvider services)
    {
        _settings = settings;
        _cards = cards;
        _text = services.GetService(typeof(IShellText)) as IShellText;
        if (_text is not null)
        {
            _text.LanguageChanged += (_, _) => RereadCards(); // 채팅이 바꿨든 설정 창이 바꿨든 같은 사건이다
        }

        _writer = new AssistantSettingWriter(
            settings,
            () => SettingsWindowOpen(),
            () => (services.GetService(typeof(IRollbackStore)) as IRollbackStore)?.CanStoreScripts ?? false,
            OnSaved);
    }

    public string ToolName => AssistantToolNames.ChangeSetting;

    /// <summary>본문을 UI 스레드로 넘긴다(시험 = 바로). 카드와 설정 창은 UI 스레드 것이다.</summary>
    internal Func<Func<Task<AgentToolOutput>>, Task<AgentToolOutput>> OnUiThread { get; init; } = static body =>
        Application.Current is null || Dispatcher.UIThread.CheckAccess() ? body() : Dispatcher.UIThread.InvokeAsync(body);

    /// <summary>설정 창이 열려 있는가(시험이 바꾼다).</summary>
    internal Func<bool> SettingsWindowOpen { get; init; } = static () => SettingsWindow.Current is not null;

    /// <summary>업데이트 표시를 새 설정에 맞춘다(시험이 바꾼다).</summary>
    internal Action RefreshUpdate { get; init; } = static () => UpdateService.Current?.RefreshSettings();

    /// <summary>이 PC 에 깔린 글꼴 이름(시험이 바꾼다). 설정 창의 글꼴 칸과 같은 목록이다.</summary>
    internal Func<IEnumerable<string>> InstalledFonts { get; init; } = SystemFontNames.Get;

    public async ValueTask<AgentToolOutput> ExecuteAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return await OnUiThread(() => HandleAsync(invocation, ct)).ConfigureAwait(false);
    }

    private async Task<AgentToolOutput> HandleAsync(AssistantToolInvocation invocation, CancellationToken ct)
    {
        if (SettingCatalog.Find(Argument(invocation, AssistantFields.Key)?.Trim() ?? string.Empty) is not { } entry)
        {
            return AgentToolOutput.Error(
                AgentErrorCodes.SettingNotFound,
                "The chat cannot change a setting with this key. Use a key that search_oranda returned; the user changes every other setting in the settings window.");
        }

        if (_writer.Blocked() is { } blocked)
        {
            return Refuse(blocked);
        }

        if (Argument(invocation, AssistantFields.Value) is not { } text)
        {
            return AgentToolOutput.Error(AgentErrorCodes.InvalidArguments, "value is required."); // 빠진 값을 「기본」으로 읽지 않는다
        }

        if (!SettingValueParser.TryParse(entry, text, out var value, out var error, InstalledFonts))
        {
            return AgentToolOutput.Error(AgentErrorCodes.InvalidValue, error);
        }

        // 「이미 그 값」보다 먼저 본다: 원복 스크립트는 켜져 있어도 저장소가 없으면 만들지 못한다.
        if (_writer.Unavailable(entry) is { } unavailable)
        {
            return Refuse(unavailable);
        }

        var old = _writer.Current(entry);
        if (Equals(old, value))
        {
            return Accepted(AssistantStatus.Unchanged, Result(AssistantStatus.Unchanged, entry, old, value), entry, old, value);
        }

        ct.ThrowIfCancellationRequested();
        var card = new AssistantSettingCard(_writer, entry, old, value);
        if (!_cards.TryAdd(invocation.Session.RunId, card))
        {
            return AgentToolOutput.Error(AgentErrorCodes.ToolFailed, SettingText.Get("Ai.setting.refuse.noChat"));
        }

        _shown.RemoveAll(static reference => !reference.TryGetTarget(out _));
        _shown.Add(new WeakReference<AssistantSettingCard>(card));
        if (entry.Grade == SettingGrade.Confirm)
        {
            var pending = Result(AssistantStatus.NeedsUser, entry, old, value);
            pending["message"] = SettingText.Get("Ai.setting.card.needsUser");
            Put(pending, "applies", SettingText.Applies(entry));
            Put(pending, "warning", card.Warning);
            return Accepted(AssistantStatus.NeedsUser, pending, entry, old, value);
        }

        // 카드가 보인 뒤에는 「멈춤」을 눌러도 저장을 끝낸다: 카드가 말하는 것과 설정이 어긋나지 않게.
        if (await card.ChangeAsync().ConfigureAwait(true) is { } refusal)
        {
            return Refuse(refusal);
        }

        var changed = Result(AssistantStatus.Changed, entry, old, value);
        Put(changed, "applies", SettingText.Applies(entry));
        return Accepted(AssistantStatus.Changed, changed, entry, old, value);
    }

    private void RereadCards() => _shown.RemoveAll(reference =>
    {
        if (!reference.TryGetTarget(out var card))
        {
            return true;
        }

        card.RereadTexts();
        return false;
    });

    /// <summary>저장소의 사건만으로 바로 맞지 않는 화면을 맞춘다(UI 스레드).</summary>
    private void OnSaved(SettingEntry entry)
    {
        if (entry.Key.StartsWith("update.", StringComparison.Ordinal))
        {
            RefreshUpdate(); // 저장소는 update 섹션에 사건을 내지 않는다(설정 창도 저장한 뒤 직접 부른다)
        }
        else if (entry.Key == "ui.language")
        {
            // 셸은 사건을 받아 다음 차례에 언어를 바꾼다. 카드와 도구 결과가 앞의 언어로 남지 않게 여기서 같은 값으로 먼저 바꾼다.
            _text?.SetLanguage(UiLanguage.Resolve(_settings.Current.Ui.Language));
        }
    }

    /// <summary>인자의 글. 모델이 스키마와 달리 숫자·참거짓으로 보내면 그 글자로 읽는다. 없으면 null.</summary>
    private static string? Argument(AssistantToolInvocation invocation, string name) =>
        invocation.Arguments[name] is not { } node ? null
        : node is JsonValue value && value.TryGetValue<string>(out var text) ? text
        : node.ToJsonString();

    private static JsonObject Result(string status, SettingEntry entry, object? old, object? value) => new()
    {
        ["status"] = status,
        ["key"] = entry.Key,
        ["label"] = SettingText.Label(entry),
        ["old"] = SettingText.Value(entry, old),
        ["new"] = SettingText.Value(entry, value),
    };

    /// <summary>
    /// 받아들인 값의 결과. 관문은 <c>value</c> 인자를 길이로만 감사에 적으므로(대화에 친 비밀이 섞일 수 있다) 무엇이 무엇으로 바뀌는지는 여기서 남긴다.
    /// 거부한 값의 원문은 메모에도 로그 상세에도 오류 글에도 넣지 않는다.
    /// </summary>
    private static AgentToolOutput Accepted(string status, JsonObject json, SettingEntry entry, object? old, object? value) =>
        AgentToolOutput.Ok(json) with { AuditNote = $"status={status},key={entry.Key},old={AuditValue(old)},new={AuditValue(value)}" };

    // 화면 언어와 관계없이 저장되는 값으로 적는다. 설정 창의 글꼴 칸은 아무 글이나 받으므로, 전 값이 메모의 칸이나 줄을 흉내 내지 못하게 따옴표로 싸고 자른다.
    private static string AuditValue(object? value) => value switch
    {
        null => "default",
        bool flag => flag ? "true" : "false",
        string text => Quote(text),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static string Quote(string text)
    {
        var line = string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c == '"' ? '\'' : c));
        return "\"" + (line.Length > AuditTextMaxChars ? line[..AuditTextMaxChars] + "…" : line) + "\"";
    }

    private static void Put(JsonObject json, string name, string text)
    {
        if (text.Length > 0)
        {
            json[name] = text;
        }
    }

    private static AgentToolOutput Refuse(SettingRefusal refusal) =>
        AgentToolOutput.Error(refusal.Code, refusal.Reason) with { LogDetail = refusal.Detail };
}
