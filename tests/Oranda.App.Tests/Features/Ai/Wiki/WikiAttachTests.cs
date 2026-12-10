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

/// <summary>AI 대화의 위키 칩과 붙이기 흐름(설계 2026-12-10-llm-wiki-connection §4): 살피기 · 스킬 고르기 · 확인 · 저장 · 다시 확인.</summary>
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

        public void Set(string folder, bool hasIndex, params WikiSkill[] skills) => Scans[folder] = new WikiFolderScan(folder, skills, hasIndex);

        public WikiFolderScan Scan(string folder)
        {
            Count++;
            return Scans.TryGetValue(folder, out var scan) ? scan : new WikiFolderScan(folder, [], false);
        }
    }

    private sealed class FakeDialogs : IWikiDialogs
    {
        public string? Folder { get; set; }

        public Func<WikiFolderScan, WikiSkill?> Choose { get; set; } = scan => scan.Skills.FirstOrDefault(s => s.Agent == WikiAgentKind.ClaudeCode);

        public bool Confirm { get; set; } = true;

        public int ChooseCount { get; private set; }

        public List<WikiConsentRequest> Requests { get; } = [];

        public Task<string?> PickFolderAsync(CancellationToken ct) => Task.FromResult(Folder);

        public Task<WikiSkill?> ChooseSkillAsync(WikiFolderScan scan, CancellationToken ct)
        {
            ChooseCount++;
            return Task.FromResult(Choose(scan));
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
        Assert.Equal("방식 바꾸기: ② index.md", menu[4].Header);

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
    public async Task Switch_mode_is_offered_only_when_both_methods_work_and_remove_turns_the_chip_off()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: false, Skill("sql"));
        await rig.Vm.AttachWikiFolderAsync(Folder);
        Assert.DoesNotContain(rig.Vm.BuildWikiMenu(), c => c.Action == WikiMenuAction.SwitchMode);

        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.Remove));
        Assert.Empty(rig.Wiki.Entries);
        Assert.Null(rig.Wiki.ActiveId);
        Assert.Equal("위키 ▾", rig.Vm.WikiChipText);
    }

    [Fact]
    public async Task Switching_from_skill_to_index_asks_again_and_saves_the_new_fingerprint()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: true, Skill("sql"));
        await rig.Vm.AttachWikiFolderAsync(Folder);

        await rig.Vm.RunWikiMenuAsync(rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.SwitchMode));

        var entry = Assert.Single(rig.Wiki.Entries);
        Assert.Equal(WikiMode.Index, entry.Mode);
        Assert.Null(entry.SkillName);
        Assert.Equal(WikiConsent.Fingerprint(Folder, WikiMode.Index, null), entry.ConsentHash);
        Assert.Equal(2, rig.Dialogs.Requests.Count);
        Assert.Equal(WikiAttachFlow.IndexTools, rig.Dialogs.Requests[^1].Tools);
        Assert.Equal("방식 바꾸기: ① 스킬", rig.Vm.BuildWikiMenu().Single(c => c.Action == WikiMenuAction.SwitchMode).Header);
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
    public async Task One_skill_is_used_without_the_chooser_and_consent_is_saved_with_its_fingerprint()
    {
        var rig = Make();
        var sql = Skill("sql");
        rig.Scanner.Set(Folder, hasIndex: false, sql);
        rig.Dialogs.Folder = Folder;

        var result = await rig.Flow.AttachAsync(null, null, CancellationToken.None);

        Assert.Equal(0, rig.Dialogs.ChooseCount);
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
        rig.Dialogs.Choose = scan => scan.Skills.Single(s => s.Name == "report-sql");

        await rig.Flow.AttachAsync(Folder, null, CancellationToken.None);

        Assert.Equal(1, rig.Dialogs.ChooseCount);
        Assert.Equal("report-sql", Assert.Single(rig.Wiki.Entries).SkillName);

        // 고를 수 있는 Claude Code 스킬이 하나뿐이면 Codex 스킬이 있어도 고르기 창 없이 그것을 쓴다.
        var single = Make();
        single.Scanner.Set(Other, hasIndex: false, Skill("codex-sql", agent: WikiAgentKind.Codex), Skill("sql"));
        await single.Flow.AttachAsync(Other, null, CancellationToken.None);
        Assert.Equal(0, single.Dialogs.ChooseCount);
        Assert.Equal(("sql", WikiAgentKind.ClaudeCode), (single.Wiki.Entries[0].SkillName, single.Wiki.Entries[0].Agent));

        // Codex 스킬뿐이고 index.md 가 없으면 붙이지 않는다.
        var codex = Make();
        codex.Scanner.Set(Other, hasIndex: false, Skill("codex-sql", agent: WikiAgentKind.Codex));
        var result = await codex.Flow.AttachAsync(Other, null, CancellationToken.None);
        Assert.Null(result.Entry);
        Assert.Equal(WikiText.CodexOnly, result.Message);
        Assert.Empty(codex.Wiki.Entries);
    }

    [Fact]
    public void The_chooser_lists_codex_skills_disabled_and_preselects_the_first_claude_skill()
    {
        var scan = new WikiFolderScan(Folder, [Skill("codex-sql", agent: WikiAgentKind.Codex), Skill("sql"), Skill("notes", description: "")], true);
        var model = new WikiSkillDialogViewModel(scan);

        Assert.Equal(["/codex-sql", "/sql", "/notes"], model.Choices.Select(c => c.Name));
        Assert.False(model.Choices[0].IsSelectable);
        Assert.Equal("Codex 는 다음 단계", model.Choices[0].Note);
        Assert.Equal("/sql", model.Selected?.Name);
        model.Selected = model.Choices[0];
        Assert.False(model.ChooseCommand.CanExecute(null));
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

        rig.Scanner.Set(Folder, hasIndex: true, Skill("sql"));
        var again = (await rig.Flow.AttachAsync(Folder, null, CancellationToken.None)).Entry!;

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
    public async Task EnsureConsent_offers_index_when_the_skill_is_gone_and_fails_when_nothing_is_left()
    {
        var rig = Make();
        rig.Scanner.Set(Folder, hasIndex: true, Skill("sql"));
        var entry = (await rig.Flow.AttachAsync(Folder, null, CancellationToken.None)).Entry!;

        rig.Scanner.Set(Folder, hasIndex: true);
        Assert.True(await rig.Flow.EnsureConsentAsync(entry, CancellationToken.None));
        var request = rig.Dialogs.Requests[^1];
        Assert.Equal(WikiMode.Index, request.Mode);
        Assert.Equal("스킬 /sql 을 찾지 못해 index.md 방식으로 붙입니다.", request.Reason);
        Assert.Equal((WikiMode.Index, (string?)null), (rig.Wiki.Entries[0].Mode, rig.Wiki.Entries[0].SkillName));

        rig.Scanner.Set(Folder, hasIndex: false);
        var asked = rig.Dialogs.Requests.Count;
        Assert.False(await rig.Flow.EnsureConsentAsync(rig.Wiki.Entries[0], CancellationToken.None));
        Assert.Equal(asked, rig.Dialogs.Requests.Count);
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
