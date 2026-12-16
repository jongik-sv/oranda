using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 설정 카드의 화면(한국어·영어)과, 실제 조립·관문·설정 창을 지나는 <c>change_setting</c>.
/// <c>ORANDA_RENDER_DIR</c> 가 있으면 카드의 라이트·다크 PNG(<c>setting-card-*.png</c>)를 그 폴더에 쓴다.
/// </summary>
[Collection("UiLanguage")]
public sealed class ChangeSettingCardViewTests
{
    private const string RunId = "run-view";

    /// <summary>앱 전체(조립·메인 창)와 카드를 받는 대화 창.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly IDisposable _attachment;

        public Rig(string language = "ko")
        {
            Shell = new ShellHarness();
            Settings = Shell.Get<SettingsService>();
            Shell.Get<IShellText>().SetLanguage(language);
            _attachment = Shell.Get<AssistantCardHost>().Attach(RunId, card =>
            {
                AddedOnUiThread = Dispatcher.UIThread.CheckAccess();
                Chat.AddCard(card);
            });
            Window = new Window { Width = 420, Height = 600, Content = new AiChatView { DataContext = Chat } };
            Window.Show();
            HeadlessHost.Settle(Window);
        }

        public ShellHarness Shell { get; }

        public SettingsService Settings { get; }

        public AiChatViewModel Chat { get; } = new();

        public Window Window { get; }

        public bool? AddedOnUiThread { get; private set; }

        public AssistantSettingCard Card => Assert.IsType<AssistantSettingCard>(Chat.Entries.OfType<ChatCardEntry>().Last().Card);

        /// <summary>다리처럼 UI 스레드 밖에서 실제 관문으로 부른다.</summary>
        public async Task<(bool IsError, JsonNode Json)> CallAsync(string key, string value)
        {
            var scope = new AgentRunScope(RunId, new ConnectionProfile("DEV", "scott", "h/s"), new AiContext("DEV", ConnectionEnvironment.Development, AiAccessLevel.Off)) { Assistant = true };
            var session = new AgentSession(scope) { Client = "test-client" };
            var gate = Shell.Get<IAgentGate>();
            var arguments = new JsonObject { [AssistantFields.Key] = key, [AssistantFields.Value] = value };
            var call = Task.Run(async () =>
            {
                Assert.False(Dispatcher.UIThread.CheckAccess());
                return await gate.CallToolAsync(session, AssistantToolNames.ChangeSetting, arguments, CancellationToken.None);
            });
            await HeadlessHost.WaitUntil(() => call.IsCompleted);
            var response = await call;
            HeadlessHost.Settle(Window);
            return (response.Result.IsError, JsonNode.Parse(response.Result.Text)!);
        }

        public async Task PressAsync(string button)
        {
            var target = Find<Button>(button);
            Assert.True(target.IsEffectivelyVisible && target.IsEffectivelyEnabled, button);
            var center = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), Window)!.Value;
            Window.MouseDown(center, MouseButton.Left);
            Window.MouseUp(center, MouseButton.Left);
            await HeadlessHost.WaitUntil(() => Card.State != SettingCardState.Working);
            HeadlessHost.Settle(Window);
        }

        public T Find<T>(string name)
            where T : Control => Window.GetVisualDescendants().OfType<T>().Last(c => c.Name == name);

        public bool Shows(string name) => Window.GetVisualDescendants().OfType<Control>().Any(c => c.Name == name && c.IsEffectivelyVisible);

        /// <summary>마지막 카드에서 보이는 글 전부(단추 글 포함).</summary>
        public IReadOnlyList<string> VisibleTexts() => VisibleTexts(^1);

        /// <summary>대화의 몇 번째 설정 카드에서 보이는 글 전부.</summary>
        public IReadOnlyList<string> VisibleTexts(Index card)
        {
            var root = Window.GetVisualDescendants().OfType<Border>().Where(b => b.Name == "SettingCard").ToList()[card];
            return [.. root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!)];
        }

        public void Render(string name)
        {
            if (Environment.GetEnvironmentVariable("ORANDA_RENDER_DIR") is not { Length: > 0 } dir)
            {
                return;
            }

            Directory.CreateDirectory(dir);
            try
            {
                foreach (var (variant, tone) in new[] { (ThemeVariant.Light, "light"), (ThemeVariant.Dark, "dark") })
                {
                    Application.Current!.RequestedThemeVariant = variant;
                    HeadlessHost.Settle(Window);
                    using var bitmap = new RenderTargetBitmap(new PixelSize((int)Window.Bounds.Width, (int)Window.Bounds.Height));
                    bitmap.Render(Window);
#pragma warning disable CS0618 // 렌더 확인용: 새 오버로드가 없는 헤드리스 비트맵
                    bitmap.Save(Path.Combine(dir, $"setting-card-{name}-{tone}.png"));
#pragma warning restore CS0618
                }
            }
            finally
            {
                Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
            }
        }

        public void Dispose()
        {
            _attachment.Dispose();
            Window.Close();
            Shell.Dispose();
            LiteralTranslator.Install(new ShellText(language: "ko"));
        }
    }

    private static bool HasHangul(string text) => text.Any(c => c is >= '가' and <= '힣');

    [Fact]
    public Task The_gate_reaches_the_handler_and_the_card_is_added_on_the_ui_thread() => HeadlessHost.Run(async () =>
    {
        using var rig = new Rig();

        var (isError, json) = await rig.CallAsync("editor.tabSize", "8");

        Assert.False(isError, json.ToJsonString());
        Assert.Equal(AssistantStatus.Changed, (string?)json["status"]);
        Assert.Equal("4", (string?)json["old"]);
        Assert.Equal("8", (string?)json["new"]);
        Assert.True(rig.AddedOnUiThread);
        Assert.Equal(8, rig.Settings.Current.Editor.TabSize);

        // 관문의 글 정리가 허용 범위를 지우지 않는다.
        (isError, json) = await rig.CallAsync("ui.panelFontSize", "90");
        Assert.True(isError);
        Assert.Equal(AgentErrorCodes.InvalidValue, (string?)json["code"]);
        Assert.Contains("8~32", (string?)json["error"], StringComparison.Ordinal);
        Assert.Contains("자동", (string?)json["error"], StringComparison.Ordinal);

        // 조립된 앱은 설정 창과 같은 글꼴 목록을 본다(어느 PC 에도 없는 이름이라 시험하는 PC 의 글꼴에 기대지 않는다).
        (isError, json) = await rig.CallAsync("editor.fontFamily", "qqzz no such font");
        Assert.True(isError);
        Assert.Equal(AgentErrorCodes.InvalidValue, (string?)json["code"]);
        Assert.Null(rig.Settings.Current.Editor.FontFamily);
    });

    [Fact]
    public Task The_audit_log_has_the_accepted_change_but_never_a_refused_value() => HeadlessHost.Run(async () =>
    {
        const string secret = "hunter2-secret";
        using var rig = new Rig();

        await rig.CallAsync("editor.tabSize", "8");
        await rig.CallAsync("editor.tabSize", secret);
        await rig.CallAsync("editor.fontFamily", secret);

        var entries = await rig.Shell.Get<IAgentAuditStore>().ListRecentAsync(10, null, CancellationToken.None);
        Assert.Equal(3, entries.Count);
        var accepted = entries[^1]; // 최신 먼저
        Assert.Equal("status=changed,key=editor.tabSize,old=4,new=8", accepted.Reason);
        Assert.Contains("value=<1 chars>", accepted.Arguments, StringComparison.Ordinal);
        Assert.All(entries, e => Assert.DoesNotContain(secret, JsonSerializer.Serialize(e), StringComparison.OrdinalIgnoreCase));
    });

    [Fact]
    public Task The_real_settings_window_stops_the_change_until_it_closes() => HeadlessHost.Run(async () =>
    {
        using var rig = new Rig();
        var window = new SettingsWindow { DataContext = new SettingsViewModel(rig.Settings, new ShellText(language: "ko")) };
        window.Show();
        HeadlessHost.Settle(window);

        var (isError, json) = await rig.CallAsync("editor.tabSize", "8");
        Assert.True(isError);
        Assert.Equal(AgentErrorCodes.SettingsWindowOpen, (string?)json["code"]);
        Assert.Equal(4, rig.Settings.Current.Editor.TabSize);
        Assert.Empty(rig.Chat.Entries);

        window.Close();
        HeadlessHost.Pump(2);
        (isError, json) = await rig.CallAsync("editor.tabSize", "8");
        Assert.False(isError, json.ToJsonString());
    });

    [Fact]
    public Task Undo_keeps_what_the_user_saved_in_the_settings_window() => HeadlessHost.Run(async () =>
    {
        using var rig = new Rig();
        await rig.CallAsync("editor.tabSize", "8");
        var vm = new SettingsViewModel(rig.Settings, new ShellText(language: "ko")) { TabSize = 2 };
        await vm.SaveAsync();
        Assert.Equal(2, rig.Settings.Current.Editor.TabSize);

        await rig.PressAsync("SettingCardUndo");

        Assert.Equal(2, rig.Settings.Current.Editor.TabSize);
        Assert.Contains("그 뒤에 값이 바뀌어 되돌리지 않았습니다.", rig.VisibleTexts());
    });

    [Theory]
    [InlineData("ko")]
    [InlineData("en")]
    public Task The_confirm_card_renders_and_its_buttons_work_while_the_ai_is_answering(string language) => HeadlessHost.Run(async () =>
    {
        using var rig = new Rig(language);
        rig.Chat.BeginTurn("질문");
        Assert.True(rig.Chat.IsRunning);

        var (isError, json) = await rig.CallAsync("history.maxAgeDays", "30");

        Assert.False(isError, json.ToJsonString());
        Assert.Equal(AssistantStatus.NeedsUser, (string?)json["status"]);
        Assert.Equal(180, rig.Settings.Current.History.MaxAgeDays);
        var texts = rig.VisibleTexts();
        string T(string key) => StringCatalog.Get(language, key)!;
        Assert.Contains(T("Ai.setting.card.confirm"), texts);
        Assert.Contains(T("Shell.settings.tab.history") + " · " + T("Shell.settings.maxAge"), texts);
        Assert.Contains("180 → 30", texts);
        Assert.Contains(T("Ai.setting.applies.prune"), texts);
        Assert.Contains(T("Ai.setting.lowerWarning.history"), texts);
        Assert.Contains(T("Ai.setting.card.apply"), texts);
        Assert.Contains(T("Ai.setting.card.cancel"), texts);
        Assert.False(rig.Shows("SettingCardUndo"));
        Assert.False(rig.Shows("SettingCardStatus"));
        Assert.Equal(language == "ko", texts.Any(HasHangul));
        rig.Render("confirm-" + language);

        await rig.PressAsync("SettingCardApply");

        Assert.Equal(30, rig.Settings.Current.History.MaxAgeDays);
        Assert.False(rig.Shows("SettingCardApply"));
        Assert.False(rig.Shows("SettingCardCancel"));
        texts = rig.VisibleTexts();
        Assert.Contains(T("Ai.setting.card.applied"), texts);
        Assert.Contains(T("Ai.setting.card.recordsStayDeleted"), texts);
        Assert.Equal(language == "ko", texts.Any(HasHangul));
        rig.Render("applied-" + language);

        await rig.PressAsync("SettingCardUndo");

        Assert.Equal(180, rig.Settings.Current.History.MaxAgeDays);
        Assert.False(rig.Shows("SettingCardButtons"));
        Assert.Contains(T("Ai.setting.card.undone"), rig.VisibleTexts());
    });

    [Fact]
    public Task Cancel_hides_the_buttons() => HeadlessHost.Run(async () =>
    {
        using var rig = new Rig();
        await rig.CallAsync("history.maxAgeDays", "30");

        await rig.PressAsync("SettingCardCancel");

        Assert.False(rig.Shows("SettingCardButtons"));
        Assert.Contains("설정을 바꾸지 않았습니다", rig.VisibleTexts());
        Assert.Equal(180, rig.Settings.Current.History.MaxAgeDays);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task A_language_change_reaches_the_cards_that_were_already_in_the_chat(bool inSettingsWindow) => HeadlessHost.Run(async () =>
    {
        using var rig = new Rig();
        await SwitchAsync("ko");

        // 바꾼 뒤 되돌리지 못한 카드(알림이 보인다)
        await rig.CallAsync("editor.tabSize", "8");
        await rig.Settings.UpdateAsync(s => s with { Editor = s.Editor with { TabSize = 2 } });
        await rig.PressAsync("SettingCardUndo");
        // 답을 기다리는 확인 카드(기록 삭제 경고가 보인다)
        await rig.CallAsync("history.maxAgeDays", "30");
        var cards = rig.Chat.Entries.Count;
        AssertTexts("ko");

        await SwitchAsync("en");
        AssertTexts("en");

        await SwitchAsync("ko");
        AssertTexts("ko");

        void AssertTexts(string language)
        {
            string T(string key) => StringCatalog.Get(language, key)!;
            Assert.Equal(
                [T("Ai.setting.card.applied"), T("Shell.settings.tab.editor") + " · " + T("Shell.settings.tabSize"), "4 → 8", T("Ai.setting.card.undoMoved"), T("Ai.setting.card.undo")],
                rig.VisibleTexts(cards - 2));
            Assert.Equal(
                [T("Ai.setting.card.confirm"), T("Shell.settings.tab.history") + " · " + T("Shell.settings.maxAge"), "180 → 30", T("Ai.setting.applies.prune"),
                    T("Ai.setting.lowerWarning.history"), T("Ai.setting.card.cancel"), T("Ai.setting.card.apply")],
                rig.VisibleTexts(cards - 1));
        }

        async Task SwitchAsync(string language)
        {
            if (inSettingsWindow)
            {
                var vm = new SettingsViewModel(rig.Settings, rig.Shell.Get<IShellText>());
                vm.SelectedLanguage = vm.Languages.Single(l => l.Code == language);
                await vm.SaveAsync();
            }
            else
            {
                await rig.CallAsync("ui.language", language);
            }

            await HeadlessHost.WaitUntil(() => LiteralTranslator.Language == language);
            HeadlessHost.Settle(rig.Window);
        }
    });

    [Fact]
    public Task The_card_that_changes_the_language_follows_it_both_ways() => HeadlessHost.Run(async () =>
    {
        using var rig = new Rig();
        await rig.CallAsync("ui.language", "한국어");
        HeadlessHost.Settle(rig.Window);

        var (isError, json) = await rig.CallAsync("ui.language", "영어");

        Assert.False(isError, json.ToJsonString());
        Assert.Equal("en", LiteralTranslator.Language);
        Assert.Equal("Language", (string?)json["label"]);
        var texts = rig.VisibleTexts();
        Assert.Contains(StringCatalog.Get("en", "Ai.setting.card.applied")!, texts);
        Assert.Contains(StringCatalog.Get("en", "Ai.setting.card.undo")!, texts);
        await HeadlessHost.WaitUntil(() => FirstMenu(rig) == "_File"); // 카드만이 아니라 메인 창도 따라간다

        await rig.PressAsync("SettingCardUndo");

        Assert.Equal("ko", LiteralTranslator.Language);
        Assert.Contains("설정을 되돌렸습니다", rig.VisibleTexts());
        await HeadlessHost.WaitUntil(() => FirstMenu(rig) == "파일(_F)");

        static string? FirstMenu(Rig r) => r.Shell.Window.Menus.Items.OfType<MenuItem>().First().Header as string;
    });
}
