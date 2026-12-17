using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oranda.App.Features.Execution;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Features.Execution;

/// <summary>
/// 가장 큰 화면 글자(배율 250 %, 크기 32)에서 대화상자의 글자가 잘리지 않는다. 제목 글자도 함께 커지므로 운영 접속 이름이 먼저 잘릴 수 있다.
/// </summary>
[Collection("EditorAppearance")]
public sealed class LargeTextDialogTests
{
    private static readonly string[] DialogCommands = ["oranda.tools.settings", "oranda.help.about", "oranda.view.commandPalette"];

    private static ConfirmRequest Request(ConnectionEnvironment environment, bool retype)
    {
        var profile = new ConnectionProfile("PROD-HR-REPORTING", "hr_reporting", "db.example.com:1521/ORCLPDB1", Environment: environment);
        return retype
            ? new ConfirmRequest(
                new SqlStatement("DROP TABLE T_EMP", default, StatementKind.Ddl) { Verb = "DROP", DangerousTarget = "T_EMP" },
                new PolicyDecision(PolicyDecisionKind.Confirm, PolicyRule.DangerousCommand, "위험 명령 DROP 입니다.") { RetypeText = "T_EMP" },
                profile)
            : new ConfirmRequest(
                new SqlStatement("UPDATE emp SET sal = 1 WHERE id = 1", default, StatementKind.Dml) { Verb = "UPDATE" },
                new PolicyDecision(PolicyDecisionKind.Confirm, PolicyRule.ProductionChange, "운영 접속에서 데이터를 바꿉니다."),
                profile);
    }

    [Theory]
    [InlineData(2.5, null)]
    [InlineData(1.0, 32.0)]
    public Task Text_is_not_clipped_at_the_largest_sizes(double scale, double? panel) => HeadlessHost.Run(async () =>
    {
        using var h = new ShellHarness();
        var settings = h.Get<SettingsService>();
        var original = settings.Current;
        var clipped = new List<string>();
        try
        {
            await settings.UpdateAsync(s => s with { Ui = s.Ui with { UiScale = scale, PanelFontSize = panel } });
            Dispatcher.UIThread.RunJobs();

            void Check(string name, Window dialog)
            {
                for (var i = 0; i < 3; i++)
                {
                    Dispatcher.UIThread.RunJobs();
                    dialog.UpdateLayout();
                }

                clipped.AddRange(TextClipping.Find(dialog).Select(t => $"{name} [{dialog.Bounds.Width:0}x{dialog.Bounds.Height:0}]: {t}"));
                clipped.AddRange(dialog.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.FontSize < 24 && t.FindAncestorOfType<AvaloniaEdit.TextEditor>() is null && !string.IsNullOrWhiteSpace(t.Text)).Select(t => $"{name}: 작은 글자 {t.FontSize} 「{t.Text}」"));
                dialog.Close();
            }

            foreach (var id in DialogCommands)
            {
                await h.Get<ICommandRegistry>().ExecuteAsync(id, h.Get<IContextKeys>());
                Check(id, h.Get<ShellController>().LastWindow!);
            }

            foreach (var (name, dialog) in new[]
            {
                ("운영 확인", AvaloniaExecutionDialogs.CreateConfirmDialog(new ConfirmDialogModel(Request(ConnectionEnvironment.Production, retype: false))).Dialog),
                ("이름 재입력", AvaloniaExecutionDialogs.CreateConfirmDialog(new ConfirmDialogModel(Request(ConnectionEnvironment.Production, retype: true))).Dialog),
                ("커밋 안 함", AvaloniaExecutionDialogs.CreateUncommittedDialog("SQL 1", _ => { }, "PROD-HR-REPORTING")),
                ("닫기", AvaloniaExecutionDialogs.CreateCloseWithoutCommitDialog("PROD-HR-REPORTING", TimeSpan.FromSeconds(10))),
            })
            {
                dialog.Show();
                Check(name, dialog);
            }
        }
        finally
        {
            await settings.UpdateAsync(_ => original);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.True(clipped.Count == 0, string.Join(Environment.NewLine, clipped));
    });
}
