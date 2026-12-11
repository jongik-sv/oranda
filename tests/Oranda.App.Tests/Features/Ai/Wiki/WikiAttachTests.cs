using Avalonia.Controls;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Features.Localization;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Settings;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki;

/// <summary>AI 대화의 위키 칩과 붙이기 흐름(설계 2026-12-10-llm-wiki-connection §4): 살피기 · 방식 고르기 · 확인 · 저장 · 다시 확인.</summary>
public class WikiAttachTests
{
    private const string Folder = "/wikis/sample-wiki";
    private const string Other = "/wikis/other-wiki";

    private static WikiSkill Skill(string name, string hash = "h1", WikiAgentKind agent = WikiAgentKind.ClaudeCode, string description = "질문을 SQL 로 바꾼다") =>
        new(name, description, Folder + "/.claude/skills/" + name + "/SKILL.md", agent, [], hash);

    private sealed class FakeScanner : IWikiFolderScanner
    {
        public Dictionary<string, WikiFolderScan> Scans { get; } = new(StringComparer.Ordinal);

        public int Count { get; private set; }

        public void Set(string folder, bool hasIndex, params WikiSkill[] skills) => Scans[folder] = new WikiFolderScan(folder, skills, hasIndex ? ["index.md"] : []);

        public void SetIndexes(string folder, string[] indexFiles, params WikiSkill[] skills) => Scans[folder] = new WikiFolderScan(folder, skills, indexFiles);

        public WikiFolderScan Scan(string folder)
        {
            Count++;
            return Scans.TryGetValue(folder, out var scan) ? scan : new WikiFolderScan(folder, [], []);
        }
    }

    private sealed class FakeDialogs : IWikiDialogs
    {
        public string? Folder { get; set; }

        /// <summary>방식 고르기 창의 답. 기본은 진짜 창 모델이 미리 고른 것을 그대로 「다음」.</summary>
        public Func<WikiMethodRequest, WikiMethodChoice?> Choose { get; set; } = request => new WikiMethodDialogViewModel(request).Choice;

        public bool Confirm { get; set; } = true;

        public List<WikiMethodRequest> MethodRequests { get; } = [];

        public int ChooseCount => MethodRequests.Count;

        public List<WikiConsentRequest> Requests { get; } = [];

        public Task<string?> PickFolderAsync(CancellationToken ct) => Task.FromResult(Folder);

        public Task<WikiMethodChoice?> ChooseMethodAsync(WikiMethodRequest request, CancellationToken ct)
        {
            MethodRequests.Add(request);
            return Task.FromResult(Choose(request));
        }

        public Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(Confirm);
        }
    }

    private sealed record Rig(WikiAttachFlow Flow, FakeScanner Scanner, FakeDialogs Dialogs, SettingsService Settings, AiChatViewModel Vm)
    {
        public AiWikiSettings Wiki => Settings.Current.Ai.Wiki;

        /// <summary>지금 보이는 접속(null = 접속 없음). 바꾸면 화면이 하듯 칩에 알린다.</summary>
        public Guid? Connection
        {
            get => _connection;
            set
            {
                _connection = value;
                Vm.OnConnectionMaybeChanged();
            }
        }

        private Guid? _connection;
    }

    private static Rig Make(AiSettings? ai = null)
    {
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = ai ?? new AiSettings() } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();
        var scanner = new FakeScanner();
        var dialogs = new FakeDialogs();
        var flow = new WikiAttachFlow(scanner, settings, dialogs);
        var vm = new AiChatViewModel { SettingsProvider = () => settings.Current.Ai };
        vm.Wiki = flow;
        var rig = new Rig(flow, scanner, dialogs, settings, vm);
        vm.ConnectionIdProvider = () => rig.Connection;
        return rig;
    }

    // ---- 칩 · 메뉴 ----------------------------------------------------------------------------

    [Fact]
    public async Task Chip_shows_the_active_wiki_name_and_the_menu_lists_wikis_with_the_active_one_checked()
    {
        var rig = Make();
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);
        Assert.True(rig.Vm.WikiAvailable);
        Assert.True(rig.Vm.WikiChipEnabled);

        rig.Scanner.Set(Folder, hasIndex: true, Skill("sql"));
        rig.Dialogs.Folder = Folder;
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.Attach));

        Assert.Equal("위키: sample-wiki ▾", rig.Vm.WikiChipText);
        Assert.True(rig.Vm.HasActiveWiki);
        var menu = rig.Vm.BuildWikiMenu();
        Assert.Equal(
            [WikiMenuAction.Select, WikiMenuAction.None, WikiMenuAction.Separator, WikiMenuAction.Attach, WikiMenuAction.SwitchMode, WikiMenuAction.Remove],
            menu.Select(c => c.Action));
        Assert.True(menu[0].IsChecked);
        Assert.Equal("sample-wiki", menu[0].Header);
        Assert.False(menu[1].IsChecked);
        Assert.Equal("방식 바꾸기…", menu[4].Header);

        // 위키 없이 → 칩이 「위키 ▾」 로, 「위키 없이」 에 체크.
        await rig.Vm.RunWikiMenuAsync(menu[1]);
        Assert.Null(rig.Wiki.ActiveId);
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);
        menu = rig.Vm.BuildWikiMenu();
        Assert.True(menu.Single(c => c.Action == WikiMenuAction.None).IsChecked);
        Assert.DoesNotContain(menu, c => c.Action is WikiMenuAction.Remove or WikiMenuAction.SwitchMode);

        // 다시 켠다.
        await rig.Vm.RunWikiMenuAsync(menu[0]);
        Assert.Equal(rig.Wiki.Entries[0].Id, rig.Wiki.ActiveId);
    }

    [Fact]
    public async Task Switch_mode_is_offered_for_the_active_wiki_without_scanning_and_remove_turns_the_chip_off()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: false, Skill("sql"));
        await rig.Vm.AttachWikiFolderAsync(Folder);
        var scans = rig.Scanner.Count;
        Assert.Contains(rig.Vm.BuildWikiMenu(), c => c.Action == WikiMenuAction.SwitchMode);
        Assert.Equal(scans, rig.Scanner.Count); // 메뉴를 열 때 폴더를 살피지 않는다

        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.Remove));
        Assert.Empty(rig.Wiki.Entries);
        Assert.Null(rig.Wiki.ActiveId);
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);
    }

    [Fact]
    public async Task Switch_mode_reopens_the_chooser_preselected_and_asks_again_for_a_new_choice()
    {
        var rig = Make();
        rig.Scanner.SetIndexes(Folder, ["index.md", "modules/a/index.md"], Skill("sql"));
        await rig.Vm.AttachWikiFolderAsync(Folder);
        Assert.Equal(WikiMode.Skill, rig.Wiki.Entries[0].Mode);

        rig.Dialogs.Choose = _ => new WikiMethodChoice(WikiMode.Index, null, "modules/a/index.md");
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.SwitchMode));

        var asked = rig.Dialogs.MethodRequests[^1];
        Assert.Equal((WikiMode.Skill, "sql"), (asked.Mode, asked.SkillName)); // 지금 방식으로 미리 고른다
        var entry = Assert.Single(rig.Wiki.Entries);
        Assert.Equal((WikiMode.Index, (string?)null, "modules/a/index.md"), (entry.Mode, entry.SkillName, entry.IndexPath));
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Index, null, "modules/a/index.md"), entry.ConsentHash);
        Assert.Equal(2, rig.Dialogs.Requests.Count);
        Assert.Equal(WikiAttachFlow.IndexTools, rig.Dialogs.Requests[^1].Tools);
        Assert.Equal("modules/a/index.md", rig.Dialogs.Requests[^1].IndexPath);

        // 다시 열면 고른 index 파일로 미리 고르고, 같은 것을 고르면 다시 묻지 않는다.
        rig.Dialogs.Choose = request => new WikiMethodDialogViewModel(request).Choice;
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.SwitchMode));
        Assert.Equal((WikiMode.Index, "modules/a/index.md"), (rig.Dialogs.MethodRequests[^1].Mode, rig.Dialogs.MethodRequests[^1].IndexPath));
        Assert.Equal(2, rig.Dialogs.Requests.Count);

        // 취소하면 그대로다.
        rig.Dialogs.Choose = _ => null;
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.SwitchMode));
        Assert.Equal(entry, rig.Wiki.Entries[0]);
    }

    [Fact]
    public void Chip_is_disabled_with_the_reason_when_the_target_is_not_Claude_Code()
    {
        var rig = Make(new AiSettings { SystemCliId = AiProfilePresets.CodexCliId });

        Assert.False(rig.Vm.WikiAvailable);
        Assert.False(rig.Vm.WikiChipEnabled);
        Assert.Equal("위키는 Claude Code 에서만 쓸 수 있습니다 (지금 대상: Codex CLI)", rig.Vm.WikiChipTip);

        var none = Make(new AiSettings { Driver = AiDriverKind.None });
        Assert.Equal("위키는 Claude Code 에서만 쓸 수 있습니다", none.Vm.WikiChipTip);
    }

    [Fact]
    public void Chip_is_disabled_while_a_turn_runs_and_without_a_flow()
    {
        var rig = Make();
        rig.Vm.BeginTurn("질문");
        Assert.False(rig.Vm.WikiChipEnabled);
        rig.Vm.EndTurn();
        Assert.True(rig.Vm.WikiChipEnabled);

        var bare = new AiChatViewModel { SettingsProvider = () => new AiSettings() };
        Assert.False(bare.WikiAvailable);
        Assert.Equal("이 빌드에는 위키 연결이 없습니다.", bare.WikiChipTip);
    }

    [Fact]
    public async Task Two_connections_keep_their_own_wiki_and_switching_connection_updates_the_chip()
    {
        var rig = Make();
        var dev = Guid.NewGuid();
        var test = Guid.NewGuid();
        rig.Scanner.Set(Folder, hasIndex: true);
        rig.Scanner.Set(Other, hasIndex: true);

        rig.Connection = dev;
        await rig.Vm.AttachWikiFolderAsync(Folder);
        Assert.Equal("위키: sample-wiki ▾", rig.Vm.WikiChipText);

        // 다른 접속으로 바꾸면 칩은 그 접속의 위키(아직 없음)를 보인다. 붙이면 그 접속에서만 켜진다.
        rig.Connection = test;
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);
        await rig.Vm.AttachWikiFolderAsync(Other);
        Assert.Equal("위키: other-wiki ▾", rig.Vm.WikiChipText);

        rig.Connection = dev;
        Assert.Equal("위키: sample-wiki ▾", rig.Vm.WikiChipText);
        Assert.Null(rig.Wiki.ActiveId); // 접속 없음 칸은 건드리지 않는다
        rig.Connection = null;
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);

        // 접속 dev 에서 다른 위키를 고르고 「위키 없이」 를 골라도 test 의 선택은 그대로다.
        rig.Connection = dev;
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.Select && c.Header == "other-wiki"));
        Assert.Equal("위키: other-wiki ▾", rig.Vm.WikiChipText);
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.None));
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);
        Assert.False(rig.Wiki.ByConnection.ContainsKey(dev));
        Assert.Equal("other-wiki", rig.Wiki.ActiveFor(test)?.Name);

        // 지우면 그 위키를 고른 모든 접속에서 빠진다.
        rig.Connection = test;
        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.Remove));
        Assert.Empty(rig.Wiki.ByConnection);
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);
        Assert.Single(rig.Wiki.Entries);
    }

    // ---- 붙이기 -------------------------------------------------------------------------------

    [Fact]
    public async Task A_folder_with_neither_skill_nor_index_is_not_attached_and_the_chat_says_why()
    {
        var rig = Make();
        await rig.Vm.AttachWikiFolderAsync(Folder);

        Assert.Empty(rig.Wiki.Entries);
        Assert.Empty(rig.Dialogs.Requests);
        var text = Assert.IsType<ChatAssistantEntry>(Assert.Single(rig.Vm.Entries)).Text;
        Assert.StartsWith(WikiText.NothingToAttach, text, StringComparison.Ordinal);
        Assert.Contains("SKILL.md", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_chooser_opens_even_for_one_skill_and_consent_is_saved_with_its_fingerprint()
    {
        var rig = Make();
        var sql = Skill("sql");
        rig.Scanner.Set(Folder, hasIndex: false, sql);
        rig.Dialogs.Folder = Folder;

        var result = await rig.Flow.AttachAsync(null, null, CancellationToken.None);

        Assert.Equal(1, rig.Dialogs.ChooseCount);
        var request = Assert.Single(rig.Dialogs.Requests);
        Assert.Equal((Folder, WikiMode.Skill, "sql"), (request.Folder, request.Mode, request.SkillName));
        Assert.Equal(["Read", "Grep", "Glob", "Bash", "Write"], request.Tools);
        var entry = Assert.Single(rig.Wiki.Entries);
        Assert.Equal(result.Entry, entry);
        Assert.Equal(("sample-wiki", Folder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode), (entry.Name, entry.Folder, entry.Mode, entry.SkillName, entry.Agent));
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Skill, sql), entry.ConsentHash);
        Assert.Equal(entry.Id, rig.Wiki.ActiveId);
    }

    [Fact]
    public async Task Several_skills_open_the_chooser_and_codex_skills_are_never_picked_on_their_own()
    {
        var rig = Make();
        var report = Skill("report-sql");
        rig.Scanner.Set(Folder, hasIndex: true, Skill("sql"), report, Skill("codex-sql", agent: WikiAgentKind.Codex));
        rig.Dialogs.Choose = request => new WikiMethodChoice(WikiMode.Skill, request.Scan.Skills.Single(s => s.Name == "report-sql"), null);

        await rig.Flow.AttachAsync(Folder, null, CancellationToken.None);

        Assert.Equal(1, rig.Dialogs.ChooseCount);
        Assert.Equal("report-sql", Assert.Single(rig.Wiki.Entries).SkillName);

        // Codex 스킬이 앞에 있어도 고르기 창은 Claude Code 스킬을 미리 고른다.
        var single = Make();
        single.Scanner.Set(Other, hasIndex: false, Skill("codex-sql", agent: WikiAgentKind.Codex), Skill("sql"));
        await single.Flow.AttachAsync(Other, null, CancellationToken.None);
        Assert.Equal(1, single.Dialogs.ChooseCount);
        Assert.Equal(("sql", WikiAgentKind.ClaudeCode), (single.Wiki.Entries[0].SkillName, single.Wiki.Entries[0].Agent));

        // Codex 스킬뿐이고 index.md 가 없으면 붙이지 않는다.
        var codex = Make();
        codex.Scanner.Set(Other, hasIndex: false, Skill("codex-sql", agent: WikiAgentKind.Codex));
        var result = await codex.Flow.AttachAsync(Other, null, CancellationToken.None);
        Assert.Null(result.Entry);
        Assert.Equal(WikiText.CodexOnly, result.Message);
        Assert.Empty(codex.Wiki.Entries);
        Assert.Equal(0, codex.Dialogs.ChooseCount);
    }

    // ---- 방식 고르기 창 모델 ------------------------------------------------------------------

    [Fact]
    public void The_chooser_lists_codex_skills_disabled_and_preselects_the_first_claude_skill()
    {
        var scan = new WikiFolderScan(Folder, [Skill("codex-sql", agent: WikiAgentKind.Codex), Skill("sql"), Skill("notes", description: "")], ["index.md"]);
        var model = new WikiMethodDialogViewModel(new WikiMethodRequest(scan));

        Assert.Equal(["/codex-sql", "/sql", "/notes"], model.SkillChoices.Select(c => c.Name));
        Assert.False(model.SkillChoices[0].IsSelectable);
        Assert.Equal("Codex 는 다음 단계", model.SkillChoices[0].Note);
        Assert.Equal("/sql", model.SelectedSkill?.Name);
        Assert.True(model.IsSkillSelected);
        Assert.Equal("질문을 SQL 로 바꾼다", model.SelectedSkillDescription);
        Assert.Equal(new WikiMethodChoice(WikiMode.Skill, scan.Skills[1], null), model.Choice);

        // Codex 스킬은 골라도 넘어가지 않는다.
        model.SelectedSkill = model.SkillChoices[0];
        Assert.False(model.NextCommand.CanExecute(null));
        Assert.Null(model.Choice);
    }

    [Fact]
    public void Both_rows_are_enabled_with_their_tool_notes_and_switching_rows_changes_the_result()
    {
        var sql = Skill("sql");
        var scan = new WikiFolderScan(Folder, [sql], ["index.md", "modules/a/index.md"]);
        var model = new WikiMethodDialogViewModel(new WikiMethodRequest(scan));
        WikiMethodChoice? closed = null;
        model.CloseRequested += (_, c) => closed = c;

        Assert.True(model.CanUseSkill && model.CanUseIndex);
        Assert.Equal("실행·쓰기 포함(Read·Grep·Glob·Bash·Write)", model.SkillNote);
        Assert.Equal("읽기만(Read·Grep·Glob)", model.IndexNote);
        Assert.Equal(["index.md", "modules/a/index.md"], model.IndexChoices);
        Assert.Equal("index.md", model.SelectedIndex);

        model.IsIndexSelected = true;
        model.IsSkillSelected = false; // 라디오 그룹이 다른 단추를 끄며 넣는 false 는 무시한다
        Assert.Equal(WikiMode.Index, model.Mode);
        model.SelectedIndex = "modules/a/index.md";
        Assert.True(model.NextCommand.CanExecute(null));
        model.NextCommand.Execute(null);
        Assert.Equal(new WikiMethodChoice(WikiMode.Index, null, "modules/a/index.md"), closed);

        model.CancelCommand.Execute(null);
        Assert.Null(closed);
    }

    [Fact]
    public void A_missing_method_is_disabled_with_a_reason_and_the_other_one_is_chosen()
    {
        var indexOnly = new WikiMethodDialogViewModel(new WikiMethodRequest(new WikiFolderScan(Folder, [], ["modules/a/index.md"]), WikiMode.Skill, "sql"));
        Assert.False(indexOnly.CanUseSkill);
        Assert.False(indexOnly.HasSkillChoices);
        Assert.Equal("스킬 없음", indexOnly.SkillNote);
        Assert.Equal(WikiMode.Index, indexOnly.Mode);
        indexOnly.IsSkillSelected = true; // 꺼진 줄은 고를 수 없다
        Assert.Equal(WikiMode.Index, indexOnly.Mode);
        Assert.Equal(new WikiMethodChoice(WikiMode.Index, null, "modules/a/index.md"), indexOnly.Choice);

        var skillOnly = new WikiMethodDialogViewModel(new WikiMethodRequest(new WikiFolderScan(Folder, [Skill("sql")], []), WikiMode.Index));
        Assert.False(skillOnly.CanUseIndex);
        Assert.Equal("index.md 없음", skillOnly.IndexNote);
        Assert.Equal(WikiMode.Skill, skillOnly.Mode);

        var codexOnly = new WikiMethodDialogViewModel(new WikiMethodRequest(new WikiFolderScan(Folder, [Skill("codex-sql", agent: WikiAgentKind.Codex)], ["index.md"])));
        Assert.False(codexOnly.CanUseSkill);
        Assert.Equal("Codex 는 다음 단계", codexOnly.SkillNote);
        Assert.Equal(WikiMode.Index, codexOnly.Mode);
    }

    [Fact]
    public void The_chooser_preselects_the_given_skill_and_index_file()
    {
        var scan = new WikiFolderScan(Folder, [Skill("sql"), Skill("report-sql")], ["index.md", "modules/a/index.md", "modules/b/index.md"]);

        var skill = new WikiMethodDialogViewModel(new WikiMethodRequest(scan, WikiMode.Skill, "report-sql", Reason: "까닭"));
        Assert.Equal(("/report-sql", WikiMode.Skill), (skill.SelectedSkill?.Name, skill.Mode));
        Assert.True(skill.HasReason);

        var index = new WikiMethodDialogViewModel(new WikiMethodRequest(scan, WikiMode.Index, null, "modules/b/index.md"));
        Assert.Equal((WikiMode.Index, "modules/b/index.md"), (index.Mode, index.SelectedIndex));
        Assert.False(index.HasReason);

        // 옛 항목(index 파일 없음 = 맨 위)과 사라진 파일은 맨 위 / 첫 파일로.
        Assert.Equal("index.md", new WikiMethodDialogViewModel(new WikiMethodRequest(scan, WikiMode.Index)).SelectedIndex);
        Assert.Equal("index.md", new WikiMethodDialogViewModel(new WikiMethodRequest(scan, WikiMode.Index, null, "modules/z/index.md")).SelectedIndex);
    }

    [Fact]
    public Task The_chooser_window_shows_both_rows() => HeadlessHost.Run(async () =>
    {
        var scan = new WikiFolderScan(Folder, [Skill("sql"), Skill("codex-sql", agent: WikiAgentKind.Codex)], ["modules/a/index.md"]);
        var model = new WikiMethodDialogViewModel(new WikiMethodRequest(scan));
        var window = new WikiMethodDialog { DataContext = model };
        window.Show();
        await Task.Yield();

        Assert.True(window.FindControl<RadioButton>("SkillRadio")!.IsChecked);
        Assert.False(window.FindControl<RadioButton>("IndexRadio")!.IsChecked);
        Assert.True(window.FindControl<ComboBox>("SkillCombo")!.IsEnabled);
        Assert.False(window.FindControl<ComboBox>("IndexCombo")!.IsEnabled);
        Assert.Equal("읽기만(Read·Grep·Glob)", window.FindControl<TextBlock>("IndexNoteText")!.Text);

        window.FindControl<RadioButton>("IndexRadio")!.IsChecked = true;
        await HeadlessHost.WaitUntil(() => model.Mode == WikiMode.Index && window.FindControl<ComboBox>("IndexCombo")!.IsEnabled);
        Assert.False(window.FindControl<RadioButton>("SkillRadio")!.IsChecked);
        window.Close();
    });

    // ---- 붙이기(이어서) ------------------------------------------------------------------------

    [Fact]
    public async Task Cancelling_the_chooser_attaches_nothing_and_asks_no_consent()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: true, Skill("sql"));
        rig.Dialogs.Choose = _ => null;

        var result = await rig.Flow.AttachAsync(Folder, null, CancellationToken.None);

        Assert.Same(WikiAttachResult.Cancelled, result);
        Assert.Empty(rig.Dialogs.Requests);
        Assert.Empty(rig.Wiki.Entries);
    }

    [Fact]
    public async Task A_nested_index_file_chosen_in_the_chooser_is_confirmed_and_saved()
    {
        var rig = Make();
        rig.Scanner.SetIndexes(Folder, ["global/vault/index.md", "modules/a/index.md"], Skill("sql"));
        rig.Dialogs.Choose = _ => new WikiMethodChoice(WikiMode.Index, null, "modules/a/index.md");

        await rig.Vm.AttachWikiFolderAsync(Folder);

        var request = Assert.Single(rig.Dialogs.Requests);
        Assert.Equal((WikiMode.Index, (string?)null, "modules/a/index.md"), (request.Mode, request.SkillName, request.IndexPath));
        Assert.Equal("② modules/a/index.md", new WikiConsentViewModel(request).ModeText);
        var entry = Assert.Single(rig.Wiki.Entries);
        Assert.Equal((WikiMode.Index, "modules/a/index.md"), (entry.Mode, entry.IndexPath));
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Index, null, "modules/a/index.md"), entry.ConsentHash);
        Assert.Contains("② modules/a/index.md", Assert.IsType<ChatAssistantEntry>(rig.Vm.Entries[^1]).Text, StringComparison.Ordinal);

        // 지문이 같으면 보내기 전에 묻지 않는다.
        Assert.True(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Single(rig.Dialogs.Requests);
    }

    [Fact]
    public async Task Index_only_folder_attaches_in_index_mode_with_read_only_tools()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: true);

        await rig.Vm.AttachWikiFolderAsync(Folder);

        var request = Assert.Single(rig.Dialogs.Requests);
        Assert.Equal(WikiMode.Index, request.Mode);
        Assert.Equal(["Read", "Grep", "Glob"], request.Tools);
        var entry = Assert.Single(rig.Wiki.Entries);
        Assert.Equal((WikiMode.Index, (string?)null), (entry.Mode, entry.SkillName));
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Index, null), entry.ConsentHash);
        Assert.Contains("② index.md", Assert.IsType<ChatAssistantEntry>(rig.Vm.Entries[^1]).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Declining_consent_saves_nothing()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: true);
        rig.Dialogs.Confirm = false;

        var result = await rig.Flow.AttachAsync(Folder, null, CancellationToken.None);

        Assert.Same(WikiAttachResult.Cancelled, result);
        Assert.Empty(rig.Wiki.Entries);
        Assert.Null(rig.Wiki.ActiveId);
    }

    [Fact]
    public async Task Attaching_the_same_folder_again_updates_the_entry_instead_of_adding_one()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: true);
        rig.Scanner.Set(Other, hasIndex: true);
        var first = (await rig.Flow.AttachAsync(Folder, null, CancellationToken.None)).Entry!;
        await rig.Flow.AttachAsync(Other, null, CancellationToken.None);

        var sql = Skill("sql");
        rig.Scanner.Set(Folder, hasIndex: true, sql);
        rig.Dialogs.Choose = _ => new WikiMethodChoice(WikiMode.Skill, sql, null);
        var again = (await rig.Flow.AttachAsync(Folder, null, CancellationToken.None)).Entry!;

        Assert.Equal(WikiMode.Index, rig.Dialogs.MethodRequests[^1].Mode); // 붙어 있던 방식으로 미리 고른다
        Assert.Equal(2, rig.Wiki.Entries.Count);
        Assert.Equal((first.Id, first.Name), (again.Id, again.Name));
        Assert.Equal((WikiMode.Skill, "sql"), (again.Mode, again.SkillName));
        Assert.Equal(again, rig.Wiki.Entries.Single(e => e.Id == first.Id));
        Assert.Equal(first.Id, rig.Wiki.ActiveId);
    }

    // ---- 보내기 전 다시 확인 ------------------------------------------------------------------

    [Fact]
    public async Task EnsureConsent_passes_silently_while_the_fingerprint_matches_and_asks_again_when_the_skill_file_changes()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: false, Skill("sql", hash: "h1"));
        var entry = (await rig.Flow.AttachAsync(Folder, null, CancellationToken.None)).Entry!;
        Assert.Single(rig.Dialogs.Requests);

        Assert.True(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Single(rig.Dialogs.Requests);

        var changed = Skill("sql", hash: "h2");
        rig.Scanner.Set(Folder, hasIndex: false, changed);
        Assert.True(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal(2, rig.Dialogs.Requests.Count);
        Assert.Equal(WikiText.ReasonChanged, rig.Dialogs.Requests[^1].Reason);
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Skill, changed), rig.Wiki.Entries[0].ConsentHash);

        // 고친 지문으로는 다시 묻지 않는다(넘긴 항목이 옛 값이어도 설정의 값을 본다).
        Assert.True(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal(2, rig.Dialogs.Requests.Count);

        // 거절하면 false 이고 저장한 지문은 그대로다.
        rig.Scanner.Set(Folder, hasIndex: false, Skill("sql", hash: "h3"));
        rig.Dialogs.Confirm = false;
        Assert.False(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Skill, changed), rig.Wiki.Entries[0].ConsentHash);
    }

    [Fact]
    public async Task EnsureConsent_reopens_the_chooser_when_the_skill_is_gone_and_fails_when_nothing_is_left()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: true, Skill("sql"));
        var entry = (await rig.Flow.AttachAsync(Folder, null, CancellationToken.None)).Entry!;

        rig.Scanner.Set(Folder, hasIndex: true);
        Assert.True(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal("스킬 /sql 을 찾지 못했습니다. 방식을 다시 고르세요.", rig.Dialogs.MethodRequests[^1].Reason);
        var request = rig.Dialogs.Requests[^1];
        Assert.Equal(WikiMode.Index, request.Mode);
        Assert.Equal("스킬 /sql 을 찾지 못했습니다. 방식을 다시 고르세요.", request.Reason);
        Assert.Equal((WikiMode.Index, (string?)null, "index.md"), (rig.Wiki.Entries[0].Mode, rig.Wiki.Entries[0].SkillName, rig.Wiki.Entries[0].IndexPath));

        rig.Scanner.Set(Folder, hasIndex: false);
        var asked = (rig.Dialogs.Requests.Count, rig.Dialogs.ChooseCount);
        Assert.False(await rig.Flow.EnsureConsentAsync(rig.Wiki.Entries[0], CancellationToken.None));
        Assert.Equal(asked, (rig.Dialogs.Requests.Count, rig.Dialogs.ChooseCount));
    }

    [Fact]
    public async Task EnsureConsent_reopens_the_chooser_when_the_index_file_is_gone_and_cancelling_refuses()
    {
        var rig = Make();
        rig.Scanner.SetIndexes(Folder, ["modules/a/index.md", "modules/b/index.md"]);
        rig.Dialogs.Choose = _ => new WikiMethodChoice(WikiMode.Index, null, "modules/a/index.md");
        var entry = (await rig.Flow.AttachAsync(Folder, null, CancellationToken.None)).Entry!;

        rig.Scanner.SetIndexes(Folder, ["modules/b/index.md"]);
        rig.Dialogs.Choose = _ => null;
        Assert.False(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal("modules/a/index.md 을 찾지 못했습니다. 방식을 다시 고르세요.", rig.Dialogs.MethodRequests[^1].Reason);
        Assert.Single(rig.Dialogs.Requests);
        Assert.Equal("modules/a/index.md", rig.Wiki.Entries[0].IndexPath);

        rig.Dialogs.Choose = request => new WikiMethodDialogViewModel(request).Choice;
        Assert.True(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal("modules/b/index.md", rig.Wiki.Entries[0].IndexPath);
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Index, null, "modules/b/index.md"), rig.Wiki.Entries[0].ConsentHash);
    }

    [Fact]
    public async Task EnsureConsent_keeps_an_old_index_entry_without_an_index_path_confirmed()
    {
        var rig = Make();
        rig.Scanner.SetIndexes(Folder, ["index.md", "modules/a/index.md"]);
        var old = new AiWikiEntry(Guid.NewGuid(), "sample-wiki", Folder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, WikiConsent.Fingerprint(Folder, WikiMode.Index, null));
        await rig.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = new AiWikiSettings { Entries = [old], ActiveId = old.Id } } });

        Assert.True(await rig.Flow.EnsureConsentAsync(old, CancellationToken.None));
        Assert.Empty(rig.Dialogs.Requests);
        Assert.Equal(0, rig.Dialogs.ChooseCount);
    }

    [Fact]
    public async Task EnsureConsent_asks_for_an_entry_that_was_never_confirmed()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: true);
        var entry = new AiWikiEntry(Guid.NewGuid(), "sample-wiki", Folder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, null);
        await rig.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = new AiWikiSettings { Entries = [entry], ActiveId = entry.Id } } });

        Assert.True(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        Assert.Equal(WikiText.ReasonUnconfirmed, Assert.Single(rig.Dialogs.Requests).Reason);
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Index, null), rig.Wiki.Entries[0].ConsentHash);
    }

    // ---- 화면 · 글자 ---------------------------------------------------------------------------

    [Fact]
    public Task The_chip_sits_in_the_input_row_and_follows_the_view_model() => HeadlessHost.Run(async () =>
    {
        var rig = Make(new AiSettings { SystemCliId = AiProfilePresets.CodexCliId });
        var window = new Window { Width = 440, Height = 600, Content = new AiChatView { DataContext = rig.Vm } };
        window.Show();
        await Task.Yield();
        var view = (AiChatView)window.Content!;

        var chip = view.FindControl<Button>("WikiChip")!;
        Assert.False(chip.IsEnabled);
        Assert.Equal("위키 ▾", view.FindControl<TextBlock>("WikiChipText")!.Text);

        await rig.Settings.UpdateAsync(s => s with { Ai = new AiSettings() });
        rig.Vm.RefreshActiveModel();
        rig.Scanner.Set(Folder, hasIndex: true);
        await rig.Vm.AttachWikiFolderAsync(Folder);
        await HeadlessHost.WaitUntil(() => chip.IsEnabled && view.FindControl<TextBlock>("WikiChipText")!.Text == "위키: sample-wiki ▾");
        Assert.Contains("wikiOn", chip.Classes);
        window.Close();
    });

    [Fact]
    public void Every_wiki_text_has_an_english_entry()
    {
        var korean = typeof(WikiText).GetFields()
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Where(s => s.Any(c => c is >= '가' and <= '힣'))
            .ToList();

        Assert.True(korean.Count > 20);
        Assert.Empty(korean.Where(s => !LiteralTranslator.Table.ContainsKey(s)));
        Assert.Equal("Wiki: {0} ▾", LiteralTranslator.Table[WikiText.ChipActive]);
    }
}
