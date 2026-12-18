using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.External.Commands;

/// <summary>
/// <c>run_command</c> 띠 글과 에이전트에게 돌려주는 거부 글. 띠 글은 지금 화면 언어(영어면 영어, 아니면 한국어),
/// 거부 글은 다른 외부 도구처럼 영어다(에이전트가 읽는다).
/// </summary>
internal static class CommandsText
{
    private static bool IsEnglish => UiText.Current?.Language == "en";

    private static string T(string ko, string en) => IsEnglish ? en : ko;

    public static string DefaultClient => T("외부 에이전트", "External agent");

    public static string ConfirmHeadline(string client) => T($"{client} 가 명령 실행을 요청했습니다", $"{client} asks to run a command");

    /// <param name="target">명령이 쓰일 대상(끊을 접속 등). 대상이 하나뿐인 명령이면 null.</param>
    public static string ConfirmDetail(string title, string id, string? target = null) => target is null
        ? T($"「{title}」 ({id}) — 받아들이면 바로 실행합니다", $"\"{title}\" ({id}) — accepting runs it now")
        : T($"「{title}」 ({id}) · 대상: {target} — 받아들이면 바로 실행합니다", $"\"{title}\" ({id}) · target: {target} — accepting runs it now");

    public const string NotFound = "No such command. Use list_commands for ids.";

    public const string Denied = "This command is refused for agents (grade deny). Use the matching tool instead (propose_edit, run_tab, tune_start), or ask the user.";

    public const string Disabled = "The command is not available right now (its menu item is greyed out). Check enabled in list_commands.";

    /// <summary>
    /// 앞에 보이는 것에 쓸 수 없는 명령. 화면 언어와 상관없이 영어다: 까닭 키(<c>reason: …</c>)와 영어 문장, 탭 이름 없이 종류로.
    /// 관문이 오류 글을 300자에서 자르므로 필요한 종류가 셋인 명령도 그 안에 들게 짧게 쓴다.
    /// </summary>
    public static string NotInFront(FrontRefusal why)
    {
        ArgumentNullException.ThrowIfNull(why);
        var what = why.Key switch
        {
            FrontRefusal.NotOpenKey => $"no {why.Need} is open. Ask the user to open one.",
            FrontRefusal.NoVisibleResultKey => $"the {why.Front ?? why.Need} in front shows no query result. Run a query or select a result tab first.",
            _ => $"the {why.Need} is not in front ({(why.Front is { } front ? "the " + front : "something else")} is)."
                + (why.SqlTab ? " Pass tab to bring a SQL tab forward first, or ask the user to bring the right screen forward." : " Ask the user to bring it forward."),
        };
        return "Not run: the command works only on what is in front in the app, and " + what + " (reason: " + why.Key + ")";
    }

    public const string OutsideGrant = "The tab's connection is not in this external connection's grant. Use a tab on an allowed connection (list_connections).";

    public const string ProductionReadRefused = "This command reads data on a production connection, which this grant does not allow to run statements.";

    public const string NoTabForConfirm = "This command needs the user's confirmation on a SQL tab's agent bar. Open a SQL tab or give tab.";

    public const string NotAvailable = "Commands are not available (the app shell is not ready).";

    /// <summary>앱이 하지 않았다. <paramref name="reason"/> 은 영어로 바꾼 까닭.</summary>
    public static string NotRunBecause(string reason) => "Not run: " + reason + " Do not say it was done.";

    /// <summary>실행했지만 실패했다. 오류 글은 화면에만 있다.</summary>
    public static string FailedBecause(string? reason) =>
        "The command ran but failed: " + (reason ?? "the Oranda window shows the error.") + " Do not say it was done.";

    /// <summary>앱이 남긴 까닭이 문구 표에 없다(객체 이름·DB 오류가 섞였을 수 있어 그대로 보내지 않는다).</summary>
    public const string UnlistedReason = "The app did not do it. The Oranda window shows why.";

    public const string TargetChanged = "Not run: the connection named on the confirmation bar changed before the user accepted. Nothing was disconnected; run the command again.";
}
