using Avalonia.Threading;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.PlsqlEditor;
using Oranda.App.Features.PlsqlWorkspace;
using Oranda.App.Features.SessionMonitor;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell;
using Oranda.App.Shell.Docking;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Composition;
using Oranda.Core.Shell;
using static Oranda.App.Tests.Features.Ai.Assistant.AssistantCommandTests;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 대화에서 부른 명령은 눈에 보이는 문서에 적용한다(설계 2026-12-16 ai-menu-help §3.3). 마지막 포커스 자리나 뒤에 가려진 SQL 탭이 아니라 앞에 있는 문서다.
/// </summary>
[ResetUiLanguage]
[Collection(Oranda.App.Tests.Features.PlsqlWorkspace.PlsqlStatics.Name)]
public class AssistantVisibleDocumentTests
{
    private const string Run = "run-menu";
    private const string SqlText = "select 1 from dual";
    private const string PlsqlText = "create or replace procedure p is begin null; end;";

    /// <summary>파일에 묶인 SQL 탭과 PL/SQL 탭을 하나씩 연 셸. 둘 다 고친 채(저장하지 않음)다.</summary>
    private sealed class Desk : IDisposable
    {
        private readonly IDisposable _chat;

        private Desk(ShellHarness h, SqlEditorViewModel sql, PanelDocument sqlDocument)
        {
            Shell = h;
            Sql = sql;
            SqlDocument = sqlDocument;
            _chat = h.Get<AssistantCardHost>().Attach(Run, Cards.Add);
        }

        public ShellHarness Shell { get; }

        public List<object> Cards { get; } = [];

        public DockWorkspace Docking => Shell.Get<IShellUi>().Docking;

        public SqlEditorViewModel Sql { get; }

        public PanelDocument SqlDocument { get; }

        public PlsqlEditorViewModel Plsql { get; } = new();

        public PanelDocument PlsqlDocument { get; private set; } = null!;

        public static async Task<Desk> OpenAsync()
        {
            var h = new ShellHarness();
            await h.Get<IEnumerable<IStartupTask>>().OfType<SqlEditorDockWiring>().Single().RunAsync(default);
            HeadlessHost.Pump(4);
            var path = Path.Combine(h.DataDirectory, "a.sql");
            await File.WriteAllTextAsync(path, string.Empty);
            var sql = (await SqlEditorHost.Current.OpenFileAsync(path, default))!;
            sql.Document.Text = SqlText;
            HeadlessHost.Pump(4);
            var desk = new Desk(h, sql, h.Get<IShellUi>().Docking.ActiveDocument!);
            Assert.IsType<SqlWorkspaceViewModel>(desk.SqlDocument.Panel);
            desk.Plsql.Editor.FilePath = Path.Combine(h.DataDirectory, "p.pks");
            await File.WriteAllTextAsync(desk.Plsql.Editor.FilePath, string.Empty);
            desk.Plsql.Editor.Document.Text = PlsqlText;
            return desk;
        }

        /// <summary>PL/SQL 탭을 열어 앞에 둔다.</summary>
        public void OpenPlsql()
        {
            PlsqlDocument = PlsqlWorkspaceRouter.Of(Shell.Services)!.Place(Plsql)!;
            Show(PlsqlDocument);
        }

        public void Show(PanelDocument document)
        {
            Docking.Activate(document);
            HeadlessHost.Pump(4);
            Assert.Same(document, Docking.ActiveDocument);
        }

        public void ShowMonitor() => Show(Docking.OpenDocument(SessionMonitorCommands.PanelId)!);

        /// <summary>대화 입력 칸에 글을 쓰는 동안의 포커스: 이름 붙은 화면이 아니므로 키는 마지막 화면의 값으로 남는다.</summary>
        public void LastFocusWas(string slot) => Shell.Get<ContextKeyService>().SetFocusSlot(slot);

        public IContextKeys Keys => AssistantVisibleDocument.Keys(Shell.Get<IContextKeys>(), Docking);

        public async Task<AssistantCommandCard> AskAsync(string id)
        {
            var output = await CallOn(Shell.Services, id);
            Assert.False(output.IsError, output.ErrorMessage);
            Assert.Equal("needs_user", Text(output, "status"));
            return Assert.IsType<AssistantCommandCard>(Cards[^1]);
        }

        public static string Saved(SqlEditorViewModel editor) => File.ReadAllText(editor.FilePath!);

        public void Dispose()
        {
            PlsqlEditorViewModel.Active = null;
            _chat.Dispose();
            Shell.Dispose();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Save_writes_the_document_in_front_not_the_one_behind(bool plsqlInFront) => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        desk.OpenPlsql();
        desk.Show(plsqlInFront ? desk.PlsqlDocument : desk.SqlDocument);
        desk.LastFocusWas(plsqlInFront ? "sqlText" : "plsql");

        var card = await desk.AskAsync("oranda.file.save");
        await card.RunCommand.ExecuteAsync(null);

        Assert.True(card.IsFinished);
        Assert.Equal(plsqlInFront ? string.Empty : SqlText, Desk.Saved(desk.Sql));
        Assert.Equal(plsqlInFront ? PlsqlText : string.Empty, Desk.Saved(desk.Plsql.Editor));
        Assert.Equal(plsqlInFront, desk.Sql.IsDirty);
        Assert.Equal(!plsqlInFront, desk.Plsql.Editor.IsDirty);
    });

    /// <summary>PL/SQL 문서가 앞인데 처리기가 보는 활성 PL/SQL 탭이 비어 있으면 처리기는 SQL 탭으로 넘어간다. 실행하기 전에 맞춘다.</summary>
    [Fact]
    public Task The_plsql_tab_in_front_is_the_one_the_handlers_see() => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        desk.OpenPlsql();
        var card = await desk.AskAsync("oranda.file.save");
        PlsqlEditorViewModel.Active = null;

        await card.RunCommand.ExecuteAsync(null);

        Assert.Equal(PlsqlText, Desk.Saved(desk.Plsql.Editor));
        Assert.Equal(string.Empty, Desk.Saved(desk.Sql));
    });

    /// <summary>주석 명령은 글을 바꾸므로 대화가 실행하지 못한다(사람만). 그래도 대화용 문맥 키로 부르면 앞에 있는 편집기를 고친다.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_comment_command_run_with_the_keys_of_the_chat_changes_the_editor_in_front(bool plsqlInFront) => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        desk.OpenPlsql();
        desk.Show(plsqlInFront ? desk.PlsqlDocument : desk.SqlDocument);
        desk.LastFocusWas(plsqlInFront ? "sqlText" : "plsql");

        Assert.True(await desk.Shell.Get<ICommandRegistry>().ExecuteAsync("oranda.edit.toggleLineComment", desk.Keys));

        Assert.Equal(plsqlInFront, desk.Plsql.Editor.Text != PlsqlText);
        Assert.Equal(!plsqlInFront, desk.Sql.Text != SqlText);
    });

    [Theory]
    [InlineData("oranda.file.save")]
    [InlineData("oranda.file.saveAs")]
    [InlineData("oranda.edit.find")]
    [InlineData("oranda.edit.toggleLineComment")]
    [InlineData("oranda.grid.find")] // 결과 창은 문서 탭과 따로 놓이지만 앞에 있는 SQL 탭의 결과를 보인다
    public Task With_a_monitor_in_front_the_hidden_editor_is_left_alone(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        desk.ShowMonitor();
        desk.LastFocusWas("sqlText");

        var output = await CallOn(desk.Shell.Services, id);

        AssertRefused(output, AgentErrorCodes.CommandDisabled);
        // 모델에게는 영어로, 탭 제목이 아니라 종류로 말한다(사람이 보는 메뉴·카드의 까닭은 화면 언어).
        Assert.Contains("is not in front (the session monitor is). Ask the user to bring it forward. (reason: not_in_front)", output.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("a.sql", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(desk.Cards);
        Assert.False(desk.Sql.IsFindPanelOpen);
        Assert.Equal(SqlText, desk.Sql.Text);
        Assert.Equal(string.Empty, Desk.Saved(desk.Sql));
    });

    [Fact]
    public Task With_no_editor_at_all_save_is_refused_without_naming_a_tab() => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        desk.Sql.IsDirty = false; // 저장 확인을 묻지 않게
        desk.Docking.CloseAllDocuments();
        desk.ShowMonitor();
        Assert.Single(desk.Docking.Documents);

        var output = await CallOn(desk.Shell.Services, "oranda.file.save");

        AssertRefused(output, AgentErrorCodes.CommandDisabled);
        Assert.DoesNotContain("「", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(desk.Cards);
    });

    /// <summary>처리기가 활성 SQL 탭만 보는 명령: PL/SQL 문서가 앞이면 뒤의 SQL 탭을 건드리지 않고, 어느 탭을 앞에 둘지 말한다.</summary>
    [Theory]
    [InlineData("oranda.nav.findReferences")]
    [InlineData("oranda.nav.goToDefinition")]
    [InlineData("oranda.nav.describeObject")]
    [InlineData("oranda.file.duplicateTab")]
    [InlineData("oranda.file.closeWorkspace")]
    [InlineData("oranda.format.document")]
    [InlineData("oranda.format.statement")]
    [InlineData("oranda.edit.insertSnippet")]
    public Task Commands_that_only_know_sql_tabs_are_refused_with_a_plsql_document_in_front(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        desk.Shell.Get<ContextKeyService>().Set("hasSession", true);
        desk.OpenPlsql();

        var output = await CallOn(desk.Shell.Services, id);

        AssertRefused(output, AgentErrorCodes.CommandDisabled);
        Assert.Contains("the SQL editor is not in front (the PL/SQL editor is). Ask the user to bring it forward. (reason: not_in_front)", output.ErrorMessage, StringComparison.Ordinal);
        Assert.Empty(desk.Cards);
        Assert.Equal(SqlText, desk.Sql.Text);
        Assert.Contains(desk.SqlDocument, desk.Docking.Documents);

        // 사람만 하는 명령은 탭을 바꿔도 AI 가 하지 못한다는 것과 메뉴 자리도 함께 말한다.
        var item = AssistantMenuCommands.From(desk.Shell.Services)!.Find(id)!;
        Assert.Equal(item.Grade == AssistantCommandGrade.UserOnly, output.ErrorMessage!.Contains("only the user", StringComparison.Ordinal));
        if (item.Grade == AssistantCommandGrade.UserOnly)
        {
            Assert.Contains(item.MenuPath!, output.ErrorMessage, StringComparison.Ordinal);
        }
    });

    /// <summary>카드를 남긴 뒤 다른 탭을 앞에 두고 누르면 실행하지 않고 까닭을 보인다. 탭을 되돌리면 그 카드로 실행할 수 있다.</summary>
    [Fact]
    public Task The_card_looks_at_the_document_in_front_when_it_is_pressed() => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        var card = await desk.AskAsync("oranda.file.save");

        desk.ShowMonitor();
        await card.RunCommand.ExecuteAsync(null);
        Assert.False(card.IsFinished);
        Assert.Contains(ResultDesk.NameOf(desk.SqlDocument), card.Status, StringComparison.Ordinal);
        Assert.Equal(string.Empty, Desk.Saved(desk.Sql));

        desk.Show(desk.SqlDocument);
        await card.RunCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished);
        Assert.Equal(SqlText, Desk.Saved(desk.Sql));
    });

    /// <summary>목록의 id 가 실제 명령이다(이름이 바뀌면 조건이 조용히 사라진다).</summary>
    [Fact]
    public Task Every_listed_id_is_a_real_command() => HeadlessHost.Run(() =>
    {
        using var h = new ShellHarness();
        Assert.All(AssistantVisibleDocument.ListedIds, id => Assert.Equal(id, h.Get<ICommandRegistry>().Find(id)?.Id));
    });

    /// <summary>문서와 상관없는 명령은 무엇이 앞에 있든 그대로다.</summary>
    [Theory]
    [InlineData("oranda.format.profiles")]
    [InlineData("oranda.file.saveAll")]
    [InlineData("oranda.file.open")]
    [InlineData("oranda.exec.toggleDbmsOutput")]
    public Task Commands_that_do_not_work_on_a_document_have_no_condition(string id) => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        desk.ShowMonitor();

        Assert.Null(AssistantVisibleDocument.WhyNot(desk.Shell.Get<ICommandRegistry>().Find(id)!, desk.Docking));
    });

    /// <summary>포커스 키는 앞에 있는 문서를 따르고(마지막 포커스 자리가 아니라), 그 밖의 키는 그대로다.</summary>
    [Fact]
    public Task Focus_keys_follow_the_document_in_front() => HeadlessHost.Run(async () =>
    {
        using var desk = await Desk.OpenAsync();
        desk.OpenPlsql();
        string[] editors = ["plsqlEditorFocus", "sqlEditorFocus", "sqlDocFocus", "mybatisDocFocus", "editorFocus"];
        string[] On() => [.. editors.Where(k => desk.Keys.Evaluate(k))];

        desk.LastFocusWas("sqlText");
        Assert.Equal(["plsqlEditorFocus", "editorFocus"], On());

        desk.Show(desk.SqlDocument);
        desk.LastFocusWas("plsql");
        Assert.Equal(["sqlEditorFocus", "sqlDocFocus", "editorFocus"], On());

        desk.ShowMonitor();
        desk.LastFocusWas("schema");
        Assert.Empty(On());
        Assert.True(desk.Keys.Evaluate("schemaFocus"));
        Assert.True(desk.Keys.Evaluate("hasDocument && !plsqlEditorFocus"));
    });
}
