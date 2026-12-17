using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Assistant.Search;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.Rollback;
using Oranda.App.Shell;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Manual;
using Oranda.App.Tests.Shell;
using Oranda.App.Tests.Shell.Headless;
using Oranda.App.Tests.TestSupport;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Manual;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Settings;
using Oranda.Core.Shell;
using Oranda.Core.Storage;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary><c>search_oranda</c> 의 결과 꼴과 지금 상태(설계 2026-12-16 ai-menu-help §3). 맞는 것을 찾는지는 <see cref="AssistantPhraseTests"/> 가 본다.</summary>
[ResetUiLanguage]
[Collection("GridEditStatics")]
public sealed class SearchOrandaTests
{
    private const string Locks = "oranda.monitor.locks";
    private const string GridFind = "oranda.grid.find";
    private const string DbmsOutput = "oranda.exec.toggleDbmsOutput";
    private const string Commit = "oranda.txn.commit";
    private const string Binds = "oranda.panel.binds";

    private static readonly string[] AllLists = ["commands", "settings", "manual"];

    /// <summary>레지스트리와 설정만 있는 서비스. 셸이 없는 시험에 쓴다.</summary>
    private sealed class Rig : IServiceProvider
    {
        private readonly AssistantCommandTests.Rig _commands = new();

        public Rig(AppSettings? settings = null)
        {
            Settings = new SettingsService(new MemoryStore(settings ?? new AppSettings()));
            Settings.LoadAsync().GetAwaiter().GetResult();
            Handler = new SearchOrandaHandler(this, Settings) { OnUiThread = body => Task.FromResult(body()), SettingsWindowOpen = () => WindowOpen };
        }

        public Oranda.App.Tests.Features.Ai.External.Commands.CommandFixture Commands => _commands.Commands;

        public SettingsService Settings { get; }

        public SearchOrandaHandler Handler { get; }

        public bool WindowOpen { get; set; }

        public ToolPanelRegistry? Panels { get; set; }

        public object? GetService(Type type) => type == typeof(IToolPanelRegistry) ? Panels : _commands.GetService(type);

        public Task<JsonObject> FindAsync(string query, int? limit = null) => CallAsync(Handler, query, limit);
    }

    private sealed class MemoryStore(AppSettings settings) : ISettingsStore
    {
        public Task<StoredDocument<AppSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(new StoredDocument<AppSettings>(settings, false));

        public Task SaveAsync(AppSettings saved, CancellationToken ct) => Task.CompletedTask;
    }

    private static async Task<JsonObject> CallAsync(IAssistantToolHandler handler, string query, int? limit = null)
    {
        var output = await InvokeAsync(handler, query, limit);
        Assert.False(output.IsError, output.ErrorMessage);
        return output.Result!.AsObject();
    }

    private static async Task<AgentToolOutput> InvokeAsync(IAssistantToolHandler handler, string? query, int? limit = null)
    {
        var args = new JsonObject();
        if (query is not null)
        {
            args[AssistantFields.Query] = query;
        }

        if (limit is { } n)
        {
            args[AssistantFields.Limit] = n;
        }

        return await handler.ExecuteAsync(new AssistantToolInvocation(Session(), args), CancellationToken.None);
    }

    private static AgentSession Session() =>
        new(new AgentRunScope("run-search", new ConnectionProfile("dev", "scott", "h/s"), new AiContext("dev", ConnectionEnvironment.Development, AiAccessLevel.Off)) { Assistant = true });

    /// <summary>앱이 조립한 처리자(서비스 등록까지 본다).</summary>
    private static SearchOrandaHandler Handler(ShellHarness shell) =>
        Assert.Single(shell.Get<IEnumerable<IAssistantToolHandler>>().OfType<SearchOrandaHandler>());

    private static List<JsonObject> Lines(JsonObject result, string list) => [.. result[list]!.AsArray().Select(n => n!.AsObject())];

    private static JsonObject Line(JsonObject result, string list, string name, string value) =>
        Assert.Single(Lines(result, list), l => (string?)l[name] == value);

    private static JsonObject Command(JsonObject result, string id) => Line(result, "commands", "id", id);

    private static int Size(JsonObject result) => result.ToJsonString(SearchOrandaHandler.Json).Length;

    // ---- 명령 ----

    [Fact]
    public Task A_command_comes_with_where_it_is_what_it_does_and_whether_it_works_now() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var line = Command(await CallAsync(Handler(desk.Shell), "락 모니터"), Locks);

        var menu = AssistantMenuCommands.From(desk.Shell.Services)!;
        var item = menu.Find(Locks)!;
        var help = CommandHelpTable.Find(Locks)!;
        Assert.Equal(item.Title, (string?)line["title"]);
        Assert.Equal(item.MenuPath, (string?)line["menu_path"]);
        Assert.Equal(menu.Shortcut(item), (string?)line["shortcut"]);
        Assert.Equal(help.What, (string?)line["what"]);
        Assert.Equal(help.When, (string?)line["when"]);
        Assert.Equal(AssistantCommandGrades.ToWire(item.Grade), (string?)line["grade"]);
        Assert.True((bool)line["enabled"]!);
        Assert.False(line.ContainsKey("disabled_reason"));
        Assert.False(line.ContainsKey("state")); // 켜고 끄는 명령이 아니다

        var section = ManualLibrary.FindSection(help.Page, help.Section)!;
        Assert.Equal((help.Page, help.Section, section.Url), ((string?)line["manual"]!["page"], (string?)line["manual"]!["section"], (string?)line["manual"]!["url"]));
    });

    /// <summary>단축키는 지금 쓰는 키맵의 것이다: 키맵을 바꾸면 다음 검색부터 새 키가 나온다.</summary>
    [Fact]
    public Task The_shortcut_follows_the_keymap_in_use() => HeadlessHost.Run(async () =>
    {
        const string explain = "oranda.plan.explain";
        using var desk = await ResultDesk.OpenAsync();
        Assert.DoesNotContain("F10", await ShortcutAsync(), StringComparison.Ordinal);

        await desk.Shell.Get<SettingsService>().UpdateAsync(s => s with { KeymapId = "sqldev" });
        await HeadlessHost.WaitUntil(() => desk.Shell.Get<Oranda.App.Shell.Keymaps.KeymapService>().ActiveKeymapId == "sqldev");

        Assert.Equal("F10", await ShortcutAsync());

        async Task<string> ShortcutAsync() => (string?)Command(await CallAsync(Handler(desk.Shell), "예상 실행 계획", 10), explain)["shortcut"] ?? string.Empty;
    });

    /// <summary>명령 전체 목록 쪽이 「직접」으로 적은 「바로」 명령은 대화가 늘 거절한다. 대화에서 되게 바뀌면 그 쪽의 목록에서도 뺀다.</summary>
    [Fact]
    public Task Commands_the_page_lists_as_done_by_hand_are_refused() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        string[] reasons = [AssistantCommandText.L(AssistantCommandText.CompareFromJournal), AssistantCommandText.L(RollbackCommandHandler.NeedsGroup)];
        foreach (var id in CommandReferencePageTests.RefusedInChat)
        {
            var title = AssistantMenuCommands.From(desk.Shell.Services)!.Find(id)!.Title;
            Assert.Contains((string?)Command(await CallAsync(Handler(desk.Shell), title, 10), id)["disabled_reason"], reasons);
        }
    });

    /// <summary>쓸 수 없는 명령도 나온다: 빼면 AI 가 그런 기능이 없다고 답한다. 까닭은 실행을 부탁했을 때와 같다.</summary>
    [Fact]
    public Task A_command_that_cannot_run_now_says_why_like_run_menu_command_does() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A"); // 결과가 없다
        var off = Command(await CallAsync(Handler(desk.Shell), "결과에서 찾기", 10), GridFind);
        var reason = (string?)off["disabled_reason"];
        Assert.False((bool)off["enabled"]!);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Contains(reason!, (await desk.Call(GridFind)).ErrorMessage!, StringComparison.Ordinal);

        await ResultDesk.AddResultAsync(desk.OpenTab("B"));
        var on = Command(await CallAsync(Handler(desk.Shell), "결과에서 찾기", 10), GridFind);
        Assert.True((bool)on["enabled"]!);
        Assert.False(on.ContainsKey("disabled_reason"));
    });

    [Fact]
    public async Task A_command_that_switches_something_comes_with_its_state()
    {
        var rig = new Rig();
        rig.Commands.Add(DbmsOutput, placements: ["menu:sql/output@10"]);
        var state = Oranda.App.Features.Execution.ExecutionState.For((Oranda.Core.Events.IEventBus)rig.GetService(typeof(Oranda.Core.Events.IEventBus))!);

        state.DbmsOutputEnabled = true;
        Assert.Equal("on", (string?)Command(await rig.FindAsync("DBMS_OUTPUT"), DbmsOutput)["state"]);
        state.DbmsOutputEnabled = false;
        Assert.Equal("off", (string?)Command(await rig.FindAsync("DBMS_OUTPUT"), DbmsOutput)["state"]);
        Assert.False(Command(await rig.FindAsync("실행 이력"), "oranda.view.history").ContainsKey("state"));
    }

    [Fact]
    public async Task A_command_only_the_user_may_run_is_found_and_marked()
    {
        var line = Command(await new Rig().FindAsync("커밋"), Commit);
        Assert.Equal("user_only", (string?)line["grade"]);
        Assert.False(string.IsNullOrEmpty((string?)line["menu_path"]));
    }

    [Fact]
    public Task A_tool_window_is_found_with_its_place_in_the_view_menu() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var line = Command(await CallAsync(Handler(desk.Shell), "바인드 변수 창"), Binds);
        Assert.Equal(AssistantMenuCommands.From(desk.Shell.Services)!.Find(Binds)!.MenuPath, (string?)line["menu_path"]);
        Assert.Equal("now", (string?)line["grade"]);
        Assert.True((bool)line["enabled"]!);
    });

    /// <summary>제목만 있고 명령이 없는 것, 개발 빌드 전용 창과 그 명령, 문서 탭은 나오지 않는다. 나온 id 는 모두 <c>run_menu_command</c> 가 안다.</summary>
    [Fact]
    public Task Only_registered_commands_and_windows_of_the_menu_are_listed() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync(); // 개발 빌드로 조립한 셸
        var menu = AssistantMenuCommands.From(desk.Shell.Services)!;
        var catalog = new AssistantCatalog(desk.Shell.Get<ICommandRegistry>().Commands, AssistantToolWindows.All(desk.Shell.Services));
        string[] queries = ["로그 폴더 열기", "단축키 목록", "오류 보고", "스키마 브라우저", "확장 시험 패널", "창", "보기", "oranda"];
        var found = queries.SelectMany(q => catalog.Commands(q, int.MaxValue)).Select(c => c.Id).Distinct().ToList();

        Assert.True(found.Count > 100, "찾은 것이 너무 적다: " + found.Count);
        Assert.Empty(found.Where(id => menu.Find(id) is null));
        Assert.DoesNotContain(found, id => id.EndsWith("extensionTest", StringComparison.Ordinal));
        string[] titlesWithoutCommand = ["oranda.help.openLogs", "oranda.help.shortcuts", "oranda.help.crashReport", "oranda.view.schemaBrowser"];
        Assert.Empty(found.Intersect(titlesWithoutCommand));
    });

    /// <summary>기능을 켜고 끄면 레지스트리가 바뀐다. 앞서 만든 색인으로 없는 명령을 내거나 새 명령을 놓치지 않는다.</summary>
    [Fact]
    public async Task Commands_and_windows_that_come_and_go_are_followed()
    {
        var rig = new Rig { Panels = new ToolPanelRegistry([], includeDevBuildOnly: true) };
        Assert.DoesNotContain(Locks, await Ids("락 모니터"));
        Assert.DoesNotContain(Binds, await Ids("바인드 변수"));

        rig.Commands.Add(Locks, placements: ["menu:monitor/locks@10"]);
        using (rig.Panels.Register(ShellTestHelpers.RequirePanel(Binds)))
        {
            Assert.Contains(Locks, (await Ids("락 모니터")).Take(5));
            Assert.Contains(Binds, (await Ids("바인드 변수")).Take(5));
        }

        Assert.DoesNotContain(Binds, await Ids("바인드 변수"));

        async Task<List<string?>> Ids(string query) => [.. Lines(await rig.FindAsync(query), "commands").Select(l => (string?)l["id"])];
    }

    // ---- 설정 ----

    // 설정 창의 이름이 바뀌어도 전에 쓰던 말로 찾는다. 글자 크기 세 묶음이 서로 섞이지 않는다.
    [Theory]
    [InlineData("에디터 글자 크기", "editor.fontSize")]
    [InlineData("에디터 본문 글자 크기", "editor.fontSize")]
    [InlineData("제목 글자 크기", "ui.panelFontSize")]
    [InlineData("메뉴 글자 크기", "ui.panelFontSize")]
    [InlineData("테이블 글자 크기", "grid.fontSize")]
    public async Task Each_text_size_is_found_by_its_names(string query, string key)
    {
        var rig = new Rig();
        var settings = (JsonArray)(await rig.FindAsync(query))["settings"]!;
        Assert.Equal(key, (string?)settings[0]!["key"]);
    }

    [Fact]
    public async Task A_setting_comes_with_its_value_its_default_and_what_it_accepts()
    {
        var rig = new Rig(new AppSettings { Ui = new AppSettings().Ui with { Theme = Theme.Dark } });
        var line = Line(await rig.FindAsync("테마"), "settings", "key", "ui.theme");

        // 화면의 글은 등록표에서 읽는다: 이름이나 탭의 글을 고쳐도 이 시험은 깨지지 않는다.
        var theme = SettingCatalog.Find("ui.theme")!;
        Assert.Equal((SettingText.Label(theme), SettingText.Tab(theme), SettingText.Value(theme, "dark"), SettingText.Value(theme, "system"), "now"),
            ((string?)line["label"], (string?)line["tab"], (string?)line["current"], (string?)line["default"], (string?)line["grade"]));
        Assert.Equal(string.Join(", ", theme.Choices!.Select(c => c.Value + " = " + SettingText.Value(theme, c.Value))), (string?)line["allowed"]);
        Assert.Equal((theme.Page, theme.Section), ((string?)line["manual"]!["page"], (string?)line["manual"]!["section"]));
        Assert.False(line.ContainsKey("disabled_reason"));

        var size = Line(await rig.FindAsync("패널 글자 크기"), "settings", "key", "ui.panelFontSize");
        var panel = SettingCatalog.Find("ui.panelFontSize")!;
        Assert.Equal((SettingValueParser.RangeText(panel) + ", default", panel.Unit, SettingText.Value(panel, null)), ((string?)size["allowed"], (string?)size["unit"], (string?)size["current"]));
        Assert.Equal("confirm", (string?)Line(await rig.FindAsync("실행 이력"), "settings", "key", "history.enabled")["grade"]);
    }

    /// <summary><c>allowed</c> 에 적은 값을 그대로 <c>change_setting</c> 에 넘기면 받아들인다.</summary>
    [Fact]
    public async Task Every_allowed_value_is_one_that_change_setting_accepts()
    {
        var rig = new Rig();
        foreach (var entry in SettingCatalog.All)
        {
            var allowed = (string)Line(await rig.FindAsync(entry.Label, 10), "settings", "key", entry.Key)["allowed"]!;
            foreach (var part in allowed.Split(", ").Where(p => p != "name of a font installed on this PC").SelectMany(p => p.Split(" = ")[0].Split('~')))
            {
                Assert.True(SettingValueParser.TryParse(entry, part, out _, out var error), $"{entry.Key}: {part} → {error}");
            }
        }
    }

    [Fact]
    public async Task A_setting_that_cannot_be_changed_now_says_why()
    {
        var rig = new Rig(new AppSettings { Grid = new AppSettings().Grid with { FlashbackTrackEnabled = false } });
        var result = await rig.FindAsync("변경 추적");
        Assert.Equal(SettingText.Get("Ai.setting.refuse.trackingOff"), (string?)Line(result, "settings", "key", "grid.flashbackTrackDays")["disabled_reason"]);
        Assert.False(Line(result, "settings", "key", "grid.flashbackTrackEnabled").ContainsKey("disabled_reason"));

        rig.WindowOpen = true;
        Assert.All(Lines(await rig.FindAsync("변경 추적"), "settings"), l => Assert.Equal(SettingText.Get("Ai.setting.refuse.windowOpen"), (string?)l["disabled_reason"]));
    }

    // ---- 도움말 ----

    /// <summary>결과의 쪽·절 이름을 <c>read_manual</c> 에 넘기면 그 절 하나만 나온다. 같은 제목이 되풀이되는 쪽에서도 그렇다.</summary>
    [Fact]
    public async Task Every_manual_section_can_be_read_by_the_name_the_search_gives()
    {
        var rig = new Rig();
        foreach (var page in ManualLibrary.Pages)
        {
            foreach (var section in page.Sections)
            {
                Assert.Equal(section, Assert.Single(ManualLibrary.FindSections(page, ManualLibrary.NameOf(page, section))));
            }
        }

        var line = Lines(await rig.FindAsync("Lock 모니터 오른쪽 탭"), "manual").First(l => ((string)l["section"]!).Contains('>'));
        var found = Assert.Single(ManualLibrary.FindSections(ManualLibrary.FindPage((string)line["page"]!)!, (string)line["section"]!));
        Assert.Equal(found.Url, (string?)line["url"]);
    }

    /// <summary>설명표의 절 이름이 그 쪽에 하나뿐이어야 명령의 링크가 다른 창의 절로 가지 않는다.</summary>
    [Fact]
    public void The_section_of_every_command_is_the_only_one_with_its_title()
    {
        var repeated = CommandHelpTable.All.Where(h => ManualLibrary.FindPage(h.Page)!.Sections.Count(s => s.Heading == h.Section) != 1).Select(h => $"{h.Id}: {h.Page} 「{h.Section}」");
        Assert.Empty(repeated);
    }

    /// <summary>절은 그 절을 쓰는 명령의 흔한 말로도 찾힌다: 매뉴얼에는 「Lock」이라고만 적혀 있어도 「락」으로 묻는다.</summary>
    [Fact]
    public void A_manual_section_is_found_by_the_words_of_its_commands()
    {
        var help = CommandHelpTable.Find(Locks)!;
        Assert.Contains(AssistantCatalog.Manual("락", 10), s => s.Page == help.Page && s.Heading == help.Section);
    }

    /// <summary>h2 의 글에는 아래 h3 글도 들어 있다. h3 에만 있는 말로 물으면 그 h3 가 나오고 h2 는 나오지 않는다.</summary>
    [Fact]
    public void Text_of_a_subsection_counts_only_for_the_subsection()
    {
        var page = ManualLibrary.FindPage("tools/monitor")!;
        var parent = page.Sections.First(s => s.Heading == "Lock 모니터");
        var child = page.Sections.First(s => s.Parent == parent.Heading && s.Heading == "임계치 알림");
        var word = child.Text.Split([' ', '\n', '|', '.', ',', '*', '「', '」', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .First(w => w.Length >= 4 && w.All(char.IsLetter) && page.Sections.Count(s => s.Text.Contains(w, StringComparison.Ordinal)) == 2);

        var own = AssistantCatalog.OwnText(page, parent);

        Assert.Contains(word, parent.Text, StringComparison.Ordinal); // 시험의 전제
        Assert.DoesNotContain(word, own, StringComparison.Ordinal);
        Assert.NotEmpty(own);
        Assert.Equal(child.Text, AssistantCatalog.OwnText(page, child));
    }

    // ---- 결과 전체 ----

    [Fact]
    public async Task The_limit_counts_each_list_and_is_8_when_not_given()
    {
        var rig = new Rig();
        var one = await rig.FindAsync("글자 크기", 1);
        Assert.Equal((1, 1), (Lines(one, "settings").Count, Lines(one, "manual").Count));
        Assert.Equal(8, Lines(await rig.FindAsync("글자 크기"), "manual").Count);
        Assert.Equal(10, Lines(await rig.FindAsync("글자 크기", 10), "manual").Count);
        Assert.Equal(AgentErrorCodes.InvalidArguments, (await InvokeAsync(rig.Handler, "글자", 11)).ErrorCode);
        Assert.Equal(AgentErrorCodes.InvalidArguments, (await InvokeAsync(rig.Handler, null)).ErrorCode);
    }

    [Fact]
    public async Task Nothing_found_is_said_and_is_not_an_error()
    {
        var result = await new Rig().FindAsync("zzqqxx");
        Assert.All(AllLists, list => Assert.Empty(Lines(result, list)));
        Assert.Contains("say that you did not find it", (string?)result["note"], StringComparison.Ordinal);
    }

    /// <summary>가장 긴 결과도 모델이 읽기에 작다: 모든 명령 제목과 설명을 물음으로 써서 잰다.</summary>
    [Fact]
    public Task The_result_stays_under_the_limit_for_every_name_in_the_app() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        var handler = Handler(desk.Shell);
        var longest = 0;
        foreach (var help in CommandHelpTable.All)
        {
            longest = Math.Max(longest, Size(await CallAsync(handler, help.What + " " + string.Join(' ', help.Words), 10)));
        }

        Assert.InRange(longest, 5_000, SearchOrandaHandler.MaxResultChars);
    });

    [Fact]
    public void A_result_that_is_too_long_loses_the_last_lines_of_every_list_alike()
    {
        static List<JsonObject> Long(int count) => [.. Enumerable.Range(0, count).Select(i => new JsonObject { ["n"] = i, ["text"] = new string('가', 100) })];

        var result = SearchOrandaHandler.Fit(Long(10), Long(4), Long(10), 2_000);

        Assert.True(Size(result) <= 2_000);
        var kept = Lines(result, "commands").Count;
        Assert.InRange(kept, 5, 9);
        Assert.Equal((4, kept), (Lines(result, "settings").Count, Lines(result, "manual").Count));
        Assert.Equal(Enumerable.Range(0, kept), Lines(result, "commands").Select(l => (int)l["n"]!)); // 맨 앞은 남는다
        Assert.Equal(10, Lines(SearchOrandaHandler.Fit(Long(10), Long(4), Long(10), 20_000), "commands").Count);
    }

    [Fact]
    public Task In_an_english_window_the_names_and_reasons_are_english() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        desk.OpenTab("A");
        desk.Shell.Get<IShellText>().SetLanguage("en");
        HeadlessHost.Pump(4);

        var locks = Command(await CallAsync(Handler(desk.Shell), "락 모니터"), Locks);
        Assert.DoesNotContain((string)locks["title"]! + (string)locks["menu_path"]!, c => c is >= '가' and <= '힣');
        Assert.Equal("Theme", (string?)Line(await CallAsync(Handler(desk.Shell), "테마"), "settings", "key", "ui.theme")["label"]);
        Assert.Contains(Lines(await CallAsync(Handler(desk.Shell), "lock monitor", 5), "commands"), l => (string?)l["id"] == Locks);
    });

    /// <summary>관문은 배경 스레드에서 부른다. 문맥 키와 앞에 있는 문서는 UI 스레드에서 읽는다.</summary>
    [Fact]
    public Task A_call_from_a_background_thread_gives_the_same_result() => HeadlessHost.Run(async () =>
    {
        using var desk = await ResultDesk.OpenAsync();
        await ResultDesk.AddResultAsync(desk.OpenTab("A"));
        var handler = Handler(desk.Shell);
        var onUi = await CallAsync(handler, "결과에서 찾기", 10);

        var background = await Task.Run(() =>
        {
            Assert.False(Avalonia.Threading.Dispatcher.UIThread.CheckAccess()); // 시험의 전제
            return CallAsync(Handler(desk.Shell), "결과에서 찾기", 10);
        });

        Assert.True((bool)Command(background, GridFind)["enabled"]!);
        Assert.Equal(onUi.ToJsonString(), background.ToJsonString());
    });

    [Fact]
    public async Task The_gate_passes_the_result_on_without_a_database_session()
    {
        var database = new CountingDatabase();
        var gate = AssistantTestGate.Create(database, [new Rig().Handler]);

        var response = await gate.CallToolAsync(Session(), AssistantToolNames.SearchOranda, new JsonObject { ["query"] = "커밋" }, CancellationToken.None);

        Assert.False(response.Result.IsError, response.Result.Text);
        Assert.Contains(Commit, response.Result.Text, StringComparison.Ordinal);
        Assert.Equal(0, database.Acquired);
    }
}
