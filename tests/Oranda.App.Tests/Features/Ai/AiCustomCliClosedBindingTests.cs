using System.Runtime.CompilerServices;
using Avalonia.Threading;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.ConnectionManager;
using Oranda.App.Features.DedicatedSession;
using Oranda.App.Features.SqlEditor;
using Oranda.App.Shell.Settings;
using Oranda.App.Tests.Features.ConnectionManager;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Connection;
using Oranda.Core.Extensibility;
using Oranda.Core.Sessions;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 활성 SQL 탭이 접속이 닫힌 접속에 묶여 있을 때(보이는 접속 없음)의 기타 CLI 일반 대화. 「연결 없음」 과 달리 그 접속이 운영이거나 알 수 없으면 가림 대상으로 보고 보내지 않는다.
/// 실제 <see cref="SessionRouter"/>·접속 저장소·런처의 <c>GeneralContextAsync</c> 를 지난다(시험 틀이 접속 정보를 고정값으로 주지 않는다).
/// </summary>
[Collection("GridEditStatics")]
public sealed class AiCustomCliClosedBindingTests
{
    private sealed class Rig : IDisposable
    {
        private readonly SqlEditorHost _previousHost = SqlEditorHost.Current;

        public Rig()
        {
            SqlEditorHost.Current = Host;
            Fx.Sessions.PublishOpened = true;
            Fx.Container.AddInstance<IConnectionService>(Fx.Service);
            Fx.Container.AddInstance<IEditorContext>(new EditorContext { Host = Host });
            Fx.Container.AddInstance<IAiDriver>(Driver);
            Fx.Container.AddInstance<Oranda.Core.Ai.Bridge.IAgentBridgeHost>(new NoPipeHost()); // 시험마다 실제 파이프를 열지 않는다
            Router = SessionRouter.Resolve(Fx.Container);
            Registry = DedicatedSessionCommands.Resolve(Fx.Container);
            Settings = new SettingsService(new MemoryStore());
            Fx.Container.AddInstance(Settings);
            Launcher = new AiTuningLauncher(Fx.Container) { ChatOverride = () => Task.FromResult<AiChatViewModel?>(Chat) };
        }

        public ServiceFixture Fx { get; } = new();

        public RecordingDriver Driver { get; } = new();

        public SqlEditorHost Host { get; } = new();

        public SessionRouter Router { get; }

        public DedicatedSessionRegistry Registry { get; }

        public SettingsService Settings { get; }

        public AiTuningLauncher Launcher { get; }

        public AiChatViewModel Chat { get; } = new();

        /// <summary>접속 이름·환경으로 저장하고 접속해 활성 SQL 탭에 묶는다.</summary>
        public async Task<ISession> TabOnAsync(string name, ConnectionEnvironment environment)
        {
            var profile = await Fx.Service.SaveProfileAsync(new ConnectionProfile(name, "scott", "localhost:1521/FREEPDB1", Environment: environment), null, false, default);
            var outcome = await Fx.Service.ConnectAsync(profile, "pw", default);
            Assert.True(outcome.IsConnected, outcome.Message);
            HeadlessHost.PumpIfOnUiThread();
            Host.EnsureWorkspace();
            var tab = Host.NewDocument();
            tab.Document.Text = "select 1 from dual";
            Host.Active = tab;
            Assert.Equal(SessionSelect.Selected, await Router.SelectAsync(outcome.Session!));
            HeadlessHost.PumpIfOnUiThread();
            return outcome.Session!;
        }

        public async Task UseCustomCliAsync() =>
            await Settings.UpdateAsync(s => s with { Ai = AiCustomCliRig.CustomSettings() });

        /// <summary>PL/SQL 문서가 활성인 것처럼 두고 그 문서가 쓰는 세션을 정한다.</summary>
        public void ShowPlsqlDocumentOn(ISession? session)
        {
            Registry.SqlDocumentActive = () => false;
            Router.ActiveDocument = () => new FakeDocument(session);
            Registry.Refocus();
            HeadlessHost.PumpIfOnUiThread();
        }

        /// <summary>대화 창에서 글을 보내고 대화 줄에 결과(안내나 답)가 생길 때까지 기다린다.</summary>
        public async Task SendAsync(string text)
        {
            Launcher.EnsureChat(Chat);
            Chat.Draft = text;
            Chat.SendCommand.Execute(null);
            await HeadlessHost.WaitUntil(() => Driver.Last is not null || Chat.Entries.OfType<ChatAssistantEntry>().Any(e => e.Text.Length > 0));
            await Task.Delay(30);
        }

        public void Dispose()
        {
            SqlEditorHost.Current = _previousHost;
            Fx.Dispose();
        }
    }

    internal sealed class RecordingDriver : IAiDriver
    {
        public AiDriverCapabilities Capabilities { get; } = new(false, true, true, false, false, true);

        public AiRequest? Last { get; private set; }

        public async IAsyncEnumerable<AiEvent> RunAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Last = request;
            yield return new AiFinal("답", null, "s");
            await Task.Yield();
        }
    }

    /// <summary>파이프를 열지 않는 다리. 위키 실행기도 이 다리를 끝점으로 받는다(다리 없음 = 앱 도구 없이 돈다).</summary>
    private sealed class NoPipeHost : Oranda.Core.Ai.Bridge.IAgentBridgeHost, Oranda.Platform.Ai.Bridge.IAgentBridgeEndpoint
    {
        public string? PipeName => null;

        public string Start() => "pipe-example";
    }

    private sealed class MemoryStore : Oranda.Core.Storage.ISettingsStore
    {
        private Oranda.Core.Settings.AppSettings _current = new();

        public Task<Oranda.Core.Storage.StoredDocument<Oranda.Core.Settings.AppSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(new Oranda.Core.Storage.StoredDocument<Oranda.Core.Settings.AppSettings>(_current));

        public Task SaveAsync(Oranda.Core.Settings.AppSettings settings, CancellationToken ct)
        {
            _current = settings;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public Task A_closed_production_tab_blocks_a_custom_cli_general_chat() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.UseCustomCliAsync();
        var session = await rig.TabOnAsync("prod", ConnectionEnvironment.Production);
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None); // 탭은 운영 접속에 묶인 채 접속만 닫혔다
        HeadlessHost.PumpIfOnUiThread();
        Assert.Equal(session.Profile.Id, rig.Router.ShownMissing);

        await rig.SendAsync("이 테이블에서 뭘 지워도 돼?");

        Assert.Null(rig.Driver.Last);
        Assert.Contains(AiTuningCustomCli.MaskingBlockedText, rig.Chat.Entries.OfType<ChatAssistantEntry>().Select(e => e.Text));
    });

    [Fact]
    public Task A_closed_tab_whose_connection_is_no_longer_stored_is_closed_too() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.UseCustomCliAsync();
        var session = await rig.TabOnAsync("gone", ConnectionEnvironment.Development);
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None);
        await rig.Fx.Service.DeleteProfileAsync(session.Profile.Id, CancellationToken.None); // 환경을 알 수 없다
        HeadlessHost.PumpIfOnUiThread();

        await rig.SendAsync("질문");

        Assert.Null(rig.Driver.Last);
        Assert.Contains(AiTuningCustomCli.MaskingBlockedText, rig.Chat.Entries.OfType<ChatAssistantEntry>().Select(e => e.Text));
    });

    [Fact]
    public Task A_closed_development_tab_does_not_block_a_custom_cli_general_chat() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.UseCustomCliAsync();
        var session = await rig.TabOnAsync("dev", ConnectionEnvironment.Development);
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None);
        HeadlessHost.PumpIfOnUiThread();

        await rig.SendAsync("질문");

        Assert.NotNull(rig.Driver.Last);
        Assert.False(rig.Driver.Last!.MaskingRequired);
    });

    [Fact]
    public Task Text_typed_on_a_closed_production_tab_leaves_only_after_a_confirmation() => Ui.Run(async () =>
    {
        using var rig = new Rig(); // 기본 설정 = Claude Code, 가림 설정은 꺼짐
        var asked = 0;
        var answer = false;
        rig.Launcher.ConfirmTextOverride = (notice, _) =>
        {
            asked++;
            Assert.True(notice.Masking);
            return Task.FromResult(answer);
        };
        var session = await rig.TabOnAsync("prod", ConnectionEnvironment.Production);
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None);
        HeadlessHost.PumpIfOnUiThread();

        rig.Launcher.EnsureChat(rig.Chat);
        rig.Chat.Draft = "질문";
        rig.Chat.SendCommand.Execute(null);
        await HeadlessHost.WaitUntil(() => asked == 1 || rig.Driver.Last is not null);
        await HeadlessHost.WaitUntil(() => !rig.Chat.IsBusy && !rig.Chat.IsRunning);
        Assert.Equal(1, asked);
        Assert.Null(rig.Driver.Last); // 취소하면 아무것도 나가지 않는다

        answer = true;
        await rig.SendAsync("질문");

        Assert.Equal(2, asked);
        Assert.NotNull(rig.Driver.Last);
        Assert.Null(rig.Driver.Last!.Expected!.CustomCliCommandHash);
    });

    [Fact]
    public Task Text_typed_on_a_closed_development_tab_is_not_asked_about() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        var asked = 0;
        rig.Launcher.ConfirmTextOverride = (_, _) =>
        {
            asked++;
            return Task.FromResult(true);
        };
        var session = await rig.TabOnAsync("dev", ConnectionEnvironment.Development);
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None);
        HeadlessHost.PumpIfOnUiThread();

        await rig.SendAsync("질문");

        Assert.NotNull(rig.Driver.Last);
        Assert.Equal(0, asked);
    });

    private sealed class FakeDocument(ISession? session) : IConnectionDocument
    {
        public ISession? Session { get; private set; } = session;

        public bool IsSessionBusy { get; set; }

        public event EventHandler? SessionChanged;

        public bool UseSession(ISession session)
        {
            Session = session;
            SessionChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }

        public void Attach(ISession session) => UseSession(session);
    }

    [Fact]
    public Task A_plsql_document_on_a_production_session_blocks_a_custom_cli_because_the_shown_connection_follows_the_document() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.UseCustomCliAsync();
        var prod = await rig.TabOnAsync("prod", ConnectionEnvironment.Production);
        await rig.TabOnAsync("dev", ConnectionEnvironment.Development); // 지금 접속은 개발
        rig.ShowPlsqlDocumentOn(prod);

        var scope = await rig.Launcher.GeneralContextAsync(CancellationToken.None);
        Assert.Equal(ConnectionEnvironment.Production, scope.Context!.Environment); // 보이는 접속이 문서의 세션을 따라간다: 지적한 틈은 재현되지 않는다
        Assert.True(scope.Masking);
        Assert.False(scope.UnsafeBinding);

        await rig.SendAsync("이 패키지 설명해 줘");

        Assert.Null(rig.Driver.Last);
        Assert.Contains(AiTuningCustomCli.MaskingBlockedText, rig.Chat.Entries.OfType<ChatAssistantEntry>().Select(e => e.Text));
    });

    [Fact]
    public Task A_plsql_document_on_the_shown_development_session_does_not_block() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.UseCustomCliAsync();
        var dev = await rig.TabOnAsync("dev", ConnectionEnvironment.Development);
        rig.ShowPlsqlDocumentOn(dev);

        var scope = await rig.Launcher.GeneralContextAsync(CancellationToken.None);

        Assert.False(scope.UnsafeBinding);
    });

    [Fact]
    public Task The_tuning_command_on_a_custom_cli_explains_before_the_start_dialog_and_the_chat_input_shows_an_unusable_row() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.UseCustomCliAsync();
        await rig.TabOnAsync("dev", ConnectionEnvironment.Development);

        await rig.Launcher.RunAsync(CancellationToken.None);

        Assert.Equal(AiTuningCustomCli.TuningText, Assert.Single(rig.Chat.Entries.OfType<ChatAssistantEntry>()).Text);
        Assert.False(rig.Chat.IsTuning);

        rig.Launcher.EnsureChat(rig.Chat);
        Assert.Null(rig.Chat.UnavailableReason); // 실행할 수 있는 줄이면 입력은 그대로 열려 있다
        await rig.Settings.UpdateAsync(s => s with { Ai = new Oranda.Core.Settings.AiSettings { SystemCliId = "custom:gone" } });
        Assert.Equal(AiTuningCustomCli.UnavailableText, rig.Chat.UnavailableReason);
    });

    [Fact]
    public Task A_plsql_document_still_waiting_for_its_session_blocks_a_custom_cli() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        await rig.UseCustomCliAsync();
        await rig.TabOnAsync("dev", ConnectionEnvironment.Development);
        rig.ShowPlsqlDocumentOn(null); // 복원된 문서: 접속을 기다리는 중

        var scope = await rig.Launcher.GeneralContextAsync(CancellationToken.None);

        Assert.True(scope.UnsafeBinding);
    });

    // ---- 사용자 문제 제보 2026-12-11: 앱을 다시 연 직후(탭은 접속에 묶였지만 접속하지 않음) 위키 프롬프트가 「DB: 모름 · 접속 스키마: 모름」 이었다 ----

    private sealed class WikiRunner : IWikiAgentRunner
    {
        public List<WikiRunRequest> Requests { get; } = [];

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            await Task.Yield();
            const string answer = "```sql oranda\nSELECT ename FROM EMP\n```";
            yield return new AiStarted("wiki-s");
            yield return new AiFinal(answer, null, "wiki-s");
        }
    }

    private sealed class YesConsent : IWikiConsentGate
    {
        public Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct) => Task.FromResult(true);
    }

    private static readonly AiWikiEntry BoundWiki = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-0000000000b1"), "업무 위키", "/tmp/example-wiki", WikiMode.Index, null, WikiAgentKind.ClaudeCode, "hash-b");

    /// <summary>이 접속에 위키를 켜고(Claude Code 기본 설정) 가짜 실행기·확인을 붙인다.</summary>
    private static async Task<WikiRunner> UseWikiAsync(Rig rig, Guid connectionId)
    {
        var runner = new WikiRunner();
        rig.Fx.Container.AddInstance<IWikiAgentRunner>(runner);
        rig.Fx.Container.AddInstance<IWikiConsentGate>(new YesConsent());
        await rig.Settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = new AiWikiSettings { Entries = [BoundWiki] }.WithActive(connectionId, BoundWiki.Id) } }); // 그 접속에만(접속 없음 자리는 비움)
        return runner;
    }

    private static async Task SendWikiAsync(Rig rig, WikiRunner runner, string text)
    {
        rig.Launcher.EnsureChat(rig.Chat);
        rig.Chat.Draft = text;
        rig.Chat.SendCommand.Execute(null);
        await HeadlessHost.WaitUntil(() => runner.Requests.Count > 0 || rig.Driver.Last is not null);
        await HeadlessHost.WaitUntil(() => !rig.Chat.IsBusy && !rig.Chat.IsRunning);
        await Task.Delay(30);
    }

    [Fact]
    public Task A_closed_development_tab_is_carried_as_the_bound_connection_without_changing_the_general_scope() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        var session = await rig.TabOnAsync("dev", ConnectionEnvironment.Development);
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None);
        HeadlessHost.PumpIfOnUiThread();

        var scope = await rig.Launcher.GeneralContextAsync(CancellationToken.None);

        // 일반 대화가 보는 값은 「연결 없음」 그대로
        Assert.Null(scope.Context);
        Assert.Null(scope.ConnectionId);
        Assert.False(scope.Masking);
        Assert.False(scope.UnsafeBinding);
        var bound = Assert.IsType<AiBoundConnection>(scope.Bound);
        Assert.Equal(session.Profile.Id, bound.Id);
        Assert.Equal(Dbms.Oracle, bound.Dbms);
        Assert.Equal("SCOTT", bound.Schema);
        Assert.False(bound.Masking);
        Assert.Equal(AiAccessLevel.Off, bound.Context!.AccessLevel); // 세션이 없다: DB 도구는 닫힌다
        Assert.Equal(AiAccessPolicy.Effective(session.Profile), bound.AccessLevel); // 위키가 편집기 SQL 을 싣는가는 실제 수준으로(자리값 「끔」 이 아니다)
        Assert.NotEqual(AiAccessLevel.Off, bound.AccessLevel);
    });

    [Fact]
    public Task A_closed_production_tab_is_carried_by_id_only() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        var session = await rig.TabOnAsync("prod", ConnectionEnvironment.Production);
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None);
        HeadlessHost.PumpIfOnUiThread();

        var scope = await rig.Launcher.GeneralContextAsync(CancellationToken.None);

        Assert.True(scope.UnsafeBinding);
        Assert.True(scope.Masking); // 가림 설정이 꺼져 있어도 운영 접속의 대화다
        Assert.Null(scope.Context);
        var bound = Assert.IsType<AiBoundConnection>(scope.Bound);
        Assert.True(bound.Masking);
        Assert.Equal(session.Profile.Id, bound.Id); // 위키 고르기에만
        Assert.Null(bound.Context);
        Assert.Null(bound.Schema);
    });

    [Fact]
    public Task A_wiki_question_on_a_closed_development_tab_carries_its_db_schema_and_sql() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        var session = await rig.TabOnAsync("dev", ConnectionEnvironment.Development);
        var runner = await UseWikiAsync(rig, session.Profile.Id);
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None);
        HeadlessHost.PumpIfOnUiThread();

        await SendWikiAsync(rig, runner, "쿼리에 비즈니스 설명을 붙여줘");

        var prompt = Assert.Single(runner.Requests).Prompt;
        Assert.Null(rig.Driver.Last);
        Assert.Contains("- DB: Oracle · 접속 스키마: SCOTT", prompt, StringComparison.Ordinal);
        Assert.Contains("select 1 from dual", prompt, StringComparison.Ordinal);
        Assert.Contains(rig.Host.Tabs, t => t.Document.Text.Contains("SELECT ename FROM EMP", StringComparison.Ordinal) && t.ConnectionProfileId == session.Profile.Id);
    });

    [Fact]
    public Task A_wiki_question_on_a_closed_production_tab_sends_no_sql() => Ui.Run(async () =>
    {
        using var rig = new Rig();
        var session = await rig.TabOnAsync("prod", ConnectionEnvironment.Production);
        var runner = await UseWikiAsync(rig, session.Profile.Id);
        var asked = 0;
        rig.Launcher.ConfirmTextOverride = (_, _) =>
        {
            asked++;
            return Task.FromResult(true);
        };
        await rig.Fx.Service.DisconnectAsync(session, CancellationToken.None);
        HeadlessHost.PumpIfOnUiThread();

        await SendWikiAsync(rig, runner, "쿼리에 비즈니스 설명을 붙여줘");

        Assert.Equal(1, asked); // 운영 접속의 대화: 입력한 글은 확인을 받고 나간다
        var prompt = Assert.Single(runner.Requests).Prompt; // 그 접속의 위키(위키 칩이 보이는 것과 같다)
        Assert.Contains("- DB: 모름 · 접속 스키마: 모름", prompt, StringComparison.Ordinal);
        Assert.Contains("- 지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("select 1 from dual", prompt, StringComparison.Ordinal);
    });
}
