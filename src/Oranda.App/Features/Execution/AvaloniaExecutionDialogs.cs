using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.Localization;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Appearance;
using Oranda.App.Shell.Controls;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Rollback;

namespace Oranda.App.Features.Execution;

/// <summary>
/// <see cref="IExecutionDialogs"/> 의 Avalonia 구현. XAML 없이 코드로 만든다(작고 이 Task 안에서만 쓴다).
/// 모든 대화상자는 UI 스레드에서 열린다. 기본 단추는 「취소」다(Enter 로 바로 실행되지 않는다, ui-shell.md 4.3).
/// 예외: 실행 확인의 이름 재입력 칸에서 친 Enter 는 이름이 맞을 때만 실행하고, 틀리면 창을 둔다(취소하지 않는다).
/// </summary>
public sealed class AvaloniaExecutionDialogs : IExecutionDialogs
{
    private static readonly FontFamily Mono = MonoFonts.Code;

    private readonly Func<Window?>? _owner;

    public AvaloniaExecutionDialogs(Func<Window?>? owner = null)
    {
        _owner = owner;
    }

    private Window? Owner
        => _owner?.Invoke() ?? DialogShell.MainWindow;

    public async Task<bool> ConfirmAsync(ConfirmRequest request, CancellationToken ct)
        => (await OnUi(() => ConfirmCoreAsync(new ConfirmDialogModel(request))).ConfigureAwait(false)).Proceed;

    public Task<ConfirmAnswer> ConfirmChangeAsync(ConfirmRequest request, CancellationToken ct)
        => OnUi(() => ConfirmCoreAsync(new ConfirmDialogModel(request)));

    public Task<bool> ConfirmIncompleteCommitAsync(string message, CancellationToken ct)
        => OnUi(() => IncompleteCommitCoreAsync(message));

    public Task<IReadOnlyDictionary<string, string>?> AskSubstitutionsAsync(
        IReadOnlyList<string> names, IReadOnlyDictionary<string, string> last, CancellationToken ct)
        => OnUi(() => SubstitutionsCoreAsync(names, last));

    public Task<ScriptErrorAction> AskScriptErrorAsync(SqlStatement stmt, DbError failure, CancellationToken ct)
        => OnUi(() => ScriptErrorCoreAsync(stmt, failure));

    public Task<UncommittedChoice> AskUncommittedAsync(CancellationToken ct)
        => OnUi(() => UncommittedCoreAsync(null));

    public Task<UncommittedChoice> AskUncommittedAsync(string subject, CancellationToken ct)
        => OnUi(() => UncommittedCoreAsync(subject));

    public Task<UncommittedChoice> AskConnectionUncommittedAsync(string connection, CancellationToken ct)
        => OnUi(() => UncommittedCoreAsync(null, connection));

    public Task<UncommittedChoice> AskSwitchUncommittedAsync(string connection, CancellationToken ct)
        => OnUi(() => UncommittedCoreAsync(null, connection, keep: true));

    public Task<MissingConnectionChoice> AskMissingConnectionAsync(string profile, string? current, CancellationToken ct)
        => OnUi(() => MissingConnectionCoreAsync(profile, current));

    public Task<bool> ConfirmSharedTransactionAsync(string connection, IReadOnlyList<string> workspaces, bool commit, CancellationToken ct)
        => OnUi(() => SharedTransactionCoreAsync(connection, workspaces, commit));

    public Task<bool> ConfirmCancelRunningAsync(IReadOnlyList<string> connections, bool uncommitted, TimeSpan wait, CancellationToken ct)
        => OnUi(() => TwoChoiceCoreAsync(CreateCancelRunningDialog(connections, uncommitted, wait)));

    public Task<bool> ConfirmCloseWithoutCommitAsync(string connection, TimeSpan limit, CancellationToken ct)
        => OnUi(() => TwoChoiceCoreAsync(CreateCloseWithoutCommitDialog(connection, limit)));

    public Task<bool> PreviewDmlAsync(string text, CancellationToken ct)
        => OnUi(() => PreviewCoreAsync(text, commit: false));

    public Task<bool> PreviewDmlAsync(string text, bool commit, CancellationToken ct)
        => OnUi(() => PreviewCoreAsync(text, commit));

    private static Task<T> OnUi<T>(Func<Task<T>> body)
        => Dispatcher.UIThread.CheckAccess() ? body() : Dispatcher.UIThread.InvokeAsync(body);

    // ---- 확인 ------------------------------------------------------------------------------

    private async Task<ConfirmAnswer> ConfirmCoreAsync(ConfirmDialogModel model)
    {
        var (dialog, answer) = CreateConfirmDialog(model);
        await ShowAsync(dialog).ConfigureAwait(true);
        return answer();
    }

    /// <summary>실행 확인 창을 만든다(띄우지는 않는다). 닫힌 뒤 두 번째 값이 답을 준다. 매뉴얼 그림 시험도 이것으로 그린다.</summary>
    internal static (Window Dialog, Func<ConfirmAnswer> Answer) CreateConfirmDialog(ConfirmDialogModel model)
    {
        var dialog = NewWindow("실행 확인");
        var header = new Border { Padding = new Thickness(16, 10) };
        // 운영: 머리 띠 빨강 + 접속 이름·사용자·서비스 크게(ui-shell.md 4.2). 그 밖은 접속 관리자 목록과 같은 색 규칙(EnvironmentColors).
        var env = model.Request.Profile?.Environment ?? ConnectionEnvironment.Test;
        var title = new TextBlock { Text = (model.EnvironmentText.Length > 0 ? $"[{model.EnvironmentText}] " : string.Empty) + model.HeaderTitle, [!UiFont.Size] = UiFont.Scaled(20), FontWeight = FontWeight.Bold, TextWrapping = TextWrapping.Wrap };
        var detail = new TextBlock { Text = model.HeaderDetail, [!UiFont.Size] = UiFont.Scaled(14), TextWrapping = TextWrapping.Wrap };
        EnvironmentColors.ApplyHeader(header, [title, detail], env, model.Request.Profile?.Color,
            model.IsProduction ? "OrandaEnvProductionBrush" : "OrandaEnvTestBrush", model.IsProduction ? "OrandaEnvProductionForegroundBrush" : null);

        header.Child = new StackPanel { Children = { title, detail } };

        var message = new TextBlock { Text = model.Message, TextWrapping = TextWrapping.Wrap, MaxWidth = 560 };
        var sql = new SqlCodeView { Text = model.StatementText, MaxHeight = model.Request.Preview is null ? 160 : 320, MinWidth = 420 };
        DialogShell.AutomationName(sql, "실행할 문장");
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 10, Children = { message } };
        if (model.NoticeText is { } notice)
        {
            body.Children.Add(new TextBlock { Text = notice, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, Name = "ConfirmNotice" });
        }

        body.Children.Add(sql);

        TextBox? retype = null;
        if (model.RetypeText is { } expected)
        {
            retype = new TextBox { PlaceholderText = expected, MinWidth = 280 };
            DialogShell.AutomationName(retype, "대상 이름 다시 입력");
            body.Children.Add(new TextBlock { Text = $"계속하려면 '{expected}' 을(를) 입력하세요." });
            body.Children.Add(retype);
        }

        var rollback = AddRollbackLines(model, body);

        bool accepted = false;
        var run = new Button { Content = "실행", MinWidth = 80, IsEnabled = model.CanAccept(string.Empty) };
        var cancel = new Button { Content = "취소", MinWidth = 80, IsDefault = true, IsCancel = true };
        run.Click += (_, _) =>
        {
            accepted = true;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        if (retype is not null)
        {
            var mismatch = new TextBlock { Text = "입력한 이름이 맞지 않습니다.", IsVisible = false, Classes = { "warning-text" } };
            DialogShell.AutomationName(mismatch, "다시 입력 상태");
            body.Children.Add(mismatch);
            retype.TextChanged += (_, _) =>
            {
                run.IsEnabled = model.CanAccept(retype.Text ?? string.Empty);
                mismatch.IsVisible = false;
            };

            // 이름을 다시 친 칸의 Enter 는 그 입력을 확정하는 동작이다. 기본 단추(「취소」)로 흘려보내지 않는다:
            // 맞으면 실행하고, 틀리면 창을 둔 채 맞지 않는다고만 알린다. Esc 는 그대로 「취소」(IsCancel).
            retype.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None)
                {
                    return;
                }

                e.Handled = true;
                if (model.CanAccept(retype.Text ?? string.Empty) && BackupNameOk(rollback))
                {
                    accepted = true;
                    dialog.Close();
                }
                else
                {
                    mismatch.IsVisible = true;
                }
            }, RoutingStrategies.Tunnel);
        }

        if (rollback is { Backup: { } backupBox, BackupName: { } nameBox })
        {
            // 백업 테이블을 고르고 이름이 쓸 수 없는 이름이면 실행하지 않는다(재입력 조건과 함께 본다).
            void Refresh() => run.IsEnabled = model.CanAccept(retype?.Text ?? string.Empty) && BackupNameOk(rollback);
            backupBox.IsCheckedChanged += (_, _) => Refresh();
            nameBox.TextChanged += (_, _) => Refresh();
            if (retype is not null)
            {
                retype.TextChanged += (_, _) => Refresh();
            }
        }

        body.Children.Add(DialogShell.Buttons(run, cancel));
        dialog.Content = new StackPanel { Children = { header, body } };
        // 이름 재입력이 있으면 그 칸에서 시작한다(바로 칠 수 있게). 없으면 기본 단추 「취소」.
        dialog.Opened += (_, _) => (retype as Control ?? cancel).Focus();
        return (dialog, () => model.Answer(accepted, rollback.Script?.IsChecked == true, rollback.Backup?.IsChecked == true, rollback.BackupName?.Text));
    }

    /// <summary>백업 테이블을 고르지 않았거나 이름이 쓸 수 있는 이름이다.</summary>
    private static bool BackupNameOk(RollbackControls rollback) =>
        rollback.Backup?.IsChecked != true || ConfirmDialogModel.IsValidBackupName(rollback.BackupName?.Text);

    /// <summary>확인 창에 더한 원복·백업 칸(없으면 null).</summary>
    internal readonly record struct RollbackControls(CheckBox? Script, CheckBox? Backup, TextBox? BackupName);

    /// <summary>
    /// 원복 줄(되돌리기 지점 설계 10.1)과 백업 테이블 확인란(9장)을 확인 창 본문에 더한다. 제안이 없으면 아무것도 더하지 않는다.
    /// </summary>
    internal static RollbackControls AddRollbackLines(ConfirmDialogModel model, Panel body)
    {
        CheckBox? script = null, backup = null;
        TextBox? backupName = null;
        if (model.ShowsBackupOption)
        {
            backup = new CheckBox { Content = model.BackupOptionText, IsChecked = false, Name = "ConfirmBackupBox" };
            backupName = new TextBox { Text = model.BackupDefaultName, MinWidth = 280, IsEnabled = false, Name = "ConfirmBackupName", Margin = new Thickness(28, 0, 0, 0) };
            DialogShell.AutomationName(backupName, "백업 테이블 이름");
            var invalid = new TextBlock { Text = "백업 테이블 이름은 영문자로 시작하고 영문자·숫자·_ $ # 만 씁니다.", IsVisible = false, Classes = { "warning-text" }, Margin = new Thickness(28, 0, 0, 0) };
            backup.IsCheckedChanged += (_, _) => backupName.IsEnabled = backup.IsChecked == true;
            backupName.TextChanged += (_, _) => invalid.IsVisible = !ConfirmDialogModel.IsValidBackupName(backupName.Text);
            body.Children.Add(backup);
            body.Children.Add(backupName);
            body.Children.Add(invalid);
            body.Children.Add(Hint(model.BackupHintText));
        }

        if (model.ShowsScriptOption)
        {
            script = new CheckBox
            {
                Content = model.ScriptOptionText,
                IsChecked = model.ScriptOptionDefault,
                IsEnabled = model.ScriptOptionEnabled,
                Name = "ConfirmRollbackBox",
            };
            body.Children.Add(script);
            if (model.OverLimitText is { } over)
            {
                body.Children.Add(new TextBlock { Text = over, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, Classes = { "warning-text" }, Margin = new Thickness(28, 0, 0, 0) });
            }

            if (model.ScriptHintText is { } hint)
            {
                body.Children.Add(Hint(hint));
            }

            foreach (var warning in model.ScriptWarnings)
            {
                body.Children.Add(new TextBlock { Text = warning, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, Classes = { "warning-text" }, Margin = new Thickness(28, 0, 0, 0) });
            }
        }
        else if (model.NotTargetText is { } notTarget)
        {
            body.Children.Add(Hint(notTarget, indent: false));
        }

        if (model.PointText is { } point)
        {
            body.Children.Add(Hint(point, indent: false));
        }

        return new RollbackControls(script, backup, backupName);

        static TextBlock Hint(string text, bool indent = true) => new()
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 560,
            Opacity = 0.75,
            Margin = indent ? new Thickness(28, 0, 0, 0) : default,
        };
    }

    // ---- 원복 스크립트 불완전 커밋(설계 10.3) -----------------------------------------------------

    private async Task<bool> IncompleteCommitCoreAsync(string message)
    {
        var accepted = false;
        var dialog = NewWindow("커밋 확인");
        var ok = new Button { Content = "커밋", MinWidth = 80 };
        var cancel = new Button { Content = "취소", MinWidth = 80, IsDefault = true, IsCancel = true };
        ok.Click += (_, _) =>
        {
            accepted = true;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = DialogShell.Framed(
            new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            DialogShell.Buttons(ok, cancel));
        dialog.Opened += (_, _) => cancel.Focus();
        await ShowAsync(dialog).ConfigureAwait(true);
        return accepted;
    }

    // ---- 실행 중 닫기(PHC-3) -----------------------------------------------------------------

    private async Task<bool> TwoChoiceCoreAsync(Window dialog)
    {
        await ShowAsync(dialog).ConfigureAwait(true);
        return dialog.Tag is true;
    }

    /// <summary>
    /// 실행 중인 세션 닫기 확인 창(띄우지는 않는다): 「취소하고 닫기」 / 「돌아가기」(기본 단추). 「취소하고 닫기」를 누르면 창의 <see cref="StyledElement.Tag"/> 가 true.
    /// </summary>
    internal static Window CreateCancelRunningDialog(IReadOnlyList<string> connections, bool uncommitted, TimeSpan wait) =>
        CreateTwoChoiceDialog(ExecutionDialogText.BusyCloseTitle, ExecutionDialogText.BusyClose(connections, uncommitted, wait), ExecutionDialogText.CancelAndClose);

    /// <summary>커밋 상한 초과 확인 창(띄우지는 않는다): 「커밋하지 않고 닫기」 / 「돌아가기」(기본 단추).</summary>
    internal static Window CreateCloseWithoutCommitDialog(string connection, TimeSpan limit) =>
        CreateTwoChoiceDialog(ExecutionDialogText.BusyCloseTitle,
            ExecutionDialogText.CommitTimedOut(connection, limit) + "\n" + ExecutionDialogText.CloseWithoutCommitQuestion, ExecutionDialogText.CloseWithoutCommit);

    private static Window CreateTwoChoiceDialog(string title, string text, string proceed)
    {
        var dialog = NewWindow(title);
        var ok = new Button { Content = proceed, MinWidth = 80, Name = "ProceedButton" };
        var back = new Button { Content = ExecutionDialogText.GoBack, MinWidth = 80, IsDefault = true, IsCancel = true, Name = "BackButton" };
        ok.Click += (_, _) =>
        {
            dialog.Tag = true;
            dialog.Close();
        };
        back.Click += (_, _) => dialog.Close();
        dialog.Content = DialogShell.Framed(
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 },
            DialogShell.Buttons(ok, back));
        dialog.Opened += (_, _) => back.Focus();
        return dialog;
    }

    // ---- 치환 변수 -------------------------------------------------------------------------

    private async Task<IReadOnlyDictionary<string, string>?> SubstitutionsCoreAsync(
        IReadOnlyList<string> names, IReadOnlyDictionary<string, string> last)
    {
        var dialog = NewWindow("치환 변수 입력");
        var boxes = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowSpacing = 6, ColumnSpacing = 8 };
        for (int i = 0; i < names.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = "&" + names[i], VerticalAlignment = VerticalAlignment.Center };
            var box = new TextBox { MinWidth = 260, Text = last.TryGetValue(names[i], out var v) ? v : string.Empty };
            DialogShell.AutomationName(box, "치환 변수 " + names[i]);
            Grid.SetRow(label, i);
            Grid.SetRow(box, i);
            Grid.SetColumn(box, 1);
            grid.Children.Add(label);
            grid.Children.Add(box);
            boxes[names[i]] = box;
        }

        bool accepted = false;
        var ok = new Button { Content = "확인", MinWidth = 80, IsDefault = true };
        var cancel = new Button { Content = "취소", MinWidth = 80, IsCancel = true };
        ok.Click += (_, _) =>
        {
            accepted = true;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Content = DialogShell.Framed(grid, DialogShell.Buttons(ok, cancel));
        await ShowAsync(dialog).ConfigureAwait(true);
        return accepted ? boxes.ToDictionary(p => p.Key, p => p.Value.Text ?? string.Empty, StringComparer.OrdinalIgnoreCase) : null;
    }

    // ---- 스크립트 오류 ------------------------------------------------------------------------

    private async Task<ScriptErrorAction> ScriptErrorCoreAsync(SqlStatement stmt, DbError error)
    {
        var dialog = NewWindow("스크립트 오류");
        var action = ScriptErrorAction.Stop;
        var body = new StackPanel
        {
            Spacing = 8,
            Children =
            {
                new TextBlock { Text = DbErrorText.Format(error), TextWrapping = TextWrapping.Wrap, MaxWidth = 560 },
                new SqlCodeView { Text = stmt.Text, MaxHeight = 140, MinWidth = 420 },
            },
        };
        var stop = new Button { Content = "중지", MinWidth = 80, IsDefault = true };
        var next = new Button { Content = "계속", MinWidth = 80 };
        var all = new Button { Content = "모두 계속", MinWidth = 80 };
        stop.Click += (_, _) => dialog.Close();
        next.Click += (_, _) =>
        {
            action = ScriptErrorAction.Continue;
            dialog.Close();
        };
        all.Click += (_, _) =>
        {
            action = ScriptErrorAction.ContinueAll;
            dialog.Close();
        };
        dialog.Content = DialogShell.Framed(body, DialogShell.Buttons(stop, next, all));
        await ShowAsync(dialog).ConfigureAwait(true);
        return action;
    }

    // ---- 미커밋 종료 -----------------------------------------------------------------------

    private async Task<UncommittedChoice> UncommittedCoreAsync(string? subject, string? connection = null, bool keep = false)
    {
        var choice = UncommittedChoice.Cancel;
        var dialog = CreateUncommittedDialog(subject, c => choice = c, connection, keep);
        await ShowAsync(dialog).ConfigureAwait(true);
        return choice;
    }

    /// <summary>
    /// 미커밋 확인 창을 만든다(띄우지는 않는다). <paramref name="subject"/> 가 있으면 어느 탭의 세션인지 글에 넣는다(전용 세션 탭, D-017).
    /// <paramref name="connection"/> 이 있으면 어느 접속인지 글에 넣는다(접속 끊기·앱 종료 때 접속마다, CONN-06).
    /// <paramref name="keep"/> 이면 접속 콤보로 탭의 접속을 바꾸기 전 확인이다(TSK-12-04): 글이 「이전 접속」 을 밝히고 「그대로 두고 바꾸기」 단추가 더 있다.
    /// 단추를 누르면 <paramref name="chosen"/> 을 부르고 창을 닫는다. 「취소」·창 닫기는 부르지 않는다.
    /// </summary>
    internal static Window CreateUncommittedDialog(string? subject, Action<UncommittedChoice> chosen, string? connection = null, bool keep = false)
    {
        var dialog = NewWindow("미커밋 트랜잭션");
        var commit = new Button { Content = "커밋", MinWidth = 80 };
        var rollback = new Button { Content = "롤백", MinWidth = 80 };
        var leave = new Button { Content = "그대로 두고 바꾸기", MinWidth = 80 };
        var cancel = new Button { Content = "취소", MinWidth = 80, IsDefault = true, IsCancel = true };
        leave.Click += (_, _) =>
        {
            chosen(UncommittedChoice.Keep);
            dialog.Close();
        };
        commit.Click += (_, _) =>
        {
            chosen(UncommittedChoice.Commit);
            dialog.Close();
        };
        rollback.Click += (_, _) =>
        {
            chosen(UncommittedChoice.Rollback);
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        var text = keep && connection is not null
            ? UiText.Get("Execution.uncommitted.switch", "이전 접속 「{0}」 에 커밋하지 않은 변경이 있습니다. 접속을 바꾸기 전에 어떻게 할까요?")
                .Replace("{0}", connection, StringComparison.Ordinal)
            : connection is not null
            ? UiText.Get("Execution.uncommitted.connection", "접속 「{0}」 에 커밋하지 않은 변경이 있습니다. 어떻게 할까요?")
                .Replace("{0}", connection, StringComparison.Ordinal)
            : subject is null
            ? "커밋하지 않은 변경이 있습니다. 어떻게 할까요?"
            : UiText.Get("Execution.uncommitted.dedicated", "「{0}」 탭의 전용 세션에 커밋하지 않은 변경이 있습니다. 어떻게 할까요?")
                .Replace("{0}", subject, StringComparison.Ordinal);
        dialog.Content = DialogShell.Framed(
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            keep ? DialogShell.Buttons(commit, rollback, leave, cancel) : DialogShell.Buttons(commit, rollback, cancel));
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog;
    }

    // ---- 공유 세션 커밋·롤백 -------------------------------------------------------------------

    private async Task<bool> SharedTransactionCoreAsync(string connection, IReadOnlyList<string> workspaces, bool commit)
    {
        var accepted = false;
        var dialog = CreateSharedTransactionDialog(connection, workspaces, commit, () => accepted = true);
        await ShowAsync(dialog).ConfigureAwait(true);
        return accepted;
    }

    /// <summary>
    /// 여러 작업 공간이 함께 쓰는 세션의 커밋·롤백 확인 창을 만든다(띄우지는 않는다, TSK-14-10): 함께 확정(되돌림)되는 작업 공간 이름을 보이고
    /// 커밋(롤백) / 취소. 주 단추를 누르면 <paramref name="accepted"/> 를 부르고 닫는다. 기본 단추는 「취소」.
    /// </summary>
    internal static Window CreateSharedTransactionDialog(string connection, IReadOnlyList<string> workspaces, bool commit, Action accepted)
    {
        var dialog = NewWindow(UiText.Get("Execution.shared.title", "공유 세션"));
        var ok = new Button { Content = commit ? "커밋" : "롤백", MinWidth = 80 };
        var cancel = new Button { Content = "취소", MinWidth = 80, IsDefault = true, IsCancel = true };
        ok.Click += (_, _) =>
        {
            accepted();
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        var text = (commit
                ? UiText.Get("Execution.shared.commit", "「{0}」 은(는) 워크스페이스 {1} 이(가) 함께 쓰는 세션입니다. 커밋하면 이 워크스페이스들의 변경이 모두 확정됩니다. 커밋할까요?")
                : UiText.Get("Execution.shared.rollback", "「{0}」 은(는) 워크스페이스 {1} 이(가) 함께 쓰는 세션입니다. 롤백하면 이 워크스페이스들의 변경이 모두 되돌려집니다. 롤백할까요?"))
            .Replace("{0}", connection, StringComparison.Ordinal)
            .Replace("{1}", string.Join(", ", workspaces.Select(w => $"「{w}」")), StringComparison.Ordinal);
        dialog.Content = DialogShell.Framed(
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            DialogShell.Buttons(ok, cancel));
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog;
    }

    // ---- 접속 안 됨 탭 실행 ----------------------------------------------------------------------

    private async Task<MissingConnectionChoice> MissingConnectionCoreAsync(string profile, string? current)
    {
        var choice = MissingConnectionChoice.Cancel;
        var dialog = CreateMissingConnectionDialog(profile, current, c => choice = c);
        await ShowAsync(dialog).ConfigureAwait(true);
        return choice;
    }

    /// <summary>
    /// 접속 안 됨 탭 실행 확인 창을 만든다(띄우지는 않는다): 다시 접속 / 지금 접속으로 바꾸기(<paramref name="current"/> 가 있을 때만) / 취소.
    /// 단추를 누르면 <paramref name="chosen"/> 을 부르고 창을 닫는다. 「취소」·창 닫기는 부르지 않는다.
    /// </summary>
    internal static Window CreateMissingConnectionDialog(string profile, string? current, Action<MissingConnectionChoice> chosen)
    {
        var dialog = NewWindow("접속 안 됨");
        var reconnect = new Button { Content = "다시 접속", MinWidth = 80 };
        var cancel = new Button { Content = "취소", MinWidth = 80, IsDefault = true, IsCancel = true };
        reconnect.Click += (_, _) =>
        {
            chosen(MissingConnectionChoice.Reconnect);
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        var buttons = new List<Button> { reconnect };
        if (current is not null)
        {
            // 다른 DB 에서 실행하게 되므로 바꿀 접속 이름을 단추에 밝힌다.
            var useCurrent = new Button { Content = $"「{current}」 로 바꾸기" };
            useCurrent.Click += (_, _) =>
            {
                chosen(MissingConnectionChoice.UseCurrent);
                dialog.Close();
            };
            buttons.Add(useCurrent);
        }

        buttons.Add(cancel);
        var text = UiText.Get("Execution.missing.message", "이 탭의 접속 「{0}」 이(가) 열려 있지 않습니다. 어떻게 할까요?")
            .Replace("{0}", profile, StringComparison.Ordinal);
        dialog.Content = DialogShell.Framed(
            new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 },
            DialogShell.Buttons([.. buttons]));
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog;
    }

    // ---- DML 미리보기 ------------------------------------------------------------------------

    private async Task<bool> PreviewCoreAsync(string text, bool commit)
    {
        // 어느 동작인지 제목·주 단추·안내 글로 밝힌다(툴바 단추가 아이콘뿐이라 확인 창에서 구분해야 한다).
        var action = commit ? "반영 후 커밋" : "반영(커밋 안 함)";
        var dialog = NewWindow("DML 미리보기 · " + action);
        bool accepted = false;
        var ok = new Button { Content = action };
        var cancel = new Button { Content = "취소", MinWidth = 80, IsDefault = true, IsCancel = true };
        ok.Click += (_, _) =>
        {
            accepted = true;
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        var box = new SqlCodeView { Text = text, MinWidth = 520, MinHeight = 200, MaxHeight = 420 };
        DialogShell.AutomationName(box, "DML 미리보기");
        var hint = new TextBlock
        {
            Text = Oranda.App.Features.GridEdit.GridEditConfirmScope.NoticeFor(commit),
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = 520,
        };
        dialog.Content = DialogShell.Framed(new StackPanel { Spacing = 8, Children = { hint, box } }, DialogShell.Buttons(ok, cancel));
        dialog.Opened += (_, _) => cancel.Focus();
        await ShowAsync(dialog).ConfigureAwait(true);
        return accepted;
    }

    // ---- 공통 ------------------------------------------------------------------------------

    /// <summary>
    /// 모든 실행·트랜잭션 대화상자의 창. 실행·커밋·롤백·이어 가기를 사람에게 묻는 창이라 AI 의 단추 도구가 보지도 누르지도 않는다
    /// (설계 2026-12-18 wiki-app-tools-and-buttons C 후속 2).
    /// </summary>
    private static Window NewWindow(string title)
    {
        var window = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            CanResize = true,
            MinWidth = 320,
            ShowInTaskbar = false,
        };
        AssistantButtons.SetHidden(window, true);
        return window;
    }

    private Task ShowAsync(Window dialog) => DialogShell.ShowAsync(dialog, Owner);
}
