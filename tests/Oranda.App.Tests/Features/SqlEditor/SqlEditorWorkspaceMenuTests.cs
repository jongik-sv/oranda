using System.Globalization;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Tests.Shell;

namespace Oranda.App.Tests.Features.SqlEditor;

/// <summary>
/// TSK-13-19: 파일 메뉴의 작업 공간 항목. 파일 기반 세 항목 곁에 앱 저장 폴더의 두 항목도 둔다(ai-menu-help 후속: 단축키 설정 창에만 있으면
/// 닫은 작업 공간을 다시 열 길을 찾기 어렵다).
/// </summary>
public sealed partial class SqlEditorTests
{
    private static readonly string[] WorkspaceFileMenuIds =
        ["oranda.file.openWorkspaceFile", "oranda.file.openWorkspace", "oranda.file.saveWorkspaceFile", "oranda.file.saveWorkspaceFileAs", "oranda.file.saveWorkspace"];

    [Fact]
    public void File_menu_has_the_workspace_file_items_and_the_app_folder_items_beside_them()
    {
        var commands = ShellTestHelpers.AppContributions.Commands.ToDictionary(c => c.Definition.Id);
        string[] FileMenu(string id) => commands[id].Definition.Placements.Where(p => p.StartsWith("menu:file/workspace/", StringComparison.Ordinal)).ToArray();

        var items = WorkspaceFileMenuIds
            .Select(id => (id, order: int.Parse(FileMenu(id).Single().Split('@')[1], CultureInfo.InvariantCulture)))
            .ToArray();
        Assert.Equal(items.Select(i => i.id), items.OrderBy(i => i.order).Select(i => i.id)); // 열기 둘 → 저장 셋
        Assert.Equal(3, items[0].order / 100); // 여는 항목은 「새 작업 공간」 묶음
        Assert.Equal(3, items[1].order / 100);
        Assert.All(items.Skip(2), i => Assert.Equal(4, i.order / 100)); // 저장 항목은 저장 묶음

        // 명령 팔레트에도 나온다.
        Assert.True(commands["oranda.file.saveWorkspace"].Definition.ShowInPalette);
        Assert.True(commands["oranda.file.openWorkspace"].Definition.ShowInPalette);
    }

    [Fact]
    public Task Save_workspace_writes_the_bound_file_directly_and_asks_for_a_name_when_unbound() => Ui.Run(async () =>
    {
        Directory.CreateDirectory(_root);
        var dialogs = new FakeDialogs { SavePath = Path.Combine(_root, "묶음.md") };
        var host = new SqlEditorHost(NewStore(), dialogs);
        host.NewDocument("select 1 from dual");

        await Run(host, "oranda.file.saveWorkspaceFile"); // 묶인 파일 없음 → 이름을 묻는다
        Assert.Equal(1, dialogs.SaveCalls);
        var bound = Path.Combine(_root, "묶음.workspace.md");
        Assert.Equal(Path.GetFullPath(bound), host.WorkspaceFilePath);

        host.Active!.Document.Text = "select 2 from dual";
        await Run(host, "oranda.file.saveWorkspaceFile"); // 묶인 파일 있음 → 묻지 않고 그 파일에 쓴다
        Assert.Equal(1, dialogs.SaveCalls);
        Assert.Contains("select 2 from dual", await File.ReadAllTextAsync(bound), StringComparison.Ordinal);

        dialogs.SavePath = Path.Combine(_root, "다른.md");
        await Run(host, "oranda.file.saveWorkspaceFileAs"); // 다른 이름으로 저장 → 묶인 파일이 있어도 묻는다
        Assert.Equal(2, dialogs.SaveCalls);
        Assert.True(File.Exists(Path.Combine(_root, "다른.workspace.md")));
    });
}
