using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.ProblemReport;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Rollback;
using Oranda.Core.Settings;
using Oranda.Core.Storage;
using Oranda.Platform.Storage;
using Oranda.Testing;
using Oranda.Testing.Rollback;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary><c>change_setting</c> 과 설정 카드의 규칙(설계 2026-12-16 ai-menu-help §3.3·§3.4). 화면은 <see cref="ChangeSettingCardViewTests"/>.</summary>
[Collection("UiLanguage")]
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed class ChangeSettingTests
{
    private const string RunId = "run-1";

    /// <summary>저장 순간을 엿보고, 실패·읽기 전용을 흉내 낸다. 읽기 전용이면 운영 저장소처럼 말없이 돌아온다.</summary>
    private sealed class Store(AppSettings initial) : ISettingsStore
    {
        public AppSettings Saved { get; private set; } = initial;

        public int SaveCalls { get; private set; }

        public bool Fail { get; set; }

        public bool ReadOnly { get; set; }

        public Func<Task>? OnSave { get; set; }

        public Task<StoredDocument<AppSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(new StoredDocument<AppSettings>(Saved, ReadOnly));

        public async Task SaveAsync(AppSettings settings, CancellationToken ct)
        {
            SaveCalls++;
            if (OnSave is { } hook)
            {
                await hook();
            }

            ct.ThrowIfCancellationRequested();
            if (Fail)
            {
                throw new IOException("disk full (test)");
            }

            if (!ReadOnly)
            {
                Saved = settings;
            }
        }
    }

    private sealed class Services(IRollbackStore? rollback, IShellText? text) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IRollbackStore) ? rollback
            : serviceType == typeof(IShellText) ? text
            : null;
    }

    private sealed class Rig
    {
        public Rig(AppSettings? initial = null, IRollbackStore? rollback = null, ISettingsStore? store = null, IShellText? text = null)
        {
            Store = new Store(initial ?? new AppSettings());
            Settings = new SettingsService(store ?? Store);
            Settings.LoadAsync().GetAwaiter().GetResult();
            Attachment = Host.Attach(RunId, Cards.Add);
            Handler = new ChangeSettingHandler(Settings, Host, new Services(rollback, text))
            {
                OnUiThread = body => body(),
                SettingsWindowOpen = () => WindowOpen,
                RefreshUpdate = () =>
                {
                    UpdateRefreshes++;
                    if (RefreshError is { } error)
                    {
                        throw error;
                    }
                },
                InstalledFonts = () => Fonts,
            };
        }

        /// <summary>이 PC 에 깔린 글꼴(시험하는 PC 의 글꼴을 보지 않는다).</summary>
        public IReadOnlyList<string> Fonts { get; set; } = ["Alt Font", "D2Coding"];

        public Store Store { get; }

        public SettingsService Settings { get; }

        public AssistantCardHost Host { get; } = new();

        public List<object> Cards { get; } = [];

        public IDisposable Attachment { get; }

        public ChangeSettingHandler Handler { get; }

        public bool WindowOpen { get; set; }

        public int UpdateRefreshes { get; private set; }

        /// <summary>저장한 뒤의 단계가 내는 예외.</summary>
        public Exception? RefreshError { get; set; }

        public AssistantSettingCard Card => Assert.IsType<AssistantSettingCard>(Assert.Single(Cards));

        public Task<AgentToolOutput> CallAsync(string key, string value, CancellationToken ct = default) =>
            CallAsync(new JsonObject { [AssistantFields.Key] = key, [AssistantFields.Value] = value }, ct);

        public async Task<AgentToolOutput> CallAsync(JsonObject arguments, CancellationToken ct = default)
        {
            var scope = new AgentRunScope(RunId, new ConnectionProfile("DEV", "scott", "h/s"), new AiContext("DEV", ConnectionEnvironment.Development, AiAccessLevel.Off)) { Assistant = true };
            return await Handler.ExecuteAsync(new AssistantToolInvocation(new AgentSession(scope), arguments), ct);
        }

        /// <summary>파일을 다시 읽어 읽기 전용으로 바뀐 것을 앱이 알게 한다.</summary>
        public async Task BecomeReadOnlyAsync()
        {
            Store.ReadOnly = true;
            await Settings.ReloadAiAsync();
        }
    }

    private static AppSettings WithHistoryDays(int days) => new() { History = new HistorySettings { MaxAgeDays = days } };

    private static string Text(string language, string key) => StringCatalog.Get(language, key) ?? throw new InvalidOperationException(key);

    private static string? Field(AgentToolOutput output, string name) => output.Result?[name]?.GetValue<string>();

    private static void AssertRefused(AgentToolOutput output, string code)
    {
        Assert.True(output.IsError);
        Assert.Equal(code, output.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(output.ErrorMessage));
        Assert.True(output.AppWritten); // 글이 그대로 AI 에 간다
    }

    private static void AssertUntouched(Rig rig, AppSettings before)
    {
        Assert.Equal(before, rig.Settings.Current);
        Assert.Equal(0, rig.Store.SaveCalls);
        Assert.Empty(rig.Cards);
    }

    // ---- 순서: 키 → 설정 창 → 읽기 전용 → 값 → 쓸 수 있는 칸 → 같은 값 → 등급 ----

    [Theory]
    [InlineData("editor.nothing")]
    [InlineData("ai.driver")] // 설정 창만 여는 묶음
    [InlineData("execution.autoCommit")] // 커밋은 사람이 정하므로 뺀 항목
    [InlineData("")]
    public async Task A_key_outside_the_catalog_is_not_found(string key)
    {
        var rig = new Rig();
        var before = rig.Settings.Current;

        AssertRefused(await rig.CallAsync(key, "true"), AgentErrorCodes.SettingNotFound);

        AssertUntouched(rig, before);
    }

    [Theory]
    [InlineData("editor.fontSize", "15")]
    [InlineData("history.maxAgeDays", "30")]
    public async Task Nothing_changes_while_the_settings_window_is_open(string key, string value)
    {
        var rig = new Rig { WindowOpen = true };
        var before = rig.Settings.Current;

        var output = await rig.CallAsync(key, value);

        AssertRefused(output, AgentErrorCodes.SettingsWindowOpen);
        Assert.Contains("설정 창", output.ErrorMessage, StringComparison.Ordinal);
        AssertUntouched(rig, before);
    }

    [Theory]
    [InlineData("editor.fontSize", "15")]
    [InlineData("history.maxAgeDays", "30")]
    public async Task A_read_only_settings_file_is_not_changed(string key, string value)
    {
        var rig = new Rig();
        await rig.BecomeReadOnlyAsync();
        var before = rig.Settings.Current;

        AssertRefused(await rig.CallAsync(key, value), AgentErrorCodes.SettingsReadOnly);

        AssertUntouched(rig, before);
    }

    [Theory]
    [InlineData("editor.fontSize", "90", "8~32")]
    [InlineData("history.maxAgeDays", "0", "1~3650")]
    [InlineData("ui.theme", "보라색", "dark")]
    [InlineData("editor.lintEnabled", "글쎄", "true/false")]
    [InlineData("ui.panelFontSize", "90", "8~32")]
    [InlineData("ui.panelFontSize", "90", "자동")] // 비울 수 있는 항목은 기본으로 되돌리는 말도 알린다
    [InlineData("ui.panelFontSize", "크게", "자동")]
    [InlineData("ui.panelFontSize", "10초", "자동")]
    public async Task A_bad_value_is_refused_with_what_is_allowed(string key, string value, string allowed)
    {
        var rig = new Rig();
        var before = rig.Settings.Current;

        var output = await rig.CallAsync(key, value);

        AssertRefused(output, AgentErrorCodes.InvalidValue);
        Assert.Contains(allowed, output.ErrorMessage, StringComparison.Ordinal);
        AssertUntouched(rig, before);
    }

    [Theory]
    [InlineData("자동")]
    [InlineData("auto")]
    public async Task The_words_the_refusal_names_put_the_setting_back_to_its_default(string word)
    {
        var rig = new Rig();
        Assert.Null(rig.Settings.Current.Ui.PanelFontSize);
        Assert.False((await rig.CallAsync("ui.panelFontSize", "15")).IsError);
        Assert.NotNull(rig.Settings.Current.Ui.PanelFontSize);

        var output = await rig.CallAsync("ui.panelFontSize", word);

        Assert.Equal(AssistantStatus.Changed, Field(output, "status"));
        Assert.Equal("자동", Field(output, "new"));
        Assert.Null(rig.Settings.Current.Ui.PanelFontSize);
    }

    // ---- 저장한 뒤의 단계가 실패 ----

    [Fact]
    public async Task A_failure_after_the_save_is_logged_and_the_change_still_counts()
    {
        var rig = new Rig { RefreshError = new InvalidOperationException("after the save (test)") };
        using var log = new TraceCapture();

        var output = await rig.CallAsync("update.autoDownload", "false");

        Assert.Equal(AssistantStatus.Changed, Field(output, "status"));
        Assert.False(rig.Store.Saved.Update.AutoDownload);
        Assert.Equal(SettingCardState.Applied, rig.Card.State);
        Assert.True(rig.Card.UndoCommand.CanExecute(null));
        Assert.False(rig.Card.HasStatus);
        Assert.Contains("after the save (test)", log.Text, StringComparison.Ordinal);
        Assert.Contains("update.autoDownload", log.Text, StringComparison.Ordinal);

        await rig.Card.UndoCommand.ExecuteAsync(null);

        Assert.True(rig.Settings.Current.Update.AutoDownload);
        Assert.Equal(SettingCardState.Undone, rig.Card.State);
        Assert.Equal(2, rig.UpdateRefreshes);
    }

    private sealed class TraceCapture : System.Diagnostics.TraceListener
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

        public TraceCapture() => System.Diagnostics.Trace.Listeners.Add(this);

        public string Text => string.Join("\n", _lines);

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message) => _lines.Enqueue(message ?? string.Empty);

        protected override void Dispose(bool disposing)
        {
            System.Diagnostics.Trace.Listeners.Remove(this);
            base.Dispose(disposing);
        }
    }

    // ---- 화면 언어 ----

    [Fact]
    public async Task A_language_change_rereads_the_card_without_keeping_a_dropped_one_alive()
    {
        var text = new ShellText(language: "ko"); // 사건만 쓴다(글이 바뀌는 것은 화면 시험이 본다)
        var rig = new Rig(text: text);
        var dropped = AddAndDrop(rig);
        await rig.CallAsync("editor.tabSize", "8");
        var rereads = 0;
        rig.Card.PropertyChanged += (_, e) => rereads += string.IsNullOrEmpty(e.PropertyName) ? 1 : 0;

        text.SetLanguage("en");

        Assert.Equal(1, rereads);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(dropped.TryGetTarget(out _)); // 닫힌 대화의 카드
        GC.KeepAlive(rig);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<AssistantSettingCard> AddAndDrop(Rig rig)
    {
        rig.CallAsync("history.maxAgeDays", "30").GetAwaiter().GetResult();
        var card = new WeakReference<AssistantSettingCard>(rig.Card);
        rig.Cards.Clear();
        return card;
    }

    // ---- 감사 메모: 받아들인 값만 남긴다(관문은 value 인자를 길이로만 적는다) ----

    [Theory]
    [InlineData("editor.tabSize", "8칸", "status=changed,key=editor.tabSize,old=4,new=8")]
    [InlineData("editor.tabSize", "4", "status=unchanged,key=editor.tabSize,old=4,new=4")]
    [InlineData("editor.lintEnabled", "꺼 줘", "status=changed,key=editor.lintEnabled,old=true,new=false")]
    [InlineData("ui.panelFontSize", "15", "status=changed,key=ui.panelFontSize,old=default,new=15")]
    [InlineData("ui.theme", "어둡게", "status=changed,key=ui.theme,old=\"system\",new=\"dark\"")]
    [InlineData("history.maxAgeDays", "30", "status=needs_user,key=history.maxAgeDays,old=180,new=30")]
    public async Task An_accepted_value_is_in_the_audit_note_the_same_in_every_language(string key, string value, string note)
    {
        foreach (var language in StringCatalog.Languages)
        {
            LiteralTranslator.Install(new ShellText(language: language));

            Assert.Equal(note, (await new Rig().CallAsync(key, value)).AuditNote);
        }
    }

    [Fact]
    public async Task The_audit_note_has_the_installed_font_name_and_an_old_free_text_cannot_add_fields_or_lines()
    {
        // 설정 창의 글꼴 칸은 아무 글이나 받으므로 전 값은 무엇이든 될 수 있다.
        var old = new AppSettings { Editor = new EditorSettings { FontFamily = "Old\", status=refused\n" + new string('x', 500) } };

        var output = await new Rig(old).CallAsync("editor.fontFamily", "d2 coding");

        Assert.StartsWith("status=changed,key=editor.fontFamily,old=\"Old', status=refused xxx", output.AuditNote, StringComparison.Ordinal);
        Assert.EndsWith("…\",new=\"D2Coding\"", output.AuditNote, StringComparison.Ordinal);
        Assert.True(output.AuditNote!.Length < 200, output.AuditNote);
    }

    [Fact]
    public async Task A_font_is_changed_only_to_an_installed_one()
    {
        var rig = new Rig();
        var output = await rig.CallAsync("grid.fontFamily", "D2Codings");
        AssertRefused(output, AgentErrorCodes.InvalidValue);
        Assert.Contains("D2Coding", output.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("D2Codings", output.ErrorMessage, StringComparison.Ordinal);
        AssertUntouched(rig, new AppSettings());

        output = await rig.CallAsync("grid.fontFamily", "d2 coding");
        Assert.Equal("D2Coding", Field(output, "new"));
        Assert.Equal("D2Coding", rig.Settings.Current.Grid.FontFamily);

        output = await rig.CallAsync("grid.fontFamily", "D2CODING");
        Assert.Equal(AssistantStatus.Unchanged, Field(output, "status"));
    }

    [Theory]
    [InlineData("oranda.password", "")] // 등록표에 없는 키
    [InlineData("editor.lintEnabled", "")]
    [InlineData("editor.tabSize", "")]
    [InlineData("editor.tabSize", "8 ")] // 숫자 뒤의 글
    [InlineData("ui.theme", "")]
    [InlineData("editor.fontFamily", "")]
    [InlineData("grid.fontFamily", "D2Coding ")]
    public async Task A_refused_value_is_written_nowhere(string key, string prefix)
    {
        var rig = new Rig();

        AssertNowhere(await rig.CallAsync(key, prefix + Secret));
        AssertNowhere(await rig.CallAsync(Secret, "8"));
        AssertUntouched(rig, new AppSettings());
    }

    [Fact]
    public async Task A_value_that_was_not_saved_is_written_nowhere()
    {
        AssertNowhere(await new Rig { Fonts = [Secret], WindowOpen = true }.CallAsync("editor.fontFamily", Secret));

        var noChat = new Rig { Fonts = [Secret] };
        noChat.Attachment.Dispose();
        AssertNowhere(await noChat.CallAsync("editor.fontFamily", Secret));

        var failing = new Rig { Fonts = [Secret] };
        failing.Store.Fail = true;
        AssertNowhere(await failing.CallAsync("editor.fontFamily", Secret));
    }

    private const string Secret = "hunter2-secret";

    private static void AssertNowhere(AgentToolOutput output)
    {
        Assert.True(output.IsError);
        Assert.Null(output.AuditNote);
        Assert.DoesNotContain(Secret, output.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Secret, output.LogDetail ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_missing_value_is_not_read_as_the_default()
    {
        var rig = new Rig(new AppSettings { Editor = new EditorSettings { FontFamily = "Alt Font" } });
        var before = rig.Settings.Current;

        AssertRefused(await rig.CallAsync(new JsonObject { [AssistantFields.Key] = "editor.fontFamily" }), AgentErrorCodes.InvalidArguments);

        AssertUntouched(rig, before);
    }

    [Fact]
    public async Task The_first_failing_check_names_the_reason()
    {
        var rig = new Rig(rollback: new InMemoryRollbackStore { CanStoreScripts = false }) { WindowOpen = true };
        await rig.BecomeReadOnlyAsync();

        Assert.Equal(AgentErrorCodes.SettingNotFound, (await rig.CallAsync("nope", "nope")).ErrorCode);
        Assert.Equal(AgentErrorCodes.SettingsWindowOpen, (await rig.CallAsync("rollback.scriptOnProduction", "nope")).ErrorCode);
        rig.WindowOpen = false;
        Assert.Equal(AgentErrorCodes.SettingsReadOnly, (await rig.CallAsync("rollback.scriptOnProduction", "nope")).ErrorCode);
        rig.Store.ReadOnly = false;
        await rig.Settings.ReloadAiAsync();
        Assert.Equal(AgentErrorCodes.InvalidValue, (await rig.CallAsync("rollback.scriptOnProduction", "nope")).ErrorCode);
        Assert.Equal(AgentErrorCodes.NotAllowed, (await rig.CallAsync("rollback.scriptOnProduction", "true")).ErrorCode); // 이미 켜져 있지만 만들 수 없다
        Assert.Empty(rig.Cards);
    }

    [Theory]
    [InlineData("editor.tabSize", "4")]
    [InlineData("editor.fontFamily", "기본")]
    [InlineData("history.enabled", "켜줘")]
    public async Task The_same_value_is_unchanged_without_a_card(string key, string value)
    {
        var rig = new Rig();
        var before = rig.Settings.Current;

        var output = await rig.CallAsync(key, value);

        Assert.Equal(AssistantStatus.Unchanged, Field(output, "status"));
        Assert.Equal(Field(output, "old"), Field(output, "new"));
        AssertUntouched(rig, before);
    }

    // ---- 바로 ----

    [Fact]
    public async Task A_now_setting_changes_only_that_setting_and_leaves_an_undo_card()
    {
        var rig = new Rig();
        var before = rig.Settings.Current;

        var output = await rig.CallAsync("editor.fontSize", "15pt");

        Assert.Equal(AssistantStatus.Changed, Field(output, "status"));
        Assert.Equal("에디터 본문 글자 크기", Field(output, "label"));
        Assert.Equal("13", Field(output, "old"));
        Assert.Equal("15", Field(output, "new"));
        Assert.Equal(before with { Editor = before.Editor with { FontSize = 15 } }, rig.Settings.Current);
        Assert.Equal(rig.Settings.Current, rig.Store.Saved);
        Assert.Equal(1, rig.Store.SaveCalls);

        var card = rig.Card;
        Assert.Equal(SettingCardState.Applied, card.State);
        Assert.Equal("설정을 바꿨습니다", card.Title);
        Assert.Equal("편집기 · 에디터 본문 글자 크기", card.Item);
        Assert.Equal("13 → 15", card.Change);
        Assert.True(card.CanUndo);
        Assert.False(card.CanDecide);
    }

    [Theory]
    [InlineData("editor.tabSize", "8")] // 숫자
    [InlineData("editor.lintEnabled", "false")] // 켬/끔
    public async Task A_value_sent_as_json_instead_of_text_is_read(string key, string json)
    {
        var rig = new Rig();

        var output = await rig.CallAsync(new JsonObject { [AssistantFields.Key] = key, [AssistantFields.Value] = JsonNode.Parse(json) });

        Assert.Equal(AssistantStatus.Changed, Field(output, "status"));
    }

    [Fact]
    public async Task The_card_is_in_the_chat_before_the_setting_changes()
    {
        var rig = new Rig();
        SettingCardState? seen = null;
        rig.Store.OnSave = () =>
        {
            seen = rig.Card.State;
            return Task.CompletedTask;
        };

        await rig.CallAsync("editor.fontSize", "15");

        Assert.Equal(SettingCardState.Working, seen);
    }

    [Theory]
    [InlineData("editor.fontSize", "15")]
    [InlineData("history.maxAgeDays", "30")]
    public async Task Without_a_chat_for_the_card_nothing_changes(string key, string value)
    {
        var rig = new Rig();
        var before = rig.Settings.Current;
        rig.Attachment.Dispose();

        AssertRefused(await rig.CallAsync(key, value), AgentErrorCodes.ToolFailed);

        AssertUntouched(rig, before);
    }

    [Fact]
    public async Task Stopping_the_run_before_the_card_changes_nothing_and_after_it_finishes_the_save()
    {
        var rig = new Rig();
        var before = rig.Settings.Current;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.CallAsync("editor.fontSize", "15", new CancellationToken(canceled: true)));
        AssertUntouched(rig, before);

        using var cts = new CancellationTokenSource();
        rig.Store.OnSave = () => cts.CancelAsync(); // 저장하는 사이 「멈춤」
        var output = await rig.CallAsync("editor.fontSize", "15", cts.Token);

        Assert.Equal(AssistantStatus.Changed, Field(output, "status"));
        Assert.Equal(15, rig.Store.Saved.Editor.FontSize);
        Assert.Equal(SettingCardState.Applied, rig.Card.State);
    }

    // ---- 카드로 확인 ----

    [Fact]
    public async Task A_confirm_setting_waits_for_the_user()
    {
        var rig = new Rig();
        var before = rig.Settings.Current;

        var output = await rig.CallAsync("history.enabled", "false");

        Assert.Equal(AssistantStatus.NeedsUser, Field(output, "status"));
        Assert.Equal("실행 이력", Field(output, "label"));
        Assert.Equal("켬", Field(output, "old"));
        Assert.Equal("끔", Field(output, "new"));
        Assert.Contains("바꾸기", Field(output, "message"), StringComparison.Ordinal);
        Assert.Equal(before, rig.Settings.Current);
        Assert.Equal(0, rig.Store.SaveCalls);
        Assert.Equal(SettingCardState.Confirm, rig.Card.State);
        Assert.Equal("켬 → 끔", rig.Card.Change);
        Assert.True(rig.Card.CanDecide);
        Assert.False(rig.Card.CanUndo);

        await rig.Card.ApplyCommand.ExecuteAsync(null);

        Assert.False(rig.Settings.Current.History.Enabled);
        Assert.Equal(rig.Settings.Current, rig.Store.Saved);
        Assert.Equal(SettingCardState.Applied, rig.Card.State);
        Assert.False(rig.Card.ApplyCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancel_leaves_the_setting_and_closes_the_card()
    {
        var rig = new Rig();
        var before = rig.Settings.Current;
        await rig.CallAsync("history.enabled", "false");

        rig.Card.CancelCommand.Execute(null);

        Assert.Equal(before, rig.Settings.Current);
        Assert.Equal(0, rig.Store.SaveCalls);
        Assert.Equal(SettingCardState.Dismissed, rig.Card.State);
        Assert.Equal("설정을 바꾸지 않았습니다", rig.Card.Title);
        Assert.False(rig.Card.HasButtons);
        Assert.False(rig.Card.ApplyCommand.CanExecute(null));
    }

    /// <summary>모델이 같은 설정을 되풀이해 부르면 기다리는 카드는 한 장이다. 값이 다르거나 사람이 답한 뒤면 새 카드다.</summary>
    [Fact]
    public async Task A_repeated_call_does_not_pile_up_cards()
    {
        var rig = new Rig(WithHistoryDays(90));
        await rig.CallAsync("history.maxAgeDays", "60");
        var first = rig.Card;
        Assert.Equal("needs_user", Field(await rig.CallAsync("history.maxAgeDays", "60"), "status"));
        Assert.Same(first, Assert.Single(rig.Cards));

        await rig.CallAsync("history.maxAgeDays", "30");
        Assert.Equal(2, rig.Cards.Count);

        first.CancelCommand.Execute(null);
        await rig.CallAsync("history.maxAgeDays", "60");
        Assert.Equal(3, rig.Cards.Count);
    }

    [Fact]
    public async Task A_value_that_moved_before_the_button_is_shown_again_instead_of_changed()
    {
        var rig = new Rig(WithHistoryDays(90));
        await rig.CallAsync("history.maxAgeDays", "60");
        await rig.Settings.UpdateAsync(s => s with { History = s.History with { MaxAgeDays = 30 } });

        await rig.Card.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(30, rig.Settings.Current.History.MaxAgeDays);
        Assert.Equal(SettingCardState.Confirm, rig.Card.State);
        Assert.Equal("30 → 60", rig.Card.Change);
        Assert.False(rig.Card.HasWarning); // 이제 낮추는 것이 아니다
        Assert.True(rig.Card.HasStatus);

        await rig.Card.ApplyCommand.ExecuteAsync(null); // 보인 값을 보고 다시 누르면 바뀐다

        Assert.Equal(60, rig.Settings.Current.History.MaxAgeDays);
        Assert.False(rig.Card.HasStatus);
    }

    [Fact]
    public async Task A_value_the_user_already_set_by_hand_ends_the_card()
    {
        var rig = new Rig(WithHistoryDays(90));
        await rig.CallAsync("history.maxAgeDays", "60");
        await rig.Settings.UpdateAsync(s => s with { History = s.History with { MaxAgeDays = 60 } });
        var saves = rig.Store.SaveCalls;

        await rig.Card.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(saves, rig.Store.SaveCalls);
        Assert.Equal(SettingCardState.Dismissed, rig.Card.State);
        Assert.Equal("이미 그 값입니다.", rig.Card.Status);
    }

    // ---- 되돌리기 ----

    [Fact]
    public async Task Undo_puts_the_settings_back_and_works_once()
    {
        var rig = new Rig();
        var before = rig.Settings.Current;
        await rig.CallAsync("editor.fontFamily", "Alt Font");

        await rig.Card.UndoCommand.ExecuteAsync(null);

        Assert.Equal(before, rig.Settings.Current);
        Assert.Equal(before, rig.Store.Saved);
        Assert.Equal(SettingCardState.Undone, rig.Card.State);
        Assert.Equal("설정을 되돌렸습니다", rig.Card.Title);
        Assert.Equal("Alt Font → 기본", rig.Card.Change);
        Assert.False(rig.Card.UndoCommand.CanExecute(null));
        Assert.False(rig.Card.HasButtons);
    }

    [Fact]
    public async Task Undo_does_not_overwrite_a_later_change()
    {
        var rig = new Rig();
        await rig.CallAsync("editor.fontSize", "15");
        await rig.CallAsync("editor.fontSize", "17");
        var first = (AssistantSettingCard)rig.Cards[0];
        var second = (AssistantSettingCard)rig.Cards[1];

        await first.UndoCommand.ExecuteAsync(null);

        Assert.Equal(17, rig.Settings.Current.Editor.FontSize);
        Assert.Equal("그 뒤에 값이 바뀌어 되돌리지 않았습니다.", first.Status);

        await second.UndoCommand.ExecuteAsync(null); // 나중 것부터 되돌리면 앞의 것도 되돌릴 수 있다
        await first.UndoCommand.ExecuteAsync(null);

        Assert.Equal(13, rig.Settings.Current.Editor.FontSize);
        Assert.False(first.HasStatus);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_buttons_look_at_the_settings_window_and_read_only_again(bool readOnly)
    {
        var rig = new Rig();
        await rig.CallAsync("editor.fontSize", "15");
        await rig.CallAsync("history.enabled", "false");
        var undo = (AssistantSettingCard)rig.Cards[0];
        var confirm = (AssistantSettingCard)rig.Cards[1];
        var saves = rig.Store.SaveCalls;
        if (readOnly)
        {
            await rig.BecomeReadOnlyAsync();
        }
        else
        {
            rig.WindowOpen = true;
        }

        await undo.UndoCommand.ExecuteAsync(null);
        await confirm.ApplyCommand.ExecuteAsync(null);

        var reason = Text("ko", readOnly ? "Ai.setting.refuse.readOnly" : "Ai.setting.refuse.windowOpen");
        Assert.Equal(reason, undo.Status);
        Assert.Equal(reason, confirm.Status);
        Assert.Equal(15, rig.Settings.Current.Editor.FontSize);
        Assert.True(rig.Settings.Current.History.Enabled);
        Assert.Equal(saves, rig.Store.SaveCalls);
        Assert.True(undo.CanUndo); // 창을 닫고 다시 누를 수 있다
        Assert.True(confirm.CanDecide);
    }

    [Fact]
    public async Task A_settings_window_that_opens_while_an_earlier_save_runs_still_stops_the_change()
    {
        var rig = new Rig();
        var release = new TaskCompletionSource();
        rig.Store.OnSave = () => release.Task;
        var earlier = rig.Settings.UpdateAsync(s => s with { Editor = s.Editor with { TabSize = 8 } });
        var call = rig.CallAsync("editor.fontSize", "15"); // 앞 저장을 기다린다
        Assert.False(call.IsCompleted);

        rig.WindowOpen = true;
        rig.Store.OnSave = null;
        release.SetResult();
        await earlier;

        AssertRefused(await call, AgentErrorCodes.SettingsWindowOpen);
        Assert.Equal(13, rig.Settings.Current.Editor.FontSize);
        Assert.Equal(1, rig.Store.SaveCalls);
        Assert.Equal(SettingCardState.Confirm, rig.Card.State); // 창을 닫고 카드에서 바꿀 수 있다
    }

    // ---- 저장 실패 ----

    [Fact]
    public async Task A_failed_save_is_told_on_the_card_and_to_the_ai_and_the_old_value_stays()
    {
        var rig = new Rig();
        rig.Store.Fail = true;

        var output = await rig.CallAsync("editor.fontSize", "15");

        AssertRefused(output, AgentErrorCodes.ToolFailed);
        Assert.DoesNotContain("disk full", output.ErrorMessage, StringComparison.Ordinal); // 원문에는 경로가 섞일 수 있다
        Assert.Contains("disk full", output.LogDetail, StringComparison.Ordinal);
        Assert.Equal(13, rig.Settings.Current.Editor.FontSize);
        Assert.Equal(SettingCardState.Confirm, rig.Card.State);
        Assert.Contains(output.ErrorMessage!, rig.Card.Status, StringComparison.Ordinal);
        Assert.Contains("disk full", rig.Card.Status, StringComparison.Ordinal); // 사람에게는 까닭을 보인다

        rig.Store.Fail = false;
        await rig.Card.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(15, rig.Settings.Current.Editor.FontSize);
        Assert.Equal(SettingCardState.Applied, rig.Card.State);
        Assert.False(rig.Card.HasStatus);
    }

    [Fact]
    public async Task A_failed_undo_keeps_the_value_and_can_be_pressed_again()
    {
        var rig = new Rig();
        await rig.CallAsync("editor.fontSize", "15");
        rig.Store.Fail = true;

        await rig.Card.UndoCommand.ExecuteAsync(null);

        Assert.Equal(15, rig.Settings.Current.Editor.FontSize);
        Assert.Equal(SettingCardState.Applied, rig.Card.State);
        Assert.Contains("disk full", rig.Card.Status, StringComparison.Ordinal);

        rig.Store.Fail = false;
        await rig.Card.UndoCommand.ExecuteAsync(null);
        Assert.Equal(13, rig.Settings.Current.Editor.FontSize);
    }

    // ---- 낮추면 지워지는 기록 ----

    [Theory]
    [InlineData("history.maxEntries", "100", "Ai.setting.lowerWarning.history")]
    [InlineData("history.maxAgeDays", "1", "Ai.setting.lowerWarning.history")]
    [InlineData("rollback.retentionDays", "7", "Ai.setting.lowerWarning.rollback")]
    public async Task Lowering_a_retention_value_warns_before_and_does_not_promise_the_records_after(string key, string value, string warning)
    {
        var rig = new Rig();

        var output = await rig.CallAsync(key, value);

        Assert.Equal(Text("ko", warning), rig.Card.Warning);
        Assert.Equal(Text("ko", warning), Field(output, "warning"));

        await rig.Card.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("지워진 기록은 돌아오지 않습니다", rig.Card.Warning, StringComparison.Ordinal);

        await rig.Card.UndoCommand.ExecuteAsync(null);
        Assert.Equal(SettingCardState.Undone, rig.Card.State);
        Assert.Contains("지워진 기록은 돌아오지 않습니다", rig.Card.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Raising_a_retention_value_warns_only_that_undo_lowers_it_again()
    {
        var rig = new Rig(WithHistoryDays(30));

        var output = await rig.CallAsync("history.maxAgeDays", "60");

        Assert.False(rig.Card.HasWarning);
        Assert.Null(Field(output, "warning"));

        await rig.Card.ApplyCommand.ExecuteAsync(null);
        Assert.Contains("되돌리기", rig.Card.Warning, StringComparison.Ordinal);
        Assert.Contains(Text("ko", "Ai.setting.lowerWarning.history"), rig.Card.Warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lowering_another_number_has_no_warning()
    {
        var rig = new Rig();

        await rig.CallAsync("editor.fontSize", "9");

        Assert.False(rig.Card.HasWarning);
    }

    // ---- 언제 적용되나 ----

    [Theory]
    [InlineData("workspace.autosaveSeconds", "9", "Ai.setting.applies.restart")]
    [InlineData("grid.pageSize", "777", "Ai.setting.applies.next")]
    [InlineData("editor.lintEnabled", "false", "Ai.setting.applies.edit")]
    [InlineData("history.maxEntries", "100", "Ai.setting.applies.prune")] // 확인 카드도 같다
    [InlineData("editor.tabSize", "8", null)]
    public async Task The_card_and_the_result_say_when_the_value_is_used(string key, string value, string? applies)
    {
        var rig = new Rig();
        var expected = applies is null ? null : Text("ko", applies);

        var output = await rig.CallAsync(key, value);

        Assert.Equal(expected, Field(output, "applies"));
        Assert.Equal(expected ?? string.Empty, rig.Card.Applies);
        Assert.Equal(expected is not null, rig.Card.HasApplies);

        // 되돌린 값도 같은 때에 쓰인다.
        if (rig.Card.CanDecide)
        {
            await rig.Card.ApplyCommand.ExecuteAsync(null);
        }

        await rig.Card.UndoCommand.ExecuteAsync(null);
        Assert.Equal(SettingCardState.Undone, rig.Card.State);
        Assert.Equal(expected ?? string.Empty, rig.Card.Applies);
    }

    [Fact]
    public async Task A_dismissed_card_does_not_say_when_the_value_is_used()
    {
        var rig = new Rig();
        await rig.CallAsync("history.maxEntries", "100");

        rig.Card.CancelCommand.Execute(null);

        Assert.False(rig.Card.HasApplies);
    }

    // ---- 설정 창이 흐리게 하는 칸 ----

    public static TheoryData<string, string, bool, bool, bool, string?> Conditions() => new()
    {
        // 키, 값, 원복 저장소, 추적 켬, 최근 N일, 까닭(null = 바꿀 수 있다)
        { "rollback.scriptOnProduction", "false", false, true, true, "Shell.settings.rollback.noSecureStore" },
        { "rollback.scriptOnProduction", "true", false, true, true, "Shell.settings.rollback.noSecureStore" },
        { "rollback.scriptOnProduction", "false", true, true, true, null },
        { "rollback.recordPoint", "false", false, true, true, null },
        { "grid.flashbackTrackRange", "all", true, false, true, "Ai.setting.refuse.trackingOff" },
        { "grid.flashbackTrackRange", "all", true, true, true, null },
        { "grid.flashbackTrackDays", "3", true, false, true, "Ai.setting.refuse.trackingOff" },
        { "grid.flashbackTrackDays", "3", true, true, false, "Ai.setting.refuse.trackingAll" },
        { "grid.flashbackTrackDays", "3", true, true, true, null },
        { "grid.flashbackTrackEnabled", "true", true, false, true, null },
    };

    [Theory]
    [MemberData(nameof(Conditions))]
    public async Task A_box_the_settings_window_disables_is_refused_with_the_reason(string key, string value, bool store, bool tracking, bool recent, string? reason)
    {
        var grid = new GridSettings
        {
            FlashbackTrackEnabled = tracking,
            FlashbackTrackRange = recent ? FlashbackTrackRange.RecentDays : FlashbackTrackRange.All,
            FlashbackTrackDays = 5,
        };
        var rig = new Rig(new AppSettings { Grid = grid }, new InMemoryRollbackStore { CanStoreScripts = store });

        var output = await rig.CallAsync(key, value);

        if (reason is null)
        {
            Assert.False(output.IsError, output.ErrorMessage);
            return;
        }

        AssertRefused(output, AgentErrorCodes.NotAllowed);
        Assert.Equal(Text("ko", reason), output.ErrorMessage);
        Assert.Equal(0, rig.Store.SaveCalls);
        Assert.Empty(rig.Cards);
    }

    // 크기를 pt 로 정해 두면 배율은 쓰이지 않는다: 바꿨다고 답하고 화면은 그대로인 일이 없게 한다.
    [Fact]
    public async Task The_ui_scale_is_refused_while_a_text_size_replaces_it()
    {
        var rig = new Rig(new AppSettings { Ui = new AppSettings().Ui with { PanelFontSize = 23 } });

        var output = await rig.CallAsync("ui.uiScale", "150");

        AssertRefused(output, AgentErrorCodes.NotAllowed);
        Assert.Equal(Text("ko", "Ai.setting.refuse.scaleReplaced"), output.ErrorMessage);
        Assert.Equal(0, rig.Store.SaveCalls);
        Assert.Empty(rig.Cards);

        Assert.False((await rig.CallAsync("ui.panelFontSize", "자동")).IsError);
        Assert.False((await rig.CallAsync("ui.uiScale", "150")).IsError);
    }

    [Fact]
    public async Task Without_a_rollback_store_the_script_setting_is_refused()
    {
        var rig = new Rig(rollback: null);

        AssertRefused(await rig.CallAsync("rollback.scriptOnProduction", "false"), AgentErrorCodes.NotAllowed);
    }

    [Fact]
    public async Task The_change_button_looks_at_the_disabled_box_again_and_undo_does_not()
    {
        var rollback = new InMemoryRollbackStore();
        var rig = new Rig(new AppSettings { Grid = new GridSettings { FlashbackTrackEnabled = true } }, rollback);
        await rig.CallAsync("rollback.scriptOnProduction", "false");
        rollback.CanStoreScripts = false;

        await rig.Card.ApplyCommand.ExecuteAsync(null);

        Assert.True(rig.Settings.Current.Rollback.ScriptOnProduction);
        Assert.Equal(Text("ko", "Shell.settings.rollback.noSecureStore"), rig.Card.Status);

        // 되돌리기는 처음 값으로 가는 길이다: 그사이 칸이 흐려졌어도 처음 값을 돌려준다.
        rig.Cards.Clear();
        var days = rig.Settings.Current.Grid.FlashbackTrackDays;
        await rig.CallAsync("grid.flashbackTrackDays", "3");
        await rig.Settings.UpdateAsync(s => s with { Grid = s.Grid with { FlashbackTrackEnabled = false } });
        await rig.Card.UndoCommand.ExecuteAsync(null);
        Assert.Equal(days, rig.Settings.Current.Grid.FlashbackTrackDays);
    }

    // ---- 모든 항목: 실제 저장소로 바꾸고 되돌린다 ----

    public static IEnumerable<object[]> Keys() => SettingCatalog.All.Select(e => new object[] { e.Key });

    private static string OtherText(SettingEntry e, AppSettings s)
    {
        var current = e.Get(s);
        return e.Kind switch
        {
            SettingKind.Toggle => (bool)current! ? "false" : "true",
            SettingKind.Choice => e.Choices!.First(c => c.Value != (string)current!).Value,
            SettingKind.Text => "Alt Font",
            _ => Convert.ToString(Convert.ToDecimal(current, CultureInfo.InvariantCulture) == e.Min ? e.Max : e.Min, CultureInfo.InvariantCulture)!,
        };
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public async Task Every_setting_changes_with_one_event_and_undo_restores_the_start(string key)
    {
        using var dir = new TempDirectory("oranda-change-setting-");
        Directory.CreateDirectory(dir);
        var bus = new FakeEventBus();
        using var store = new SettingsStore(new AppDataPaths(dir), bus, []);
        var rig = new Rig(rollback: new InMemoryRollbackStore(), store: store);
        await rig.Settings.UpdateAsync(s => s with { Grid = s.Grid with { FlashbackTrackEnabled = true } });
        var events = bus.PublishedOf<SettingsChanged>().Count();
        var before = rig.Settings.Current;
        var entry = SettingCatalog.Find(key)!;

        var output = await rig.CallAsync(key, OtherText(entry, before));
        Assert.False(output.IsError, output.ErrorMessage);
        if (entry.Grade == SettingGrade.Confirm)
        {
            Assert.Equal(events, bus.PublishedOf<SettingsChanged>().Count());
            await rig.Card.ApplyCommand.ExecuteAsync(null);
        }

        // 저장소는 update 섹션에는 사건을 내지 않는다: 설정 창처럼 업데이트 표시를 직접 맞춘다.
        var section = key[..key.IndexOf('.', StringComparison.Ordinal)];
        string[] expected = section == "update" ? [] : [section];
        Assert.Equal(expected, bus.PublishedOf<SettingsChanged>().Skip(events).Select(e => e.Section));
        Assert.Equal(section == "update" ? 1 : 0, rig.UpdateRefreshes);
        Assert.Equal(SettingCardState.Applied, rig.Card.State);
        Assert.NotEqual(before, rig.Settings.Current);

        await rig.Card.UndoCommand.ExecuteAsync(null);
        Assert.Equal(SettingCardState.Undone, rig.Card.State);
        Assert.Equal(before, rig.Settings.Current);
        Assert.Equal(entry.Get(before), entry.Get((await store.LoadAsync(CancellationToken.None)).Value));
    }

    // ---- 글 ----

    [Fact]
    public async Task The_card_the_result_and_the_refusals_are_in_the_screen_language()
    {
        LiteralTranslator.Install(new ShellText(language: "en"));
        var rig = new Rig();

        var output = await rig.CallAsync("history.maxAgeDays", "30");
        await rig.Card.ApplyCommand.ExecuteAsync(null);
        rig.WindowOpen = true;
        var refused = await rig.CallAsync("editor.fontSize", "15");
        await rig.Card.UndoCommand.ExecuteAsync(null);

        Assert.Equal(Text("en", "Shell.settings.maxAge"), Field(output, "label"));
        Assert.Equal(Text("en", "Ai.setting.applies.prune"), Field(output, "applies"));
        Assert.Equal(Text("en", "Ai.setting.lowerWarning.history"), Field(output, "warning"));
        var card = rig.Card;
        foreach (var text in new[]
                 {
                     card.Title, card.Item, card.Change, card.Applies, card.Warning, card.Status, card.ApplyLabel, card.CancelLabel, card.UndoLabel,
                     card.ReportLine, refused.ErrorMessage!, Field(output, "message")!,
                 })
        {
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.DoesNotContain(text, c => c is >= '가' and <= '힣');
        }
    }

    [Fact]
    public async Task The_problem_report_names_the_setting_and_the_outcome_but_not_the_values()
    {
        var rig = new Rig();
        await rig.CallAsync("editor.fontFamily", "Alt Font");
        var entries = new ObservableCollection<ChatEntry>();
        var log = new ChatProblemLog(entries, () => DateTime.UtcNow);
        var wiki = new AiWikiEntry(Guid.NewGuid(), "업무 위키", "/tmp/example-wiki", WikiMode.Skill, "nl2sql", WikiAgentKind.ClaudeCode, "hash-1");
        var request = new WikiRunRequest("/tmp/example-wiki", WikiMode.Skill, "부서별 사원 수", null, TimeSpan.FromSeconds(90));
        await foreach (var _ in log.Watch(Answer(), "부서별 사원 수", wiki, request, masking: false))
        {
        }

        entries.Add(new ChatCardEntry(rig.Card));
        log.FinishWiki("Query");

        Assert.Equal("설정을 바꿨습니다 · 편집기 · 에디터 글꼴", rig.Card.ReportLine);
        Assert.Equal("[카드] " + rig.Card.ReportLine, Assert.Single(log.WikiTurns[^1].Actions));
        var report = ProblemReportBuilder.Build(new ProblemReportInput
        {
            CreatedAt = DateTimeOffset.Now,
            Environment = new ProblemReportEnvironment(),
            Conversation = log.Conversation(),
            WikiTurns = [],
            AppLog = [],
        });
        Assert.Contains(rig.Card.ReportLine, report.ReportMd, StringComparison.Ordinal);
        Assert.DoesNotContain("Alt Font", report.ReportMd, StringComparison.Ordinal);

        static async IAsyncEnumerable<AiEvent> Answer()
        {
            await Task.Yield();
            yield return new AiFinal("답", null, "s-1");
        }
    }
}
