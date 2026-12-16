using System.Diagnostics;
using Oranda.App.Features.Localization;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Settings;

namespace Oranda.App.Features.Ai.Assistant.Settings;

/// <summary>설정을 바꾸지 않은 까닭. 카드와 도구 결과가 같은 글을 쓴다.</summary>
/// <param name="Code">도구 오류 코드(<see cref="AgentErrorCodes"/>).</param>
/// <param name="ReasonKey">까닭 글의 리소스 키. 카드에 남는 글이라 언어가 바뀌면 다시 찾는다.</param>
/// <param name="Detail">저장 예외의 원문. 경로가 섞일 수 있어 사람(카드)과 로그에만 보이고 AI 에게는 보내지 않는다.</param>
/// <param name="Moved">지금 값이 부른 쪽이 본 값과 다르다.</param>
internal sealed record SettingRefusal(string Code, string ReasonKey, string? Detail = null, bool Moved = false)
{
    /// <summary>지금 화면 언어의 까닭.</summary>
    public string Reason => SettingText.Get(ReasonKey);
}

/// <summary>
/// 채팅이 설정 한 칸을 쓰는 길(설계 2026-12-16 ai-menu-help §3.4). 도구와 카드의 「바꾸기」·「되돌리기」가 같은 검사를 지난다.
/// 검사는 <see cref="SettingsService.UpdateAsync"/> 의 문 안에서 한다: 앞선 저장을 기다리는 사이 설정 창이 열리거나 값이 바뀌어도 덮지 않는다.
/// </summary>
/// <param name="settings">설정.</param>
/// <param name="windowOpen">설정 창이 열려 있는가. 창은 열 때의 값을 들고 있다가 「저장」에서 모두 다시 쓴다.</param>
/// <param name="canStoreScripts">원복 스크립트를 안전하게 둘 수 있는가(<c>IRollbackStore.CanStoreScripts</c>).</param>
/// <param name="saved">저장한 뒤 할 일(사건만으로 바로 맞지 않는 화면).</param>
internal sealed class AssistantSettingWriter(SettingsService settings, Func<bool> windowOpen, Func<bool> canStoreScripts, Action<SettingEntry> saved)
{
    /// <summary>문 안에서 멈춘다: 예외라서 설정도 파일도 그대로다.</summary>
    private sealed class RefusedException(SettingRefusal refusal) : Exception
    {
        public SettingRefusal Refusal { get; } = refusal;
    }

    public object? Current(SettingEntry entry) => entry.Get(settings.Current);

    /// <summary>지금은 어느 설정도 바꿀 수 없는 까닭. 없으면 null.</summary>
    public SettingRefusal? Blocked() =>
        windowOpen() ? new SettingRefusal(AgentErrorCodes.SettingsWindowOpen, "Ai.setting.refuse.windowOpen")
        : settings.IsReadOnly ? new SettingRefusal(AgentErrorCodes.SettingsReadOnly, "Ai.setting.refuse.readOnly")
        : null;

    /// <summary>설정 창이 이 칸을 흐리게 하는 조건이면 그 까닭(<c>SettingsWindow.axaml</c> 의 <c>IsEnabled</c> 와 같다). 없으면 null.</summary>
    public SettingRefusal? Unavailable(SettingEntry entry) => Unavailable(entry, settings.Current);

    /// <summary>
    /// 지금 값이 <paramref name="expected"/> 일 때만 <paramref name="value"/> 로 바꾸고 저장한다. 바꿨으면 null, 아니면 까닭(설정은 그대로다).
    /// UI 스레드에서 부르면 UI 스레드로 돌아온다.
    /// </summary>
    /// <param name="undo">되돌리기다: 처음 값으로 가는 길이라 흐려진 칸인지는 보지 않는다.</param>
    public async Task<SettingRefusal?> WriteAsync(SettingEntry entry, object? expected, object? value, bool undo)
    {
        try
        {
            await settings.UpdateAsync(s =>
            {
                if ((Blocked() ?? (undo ? null : Unavailable(entry, s))) is { } refusal)
                {
                    throw new RefusedException(refusal);
                }

                return Equals(entry.Get(s), expected)
                    ? entry.Set(s, value)
                    : throw new RefusedException(new SettingRefusal(
                        AgentErrorCodes.ToolFailed, undo ? "Ai.setting.card.undoMoved" : "Ai.setting.card.moved", Moved: true));
            }).ConfigureAwait(true);
        }
        catch (RefusedException ex)
        {
            return ex.Refusal;
        }
        catch (Exception ex)
        {
            return new SettingRefusal(AgentErrorCodes.ToolFailed, "Ai.setting.refuse.saveFailed", ex.Message);
        }

        try
        {
            saved(entry);
        }
        catch (Exception ex)
        {
            // 값은 이미 바뀌어 저장됐다: 실패로 돌려주면 카드에 「되돌리기」가 남지 않고 AI 도 바뀌지 않았다고 답한다.
            Trace.TraceError("설정 '{0}' 을(를) 저장한 뒤 화면을 맞추다 예외: {1}", entry.Key, ex);
        }

        return null;
    }

    private SettingRefusal? Unavailable(SettingEntry entry, AppSettings s)
    {
        var reason = entry.Key switch
        {
            "ui.uiScale" when s.Ui.PanelFontSize is not null => "Ai.setting.refuse.scaleReplaced",
            "rollback.scriptOnProduction" when !canStoreScripts() => "Shell.settings.rollback.noSecureStore",
            "grid.flashbackTrackRange" or "grid.flashbackTrackDays" when !s.Grid.FlashbackTrackEnabled => "Ai.setting.refuse.trackingOff",
            "grid.flashbackTrackDays" when s.Grid.FlashbackTrackRange == FlashbackTrackRange.All => "Ai.setting.refuse.trackingAll",
            _ => null,
        };
        return reason is null ? null : new SettingRefusal(AgentErrorCodes.NotAllowed, reason);
    }
}

/// <summary>설정 카드·도구 결과의 글. 부를 때의 화면 언어로 찾는다(언어를 바꾸는 카드도 바꾼 뒤의 언어로 보인다).</summary>
internal static class SettingText
{
    public static string Get(string key) => StringCatalog.Get(LiteralTranslator.Language, key) ?? key;

    public static string Label(SettingEntry entry) => entry.LabelKey is { } key ? Get(key) : entry.Label;

    public static string Tab(SettingEntry entry) => entry.TabKey is { } key ? Get(key) : entry.Tab;

    /// <summary>「탭 · 항목」. 「보관 기간」처럼 탭을 모르면 무엇인지 알 수 없는 이름이 있다.</summary>
    public static string Item(SettingEntry entry) => Tab(entry) + " · " + Label(entry);

    public static string Value(SettingEntry entry, object? value) => SettingValueParser.Show(entry, value, LiteralTranslator.Language);

    /// <summary>언제 쓰이는지. 저장하면 바로 쓰이는 항목은 빈 글.</summary>
    public static string Applies(SettingEntry entry) => entry.AppliesKey is { } key ? Get(key) : string.Empty;

    /// <summary><paramref name="from"/> 에서 <paramref name="to"/> 로 낮추면 지금 있는 기록이 지워지는 항목이면 그 경고, 아니면 빈 글.</summary>
    public static string LowerWarning(SettingEntry entry, object? from, object? to) =>
        entry.LowerWarningKey is { } key && from is not null && to is not null
            && Convert.ToDecimal(to, System.Globalization.CultureInfo.InvariantCulture) < Convert.ToDecimal(from, System.Globalization.CultureInfo.InvariantCulture)
            ? Get(key)
            : string.Empty;
}
