using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Settings;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Localization;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;
using Oranda.Core.Settings;
using Oranda.Core.Text;
using Oranda.Language.Ai.Literals;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 값을 가리는 일반 대화(2026-12-11 사용자 사례): 주석은 그대로 보내고, 답의 자리표시는 그 대화의 사전이 발급한 것만 화면에서 되돌리며,
/// SQL 코드 블록의 「편집기에 적용」·「새 탭에 열기」 는 되돌린 글을 편집기 제안·새 탭으로 넘긴다(실행하지 않는다).
/// </summary>
public class AiChatMaskedDisplayTests
{
    private const string Statement = "SELECT ENAME FROM EMP WHERE JOB = 'X' -- 담당 업무";

    private sealed class Editor : IEditorContext
    {
        public bool HasDocument { get; set; } = true;

        public List<TextEdit> Proposed { get; } = [];

        public EditorSnapshot? GetActiveDocument() => HasDocument ? new EditorSnapshot(Guid.NewGuid(), Statement, new TextRange(0, 0), 0) : null;

        public SqlStatement? GetCurrentStatement() => HasDocument ? new(Statement, new TextRange(0, Statement.Length), StatementKind.Query) : null;

        public Task<bool> ProposeEditAsync(TextEdit edit, CancellationToken ct)
        {
            Proposed.Add(edit);
            return Task.FromResult(true);
        }
    }

    /// <summary>답 글을 조각으로 나눠 보낸다(자리표시가 조각 경계에서 갈라진다).</summary>
    private sealed class Driver(params string[] pieces) : IAiDriver
    {
        public List<AiRequest> Requests { get; } = [];

        public AiDriverCapabilities Capabilities { get; } = new(false, true, true, false, false, true);

        public async IAsyncEnumerable<AiEvent> RunAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            await Task.Yield();
            yield return new AiToolCall("c1", "explain_plan", "sql=SELECT ENAME FROM EMP WHERE JOB = :v1");
            foreach (var piece in pieces)
            {
                yield return new AiTextDelta(piece);
            }

            yield return new AiFinal(null, null, "sess-1");
        }
    }

    private static readonly Guid ConnectionId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static (AiTuningFlow Flow, AiChatViewModel Chat, Driver Driver, Editor Editor, List<(string Title, string Text, Guid? Profile)> Opened) Rig(bool maskComments = false)
    {
        var chat = new AiChatViewModel();
        var editor = new Editor();
        var driver = new Driver(
            "이름을 한글로 바꿨습니다.\n\n```sql\nSELECT ENAME AS \"이름\" FROM EMP WHERE JOB = :v",
            "1 -- 담당 업무\n```\n\n`:v9` 와 :v2 는 모르는 자리표시입니다.");
        var opened = new List<(string, string, Guid?)>();
        var settings = new AiSettings { MaskLiterals = true, MaskComments = maskComments };
        AgentSession? Make(AiContext context, LiteralVault? vault) =>
            new(new AgentRunScope("run", new ConnectionProfile("DEV", "u", "h/s"), context) { Literals = vault });
        var flow = new AiTuningFlow(
            editor, driver, chat, (title, text, profile) => opened.Add((title, text, profile)),
            sessionFactory: Make,
            generalSessionFactory: Make,
            masker: new SqlLiteralMasker(),
            maskRequired: _ => true,
            settings: () => settings,
            generalContext: _ => Task.FromResult(new AiGeneralScope(new AiContext("DEV", ConnectionEnvironment.Development, AiAccessLevel.Query), true, ConnectionId, true)),
            confirmText: (_, _) => Task.FromResult(true));
        flow.Attach();
        return (flow, chat, driver, editor, opened);
    }

    private static async Task SendAsync(AiTuningFlow flow, AiChatViewModel chat, string text)
    {
        chat.Draft = text;
        chat.SendCommand.Execute(null);
        while (chat.IsRunning || flow.IsRunning)
        {
            await Task.Delay(5);
        }

        await Task.Delay(20);
    }

    [Fact]
    public async Task The_model_gets_comments_but_not_values_and_the_chat_shows_only_vault_issued_placeholders_restored()
    {
        var (flow, chat, driver, _, _) = Rig();

        await SendAsync(flow, chat, "컬럼명을 한글로 바꿔줘");

        var prompt = Assert.Single(driver.Requests).Prompt;
        Assert.Contains("SELECT ENAME FROM EMP WHERE JOB = :v1 -- 담당 업무", prompt, StringComparison.Ordinal); // 주석은 업무 설명이라 그대로
        Assert.DoesNotContain("'X'", prompt, StringComparison.Ordinal);
        Assert.Contains("편집기에 적용", prompt, StringComparison.Ordinal); // 모델이 「못 바꾼다」 대신 단추를 안내하게
        Assert.Contains("Keep the placeholders", prompt, StringComparison.Ordinal);

        var answer = chat.Entries.OfType<ChatAssistantEntry>().Last();
        Assert.Contains("JOB = :v1 -- 담당 업무", answer.Text, StringComparison.Ordinal); // 받은 글은 그대로(문제 보고서 등은 가린 글)
        Assert.Contains("JOB = 'X' -- 담당 업무", answer.DisplayText, StringComparison.Ordinal); // 조각 경계(:v | 1)를 넘어 되돌린다
        Assert.Contains("`:v9` 와 :v2 는", answer.DisplayText, StringComparison.Ordinal); // 발급하지 않은 번호는 그대로
        Assert.NotNull(answer.SqlActions);

        var tool = chat.Entries.OfType<ChatToolEntry>().Single();
        Assert.Equal("sql=SELECT ENAME FROM EMP WHERE JOB = :v1", tool.Arguments); // 받은 인자는 그대로(문제 보고서는 이 글을 쓴다)
        Assert.Equal("sql=SELECT ENAME FROM EMP WHERE JOB = 'X'", tool.DisplayArguments); // 카드에는 되돌려 보인다
        Assert.Contains("JOB = 'X'", tool.Details, StringComparison.Ordinal);

        // 앱 안내 글은 되돌리지 않는다(사전이 붙지 않는다).
        Assert.All(chat.Entries.OfType<ChatAssistantEntry>().Where(e => e != answer && !e.Text.Contains("```", StringComparison.Ordinal)), e => Assert.Null(e.Vault));
    }

    [Fact]
    public async Task Mask_comments_setting_masks_the_comment_and_the_chat_restores_it()
    {
        var (flow, chat, driver, _, _) = Rig(maskComments: true);

        await SendAsync(flow, chat, "컬럼명을 한글로 바꿔줘");

        var prompt = Assert.Single(driver.Requests).Prompt;
        Assert.Contains("JOB = :v1 --c1", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("담당 업무", prompt, StringComparison.Ordinal);
        Assert.True(chat.Entries.OfType<ChatAssistantEntry>().Last().Vault!.MaskComments);
    }

    [Fact]
    public async Task Code_block_actions_apply_the_restored_sql_through_a_diff_preview_and_open_a_tab_on_the_chat_connection()
    {
        var (flow, chat, _, editor, opened) = Rig();
        await SendAsync(flow, chat, "지금 쿼리와 바꿔");
        var answer = chat.Entries.OfType<ChatAssistantEntry>().Last();
        var code = Assert.IsType<MarkdownCode>(MarkdownParser.Parse(answer.DisplayText).Single(b => b is MarkdownCode));
        const string restored = "SELECT ENAME AS \"이름\" FROM EMP WHERE JOB = 'X' -- 담당 업무";
        Assert.Equal(restored, code.Code.TrimEnd('\n')); // 복사 단추·글 선택이 쓰는 글도 이 되돌린 글이다

        Assert.True(answer.SqlActions!.CanApplyToEditor);
        Assert.True(await answer.SqlActions.ApplyToEditorAsync(code.Code, CancellationToken.None));
        var edit = Assert.Single(editor.Proposed);
        Assert.Equal(new TextRange(0, Statement.Length), edit.Range); // 지금 문장을 바꾼다
        Assert.StartsWith(restored, edit.NewText, StringComparison.Ordinal);
        Assert.Equal(AiTuningFlow.ApplyToEditorTitle, edit.Description);

        answer.SqlActions.OpenInNewTab(code.Code);
        var tab = Assert.Single(opened);
        Assert.Equal((AiTuningFlow.OpenInNewTabTitle, code.Code, (Guid?)ConnectionId), tab);

        editor.HasDocument = false;
        Assert.False(answer.SqlActions.CanApplyToEditor);
        Assert.False(await answer.SqlActions.ApplyToEditorAsync(code.Code, CancellationToken.None));
        Assert.Single(editor.Proposed);
    }

    private sealed class RecordingActions : IChatSqlActions
    {
        public bool CanApplyToEditor { get; set; } = true;

        public bool IsOtherConnection { get; set; }

        public List<string> Applied { get; } = [];

        public List<string> Opened { get; } = [];

        public Task<bool> ApplyToEditorAsync(string sql, CancellationToken ct)
        {
            Applied.Add(sql);
            return Task.FromResult(true);
        }

        public void OpenInNewTab(string sql) => Opened.Add(sql);
    }

    [Fact]
    public Task The_chat_view_shows_restored_sql_with_apply_open_and_copy_buttons_that_use_it() => HeadlessHost.Run(async () =>
    {
        var vault = new LiteralVault();
        vault.Add("'X'");
        var actions = new RecordingActions();
        var vm = new AiChatViewModel();
        vm.BeginTurn("지금 쿼리와 바꿔");
        vm.DisplayVault = vault;
        vm.SqlActions = actions;
        vm.Apply(new AiTextDelta("```sql\nSELECT * FROM EMP WHERE JOB = :v1\n```\n\n```\nplain :v1\n```"));
        vm.Apply(new AiFinal(null, null, "s"));
        vm.DisplayVault = null;
        vm.SqlActions = null;
        vm.AddAssistantText("```sql\nSELECT :v1 FROM DUAL\n```"); // 앱 안내 글: 되돌리지도 단추를 달지도 않는다

        var window = new Window { Width = 520, Height = 600, Content = new AiChatView { DataContext = vm } };
        window.Show();
        try
        {
            HeadlessHost.Pump(4);
            var views = window.GetVisualDescendants().OfType<MarkdownView>().ToList();
            Assert.Equal(2, views.Count);
            var buttons = views[0].GetVisualDescendants().OfType<Button>().ToList();
            var apply = Assert.Single(buttons, b => b.Name == "ApplyToEditorButton"); // SQL 블록에만(일반 블록엔 복사만)
            var open = Assert.Single(buttons, b => b.Name == "OpenInNewTabButton");
            Assert.Equal(2, buttons.Count(b => ToolTip.GetTip(b) is "코드를 복사합니다"));
            Assert.True(apply.IsEnabled);
            Assert.Empty(views[1].GetVisualDescendants().OfType<Button>().Where(b => b.Name is "ApplyToEditorButton" or "OpenInNewTabButton"));
            Assert.Contains(views[1].GetVisualDescendants().OfType<SelectableTextBlock>(), t => (t.Text ?? string.Concat(t.Inlines?.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text) ?? [])).Contains("SELECT :v1", StringComparison.Ordinal));

            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var copy = buttons.First(b => ToolTip.GetTip(b) is "코드를 복사합니다");
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await HeadlessHost.WaitUntil(() => actions.Applied.Count == 1);

            const string restored = "SELECT * FROM EMP WHERE JOB = 'X'";
            Assert.Equal(restored, actions.Applied.Single().TrimEnd('\n'));
            Assert.Equal(restored, actions.Opened.Single().TrimEnd('\n'));
            Assert.Equal(restored, (await window.Clipboard!.TryGetTextAsync())?.TrimEnd('\n'));

            // 활성 SQL 탭이 없어지면 단추가 꺼진다(다시 그리지 않아도 마우스가 들어오거나 다시 붙을 때 맞춘다).
            actions.CanApplyToEditor = false;
            MarkdownView.RefreshApply(apply, actions);
            Assert.False(apply.IsEnabled);
            Assert.Equal(MarkdownView.ApplyToEditorDisabledTip, ToolTip.GetTip(apply));

            actions.IsOtherConnection = true; // 탭은 있지만 답을 받은 접속의 탭이 아니다
            MarkdownView.RefreshApply(apply, actions);
            Assert.False(apply.IsEnabled);
            Assert.Equal(MarkdownView.ApplyToEditorOtherConnectionTip, ToolTip.GetTip(apply));

            // 왜 꺼졌는지는 꺼진 단추에 마우스를 올렸을 때 보여야 한다.
            ToolTip.SetShowDelay(apply, 0);
            window.MouseMove(apply.TranslatePoint(new Point(apply.Bounds.Width / 2, apply.Bounds.Height / 2), window)!.Value);
            await HeadlessHost.WaitUntil(() => ToolTip.GetIsOpen(apply), timeoutMs: 5000);
            Assert.False(apply.IsEnabled);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public Task Settings_view_has_the_mask_comments_checkbox_bound_to_the_setting() => HeadlessHost.Run(() =>
    {
        var page = new AiModelSettingsPage(new AiSettings { Driver = AiDriverKind.ClaudeCode, Model = "sonnet", MaskLiterals = true });
        var window = new Window { Width = 640, Height = 540, Content = new AiModelSettingsView { DataContext = page } };
        window.Show();
        try
        {
            var check = ((AiModelSettingsView)window.Content!).FindControl<CheckBox>("MaskCommentsCheck")!;
            Assert.False(check.IsChecked);
            check.IsChecked = true;
            Assert.True(page.MaskComments);
            Assert.True(page.ToSettings(new AiSettings()).MaskComments);
            Assert.True(new AiModelSettingsPage(new AiSettings { MaskComments = true }).MaskComments);
        }
        finally
        {
            window.Close();
        }
    });

    [Fact]
    public void New_korean_strings_have_english_entries()
    {
        foreach (var text in new[]
        {
            MarkdownView.ApplyToEditorText, MarkdownView.OpenInNewTabText, MarkdownView.ApplyToEditorTip, MarkdownView.ApplyToEditorDisabledTip, MarkdownView.ApplyToEditorOtherConnectionTip, MarkdownView.OpenInNewTabTip,
            AiTuningFlow.ApplyToEditorTitle, AiTuningFlow.OpenInNewTabTitle,
            "주석도 가리기 (값을 가릴 때 주석·힌트도 --c1 · /*c1*/ 로 바꿔 보냄)",
            "끄면 주석과 힌트는 업무 설명이므로 그대로 보냅니다. TO_CHAR 의 'YYYY-MM-DD' 같은 서식은 어느 쪽이든 가리지 않습니다.",
        })
        {
            Assert.True(LiteralTranslator.Table.ContainsKey(text), "literals-en 없음: " + text);
        }
    }
}
