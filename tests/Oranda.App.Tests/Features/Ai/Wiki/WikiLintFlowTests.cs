using System.Runtime.CompilerServices;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Ai.Wiki;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Core.Settings;
using Oranda.Core.Storage;
using Oranda.Language.Ai.Wiki.Register;
using Oranda.Testing;

namespace Oranda.App.Tests.Features.Ai.Wiki;

/// <summary>
/// 위키 점검(2c Task 5): 접속의 기본 업무 SQL 위키 폴더에서 읽기 전용으로 sql-lint 를 돌려 대화에 보고한다.
/// 동의 거절·항목 없음·폴더 없음·AI 차단·AI 허용 끔이면 돌지 않는다. 실제 claude·디스크 폴더는 쓰지 않는다.
/// </summary>
public class WikiLintFlowTests
{
    private static readonly Guid Conn = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private const string Home = "/wikis/returns";
    private const string Report = "## 점검 결과\n- queries/m26/a.md: 사전에 없는 테이블 TB_RTN_HDR";

    private static readonly SqlWikiArea Area = new(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), "반품", Home);

    private sealed class FakeRunner : IWikiAgentRunner
    {
        public List<WikiRunRequest> Requests { get; } = [];

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            lock (Requests) Requests.Add(request);
            await Task.Yield();
            yield return new AiStarted("lint-session");
            yield return new AiTextDelta(Report);
            yield return new AiFinal(Report, null, "lint-session");
        }
    }

    private sealed class FakeConsent : IWikiConsentGate
    {
        public bool Accept { get; set; } = true;

        public List<AiWikiEntry> Asked { get; } = [];

        public Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct)
        {
            Asked.Add(entry);
            return Task.FromResult(Accept);
        }
    }

    private sealed class FakeConnections(IReadOnlyList<ConnectionProfile> profiles) : IConnectionStore
    {
        public Task<StoredDocument<ConnectionsDocument>> LoadAsync(CancellationToken ct) =>
            Task.FromResult(new StoredDocument<ConnectionsDocument>(new ConnectionsDocument { Profiles = profiles }));

        public Task SaveAsync(ConnectionsDocument document, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class EmptyScanner : IWikiFolderScanner
    {
        public WikiFolderScan Scan(string folder) => new(folder, [], []);
    }

    private sealed class NoDialogs : IWikiDialogs
    {
        public Task<string?> PickFolderAsync(CancellationToken ct, string? title = null) => Task.FromResult<string?>(null);

        public Task<WikiMethodChoice?> ChooseMethodAsync(WikiMethodRequest request, CancellationToken ct) => Task.FromResult<WikiMethodChoice?>(null);

        public Task<bool> ConfirmAsync(WikiConsentRequest request, CancellationToken ct) => Task.FromResult(false);

        public Task<string?> RenameAsync(WikiRenameRequest request, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<int?> ChooseTimeoutAsync(int currentSeconds, CancellationToken ct) => Task.FromResult<int?>(null);
    }

    private sealed record Rig(WikiLintFlow Flow, FakeRunner Runner, FakeConsent Consent, SettingsService Settings, AiWikiEntry? Entry);

    private static Rig Make(
        bool claude = true,
        AiAccessLevel? access = null,
        bool folderExists = true,
        bool entry = true,
        bool area = true,
        WikiMode mode = WikiMode.Skill,
        int timeoutSeconds = 420)
    {
        AiWikiEntry? sqlEntry = entry
            ? new AiWikiEntry(Guid.NewGuid(), "반품 · SQL", Area.SqlFolder, mode, mode == WikiMode.Skill ? "sql" : null, WikiAgentKind.ClaudeCode, null)
            : null;
        var other = new AiWikiEntry(Guid.NewGuid(), "팀 위키", "/wikis/team", WikiMode.Index, null, WikiAgentKind.ClaudeCode, null);
        var wiki = new AiWikiSettings { TimeoutSeconds = timeoutSeconds } with { Entries = sqlEntry is null ? [other] : [other, sqlEntry] };
        if (area)
        {
            wiki = wiki.WithArea(Area).WithAreaFor(Conn, Area.Id);
        }

        var ai = new AiSettings { Driver = claude ? AiDriverKind.ClaudeCode : AiDriverKind.None, Wiki = wiki };
        var store = new InMemorySettingsStore { Current = new AppSettings { Ai = ai } };
        var settings = new SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();

        var runner = new FakeRunner();
        var consent = new FakeConsent();
        var connections = new FakeConnections([new ConnectionProfile("DEV", "scott", "db.example.com:1521/DEV", Id: Conn, AiAccess: access)]);
        var flow = new WikiLintFlow(settings, runner, connections, consent, _ => folderExists);
        return new Rig(flow, runner, consent, settings, sqlEntry);
    }

    [Fact]
    public async Task Lint_runs_read_only_in_default_area_folder()
    {
        var rig = Make(mode: WikiMode.Index, timeoutSeconds: 420);

        var result = await rig.Flow.RunAsync(Conn, CancellationToken.None);

        Assert.True(result.Ran);
        Assert.False(result.Failed);
        Assert.Equal(Report, result.Text);
        var request = Assert.Single(rig.Runner.Requests);
        Assert.Equal(WikiToolProfile.ReadOnly, request.Profile);
        Assert.Equal(Area.SqlFolder, request.Folder);
        Assert.Null(request.ReadDirectories);
        Assert.Null(request.ResumeId);
        Assert.Equal(WikiMode.Index, request.Mode);
        Assert.Equal(WikiAgentKind.ClaudeCode, request.Agent);
        Assert.Equal(SqlWikiPrompts.Lint(WikiMode.Index), request.Prompt);
        Assert.Equal(TimeSpan.FromSeconds(420), request.Timeout);
        Assert.Same(rig.Entry, Assert.Single(rig.Consent.Asked)); // 기본 업무 폴더의 위키 항목으로 확인을 받는다
    }

    [Fact]
    public async Task Lint_uses_the_skill_prompt_for_a_skill_entry()
    {
        var rig = Make(mode: WikiMode.Skill);

        await rig.Flow.RunAsync(Conn, CancellationToken.None);

        var request = Assert.Single(rig.Runner.Requests);
        Assert.Equal(WikiMode.Skill, request.Mode);
        Assert.Equal(SqlWikiPrompts.Lint(WikiMode.Skill), request.Prompt);
        Assert.Equal(WikiToolProfile.ReadOnly, request.Profile);
    }

    [Fact]
    public async Task Lint_declined_consent_does_not_run()
    {
        var rig = Make();
        rig.Consent.Accept = false;

        var result = await rig.Flow.RunAsync(Conn, CancellationToken.None);

        Assert.False(result.Ran);
        Assert.Equal(WikiText.L(WikiText.LintConsentRefused), result.Text);
        Assert.Single(rig.Consent.Asked);
        Assert.Empty(rig.Runner.Requests);
    }

    [Fact]
    public async Task Lint_access_off_does_not_run()
    {
        var rig = Make(access: AiAccessLevel.Off);

        var result = await rig.Flow.RunAsync(Conn, CancellationToken.None);

        Assert.False(result.Ran);
        Assert.Equal(WikiText.L(WikiText.LintAccessOff), result.Text);
        Assert.Empty(rig.Consent.Asked); // 돌지 않을 점검에 확인 창을 띄우지 않는다
        Assert.Empty(rig.Runner.Requests);
    }

    [Fact]
    public async Task Lint_blocked_ai_does_not_run()
    {
        var rig = Make(claude: false);

        var result = await rig.Flow.RunAsync(Conn, CancellationToken.None);

        Assert.False(result.Ran);
        Assert.Equal(WikiAttachFlow.BlockedReason(rig.Settings.Current.Ai, ""), result.Text);
        Assert.Empty(rig.Consent.Asked);
        Assert.Empty(rig.Runner.Requests);
    }

    [Fact]
    public async Task Lint_missing_area_folder_does_not_run()
    {
        var rig = Make(folderExists: false);

        var result = await rig.Flow.RunAsync(Conn, CancellationToken.None);

        Assert.False(result.Ran);
        Assert.Equal(WikiText.F(WikiText.LintNoFolder, Area.SqlFolder), result.Text);
        Assert.False(rig.Flow.CanRun(rig.Settings.Current.Ai.Wiki, Conn));
        Assert.Empty(rig.Consent.Asked);
        Assert.Empty(rig.Runner.Requests);
    }

    [Fact]
    public async Task Lint_without_area_or_entry_does_not_run()
    {
        var noArea = Make(area: false);
        var result = await noArea.Flow.RunAsync(Conn, CancellationToken.None);
        Assert.False(result.Ran);
        Assert.Equal(WikiText.L(WikiText.LintNoArea), result.Text);
        Assert.False(noArea.Flow.CanRun(noArea.Settings.Current.Ai.Wiki, Conn));

        var noEntry = Make(entry: false);
        result = await noEntry.Flow.RunAsync(Conn, CancellationToken.None);
        Assert.False(result.Ran);
        Assert.Equal(WikiText.L(WikiText.LintNoEntry), result.Text);
        Assert.False(noEntry.Flow.CanRun(noEntry.Settings.Current.Ai.Wiki, Conn));

        Assert.Empty(noArea.Runner.Requests);
        Assert.Empty(noEntry.Runner.Requests);
        Assert.Empty(noEntry.Consent.Asked);
    }

    [Fact]
    public async Task Lint_uses_the_consented_entry_when_one_folder_has_two_entries()
    {
        var rig = Make(mode: WikiMode.Skill);
        var consented = new AiWikiEntry(Guid.NewGuid(), "반품 · SQL 2", Area.SqlFolder, WikiMode.Index, null, WikiAgentKind.ClaudeCode, "hash");
        await rig.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = s.Ai.Wiki with { Entries = [.. s.Ai.Wiki.Entries, consented] } } }, CancellationToken.None);

        var result = await rig.Flow.RunAsync(Conn, CancellationToken.None);

        Assert.True(result.Ran);
        Assert.Equal([consented], rig.Consent.Asked); // 확인 전인 앞 항목이 아니라 확인한 항목
        Assert.Equal(WikiMode.Index, Assert.Single(rig.Runner.Requests).Mode);
    }

    [Fact]
    public async Task Lint_does_not_fall_back_to_the_last_area()
    {
        // 다른 접속에서 반품에 등록해 마지막 업무만 반품이다(이 접속에 정해 둔 업무 없음): 점검하지 않는다.
        var rig = Make(area: false);
        await rig.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = s.Ai.Wiki.WithArea(Area) with { LastAreaId = Area.Id } } }, CancellationToken.None);

        var result = await rig.Flow.RunAsync(Conn, CancellationToken.None);

        Assert.False(result.Ran);
        Assert.Equal(WikiText.L(WikiText.LintNoArea), result.Text);
        Assert.Empty(rig.Runner.Requests);
    }

    // ---- 대화 창 ----

    private static AiChatViewModel Chat(Rig rig)
    {
        var vm = new AiChatViewModel { SettingsProvider = () => rig.Settings.Current.Ai };
        vm.Wiki = new WikiAttachFlow(new EmptyScanner(), rig.Settings, new NoDialogs());
        vm.WikiLint = rig.Flow;
        vm.ConnectionIdProvider = () => Conn;
        vm.OnConnectionMaybeChanged();
        return vm;
    }

    [Fact]
    public async Task Lint_result_is_added_to_chat()
    {
        var rig = Make();
        var vm = Chat(rig);
        var menu = vm.BuildWikiMenu();
        var lint = Assert.Single(menu, c => c.Action == WikiMenuAction.Lint);
        Assert.True(lint.IsEnabled);
        Assert.Equal("위키 점검", lint.Header);
        Assert.Equal(WikiMenuAction.Timeout, menu[^1].Action); // 시간 제한 바로 앞, 구분선 뒤
        Assert.Same(lint, menu[^2]);
        Assert.Equal(WikiMenuAction.Separator, menu[^3].Action);

        await vm.RunWikiMenuAsync(lint);

        Assert.Collection(
            vm.Entries,
            e => Assert.Equal("위키 점검", Assert.IsType<ChatUserEntry>(e).Text),
            e => Assert.Equal(Report, Assert.IsType<ChatAssistantEntry>(e).Text));
        Assert.False(vm.IsRunning);
        Assert.True(vm.WikiChipEnabled);
        Assert.Null(vm.ResumeId); // 점검 세션은 대화의 이어 말하기가 아니다
        Assert.Single(rig.Runner.Requests);
    }

    [Fact]
    public async Task Lint_not_run_reason_is_added_to_chat_and_menu_item_is_disabled()
    {
        var rig = Make(folderExists: false);
        var vm = Chat(rig);
        var lint = Assert.Single(vm.BuildWikiMenu(), c => c.Action == WikiMenuAction.Lint);
        Assert.False(lint.IsEnabled);

        await vm.RunWikiMenuAsync(lint);

        Assert.Empty(rig.Runner.Requests);
        Assert.Collection(
            vm.Entries,
            e => Assert.Equal("위키 점검", Assert.IsType<ChatUserEntry>(e).Text),
            e => Assert.Equal(WikiText.F(WikiText.LintNoFolder, Area.SqlFolder), Assert.IsType<ChatAssistantEntry>(e).Text));
        Assert.False(vm.IsRunning);
    }

    [Fact]
    public void Menu_has_no_lint_item_without_the_flow()
    {
        var rig = Make();
        var vm = Chat(rig);
        vm.WikiLint = null;

        Assert.DoesNotContain(vm.BuildWikiMenu(), c => c.Action == WikiMenuAction.Lint);
    }
}
