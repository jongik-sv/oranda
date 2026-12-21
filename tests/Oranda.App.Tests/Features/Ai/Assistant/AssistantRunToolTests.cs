using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Run;
using Oranda.App.Features.Ai.External.Editor;
using Oranda.App.Features.Ai.External.Run;
using Oranda.App.Features.Execution;
using Oranda.App.Tests.Features.Ai.External;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.History;
using Oranda.Core.Sessions;
using Oranda.Core.Storage;
using Oranda.Core.Transfer;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 앱 안 대화의 「돌려서 엑셀로」(사용자 결정 2026-12-21): new_tab → run_tab(실행 카드) → export_result(저장 카드).
/// 실행·저장은 사람이 카드를 눌러야 하고, 저장 경로는 사람이 저장 대화상자에서 고른다. 탭은 대화의 접속 것만, 운영 접속은 카드로만, 끔은 거부.
/// 실행 엔진·세션·전송은 가짜, 실행 경로(<see cref="RunTabHandler"/>·<see cref="ExportResultHandler"/>)·카드·관문은 실제다.
/// </summary>
[Collection("GridEditStatics")]
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed partial class AssistantRunToolTests : IDisposable
{
    /// <summary>사용자 문제 보고(2026-12-21)의 쿼리 모양: TB_ 테이블의 컬럼·주석·테이블명, 감사 컬럼 제외.</summary>
    private const string ReportQuery =
        "SELECT c.table_name, tc.comments AS table_comment, c.column_name, cc.comments AS column_comment\n"
        + "FROM all_tab_columns c\n"
        + "LEFT JOIN all_tab_comments tc ON tc.owner = c.owner AND tc.table_name = c.table_name\n"
        + "LEFT JOIN all_col_comments cc ON cc.owner = c.owner AND cc.table_name = c.table_name AND cc.column_name = c.column_name\n"
        + "WHERE c.owner = USER AND c.table_name LIKE 'TB\\_%' ESCAPE '\\'\n"
        + "  AND c.column_name NOT IN ('REG_ID', 'REG_DT', 'UPD_ID', 'UPD_DT')\n"
        + "ORDER BY c.table_name, c.column_id";

    private readonly string _folder = Directory.CreateTempSubdirectory("oranda-chat-run-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private sealed class FakeTransfer : IDataTransferService
    {
        public List<(SqlStatement Query, ExportOptions Options)> Exports { get; } = [];

        public Exception? Fail { get; set; }

        public async Task<TransferSummary> ExportAsync(ISession s, SqlStatement query, IReadOnlyDictionary<string, BindValue> binds, ExportOptions options, Stream destination, IProgress<long>? progress, CancellationToken ct)
        {
            Exports.Add((query, options));
            await destination.WriteAsync(Encoding.UTF8.GetBytes("NEW"), ct);
            if (Fail is { } fail)
            {
                throw fail;
            }

            return new TransferSummary(3, TimeSpan.FromMilliseconds(1));
        }

        public Task<TransferSummary> ExportRowsAsync(IReadOnlyList<ResultColumn> columns, IAsyncEnumerable<IReadOnlyList<object?>> rows, ExportOptions options, Stream destination, IProgress<long>? progress, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<TransferSummary> ImportAsync(ISession s, ImportOptions options, Stream source, IProgress<long>? progress, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class FakePicker : IAssistantSavePicker
    {
        public string? File { get; set; }

        public string? Folder { get; set; }

        public List<(string Name, string Format)> Asked { get; } = [];

        public int FolderAsked { get; private set; }

        public Task<string?> PickFileAsync(string suggestedName, string format, CancellationToken ct)
        {
            Asked.Add((suggestedName, format));
            return Task.FromResult(File);
        }

        public Task<string?> PickFolderAsync(CancellationToken ct)
        {
            FolderAsked++;
            return Task.FromResult(Folder);
        }
    }

    private sealed class Connections(params ConnectionProfile[] profiles) : IConnectionStore, IServiceProvider
    {
        public ConnectionProfile[] Profiles { get; set; } = profiles;

        public Task<StoredDocument<ConnectionsDocument>> LoadAsync(CancellationToken ct) =>
            Task.FromResult(new StoredDocument<ConnectionsDocument>(new ConnectionsDocument { Profiles = Profiles }));

        public Task SaveAsync(ConnectionsDocument document, CancellationToken ct) => Task.CompletedTask;

        public object? GetService(Type serviceType) => serviceType == typeof(IConnectionStore) ? this : null;
    }

    /// <summary>작은따옴표 글을 :v1… 로 가리고 되돌리는 시험용 가림(사전에 없는 자리표시는 되돌리지 못한다).</summary>
    private sealed partial class Masker : ISqlLiteralMasker
    {
        public LiteralVault CreateVault(string statementText) => new();

        public SqlMaskResult Mask(string sql, LiteralVault vault) => SqlMaskResult.Ok(Quoted().Replace(sql, m => vault.Add(m.Value)));

        public SqlRestoreResult Restore(string sql, LiteralVault vault)
        {
            foreach (Match m in Placeholder().Matches(sql))
            {
                if (vault.IsOwnPlaceholder(m.Value) && !vault.TryGetRaw(m.Value, out _))
                {
                    return SqlRestoreResult.Unknown(m.Value);
                }
            }

            return SqlRestoreResult.Ok(Placeholder().Replace(sql, m => vault.TryGetRaw(m.Value, out var raw) ? raw : m.Value));
        }

        public string MaskPredicate(string predicate, LiteralVault vault) => Quoted().Replace(predicate, m => vault.Add(m.Value));

        [GeneratedRegex("'[^']*'")]
        private static partial Regex Quoted();

        [GeneratedRegex(@":v\d+", RegexOptions.IgnoreCase)]
        private static partial Regex Placeholder();
    }

    /// <summary>대화 하나: 카드 받기·실행 범위를 붙이고, 세 처리자와 진짜 관문을 묶는다.</summary>
    private sealed class Chat : IDisposable
    {
        private readonly IDisposable _cards;
        private readonly IDisposable _scope;

        public Chat(RunTabHandlerTests.Env env, string folder, LiteralVault? vault = null, bool mask = false, ConnectionProfile? chatProfile = null)
        {
            Env = env;
            Profile = chatProfile ?? env.Rig.Profile;
            Store = new Connections(env.Rig.Profile);
            _cards = CardHost.Attach(RunId, Cards.Add);
            _scope = CardHost.Runs.Attach(RunId, new AssistantRunInfo(Profile.Id, vault, mask, LocalAi: false));
            Func<Guid, CancellationToken, Task<ConnectionProfile?>> profiles = (id, ct) => AssistantRunScopes.ProfileAsync(Store, id, ct);
            Editor = new ExternalEditorService { HostSource = () => env.Rig.Host };
            NewTab = new NewTabAssistantHandler(Editor, CardHost, Store) { Profiles = profiles };
            Run = new RunTabCardHandler(CardHost, Store) { Runner = env.Run, Host = env.Rig.Host, Profiles = profiles };
            var parts = new ExternalRunParts { Host = env.Rig.Host, Controller = env.Rig.Controller, Guard = env.Guard, Transfer = Transfer, OpenFolder = _ => Task.CompletedTask };
            Save = new ExportResultCardHandler(CardHost, Store) { Exporter = new ExportResultHandler(Store) { Parts = parts }, Picker = Picker, Host = env.Rig.Host, Profiles = profiles };
            ResultReader = new GetResultAssistantHandler(CardHost, Store) { Host = env.Rig.Host, Profiles = profiles };
            var errorServices = new Oranda.App.Shell.Composition.ServiceContainer();
            errorServices.AddInstance<Oranda.Core.Events.IEventBus>(ErrorBus);
            LastError = new Oranda.App.Features.Ai.External.Results.GetLastErrorHandler(errorServices) { Host = env.Rig.Host };
            BindReader = new GetBindsAssistantHandler(CardHost, Store) { Host = env.Rig.Host, Profiles = profiles };
            BindWriter = new SetBindsAssistantHandler(CardHost, Store) { Host = env.Rig.Host, Parts = parts, Profiles = profiles };
            Check = new CheckSqlAssistantHandler(Editor, CardHost, Store) { Tools = LanguageTool, Masker = new Masker(), Profiles = profiles };
            Format = new FormatSqlAssistantHandler(Editor, CardHost, Store) { Tools = LanguageTool, Masker = new Masker(), Profiles = profiles };
            Propose = new ProposeEditAssistantHandler(Editor, CardHost, Store) { Host = env.Rig.Host, Profiles = profiles };
            HistoryReader = new GetHistoryAssistantHandler(CardHost, Store) { History = History, Masker = new Masker(), Profiles = profiles };
            HistoryOpener = new OpenHistoryAssistantHandler(Editor, CardHost, Store) { History = History, Profiles = profiles };
            Gate = AssistantTestGate.Create(
                Database,
                [NewTab, Run, Save, ResultReader, BindReader, BindWriter, Check, Format, Propose, HistoryReader, HistoryOpener],
                masker: new Masker(),
                runScopes: new AssistantRunScopes(CardHost, Store),
                appHandlers: [LastError]);
            Session = new AgentSession(new AgentRunScope(RunId, new ConnectionProfile(string.Empty, string.Empty, string.Empty), new AiContext(string.Empty, ConnectionEnvironment.Development, AiAccessLevel.Off)) { Assistant = true });
            Folder = folder;
        }

        public const string RunId = "run-chat";

        public RunTabHandlerTests.Env Env { get; }

        public ConnectionProfile Profile { get; }

        public Connections Store { get; }

        public string Folder { get; }

        public AssistantCardHost CardHost { get; } = new();

        public List<object> Cards { get; } = [];

        public FakeTransfer Transfer { get; } = new();

        public FakePicker Picker { get; } = new();

        public CountingDatabase Database { get; } = new();

        public ExternalEditorService Editor { get; }

        public NewTabAssistantHandler NewTab { get; }

        public RunTabCardHandler Run { get; }

        public ExportResultCardHandler Save { get; }

        public GetResultAssistantHandler ResultReader { get; }

        public GetBindsAssistantHandler BindReader { get; }

        public SetBindsAssistantHandler BindWriter { get; }

        public CheckSqlAssistantHandler Check { get; }

        public FormatSqlAssistantHandler Format { get; }

        public ProposeEditAssistantHandler Propose { get; }

        public HistoryList History { get; } = new();

        public GetHistoryAssistantHandler HistoryReader { get; }

        public OpenHistoryAssistantHandler HistoryOpener { get; }

        /// <summary>마지막 실행 오류를 담는 버스(<see cref="ExecutionState.For"/>).</summary>
        public Oranda.App.Features.Ai.External.Results.GetLastErrorHandler LastError { get; }

        public Oranda.Core.Events.EventBus ErrorBus { get; } = new();

        public AgentGate Gate { get; }

        public AgentSession Session { get; }

        public async Task<AgentGateResponse> CallAsync(string tool, JsonObject args) => await Gate.CallToolAsync(Session, tool, args, CancellationToken.None);

        public static JsonObject Result(AgentGateResponse response)
        {
            Assert.False(response.Result.IsError, response.Result.Text);
            return JsonNode.Parse(response.Result.Text)!.AsObject();
        }

        public static string? Code(AgentGateResponse response) => response.Result.IsError ? (string?)JsonNode.Parse(response.Result.Text)!["code"] : null;

        public AssistantActionCard Card(int index) => Assert.IsType<AssistantActionCard>(Cards[index]);

        public void Dispose()
        {
            _scope.Dispose();
            _cards.Dispose();
            Env.Dispose();
        }
    }

    private Chat Open(string text = "SELECT n FROM sample_orders", ConnectionEnvironment environment = ConnectionEnvironment.Development, LiteralVault? vault = null, bool mask = false) =>
        new(new RunTabHandlerTests.Env(text, environment, profileId: Guid.NewGuid()), _folder, vault, mask); // 저장된 접속처럼 id 가 있다(빈 id 는 오류 상태가 「접속 없음」 으로 본다)

    // ---------------------------------------------------------------- 끝까지(보고된 예)

    [Fact]
    public Task Report_example_writes_the_query_runs_it_after_the_card_and_saves_xlsx_where_the_person_picked() => Ui.Run(async () =>
    {
        using var chat = Open(text: string.Empty);
        var path = Path.Combine(_folder, "TB 컬럼 목록.xlsx");
        chat.Picker.File = path;

        // 1. AI 가 쿼리를 새 탭에 쓴다(대화의 접속에 묶인다, 실행하지 않는다).
        var opened = Chat.Result(await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = ReportQuery, ["title"] = "TB 컬럼 목록" }));
        var tabId = (string)opened["tab_id"]!;
        Assert.Null(opened["title"]); // 탭 이름은 모델에게 가지 않는다
        var tab = Assert.Single(chat.Env.Rig.Host.Tabs, t => t.TabId.ToString() == tabId);
        Assert.Equal(ReportQuery, tab.Text);
        Assert.Equal(chat.Profile.Id, tab.ConnectionProfileId);
        Assert.Equal("AI·TB 컬럼 목록", tab.Title);
        Assert.Empty(chat.Env.Rig.Exec.Statements);

        // 2. 실행 카드: 부탁만 받고 실행하지 않는다.
        var run = Chat.Result(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["tab"] = tabId }));
        Assert.Equal("needs_user", (string?)run["status"]);
        Assert.Equal("run", (string?)run["card"]);

        // 3. 저장 카드: 결과가 아직 없어도 카드는 만든다.
        var save = Chat.Result(await chat.CallAsync(AppToolNames.ExportResult, new JsonObject { ["tab"] = tabId, ["format"] = "xlsx" }));
        Assert.Equal("needs_user", (string?)save["status"]);
        Assert.Equal(2, chat.Cards.Count);
        Assert.Empty(chat.Env.Rig.Exec.Statements);
        Assert.Equal(0, chat.Database.Acquired);

        // 사람이 「실행」 → 그 탭 결과 그리드에 실행(출처 Agent, 가드를 지남).
        var runCard = chat.Card(0);
        Assert.Equal(AssistantRunText.RunTitle, runCard.Title);
        Assert.Equal("대상: AI·TB 컬럼 목록", runCard.TargetText);
        Assert.Contains("ESCAPE", runCard.Detail, StringComparison.Ordinal);
        await runCard.ActCommand.ExecuteAsync(null);
        Assert.True(runCard.IsFinished);
        Assert.Equal("실행했습니다 · 3행", runCard.Status);
        Assert.Equal(ReportQuery, Assert.Single(chat.Env.Rig.Exec.Statements).Text);
        Assert.Equal(HistorySource.Agent, Assert.Single(chat.Env.Rig.Exec.SingleOptions)!.Source);
        Assert.Contains(ReportQuery, chat.Env.Guard.Checked);

        // 사람이 「저장…」 → 저장 대화상자에서 고른 경로로, 서버에서 다시 읽어 쓴다.
        var saveCard = chat.Card(1);
        Assert.Equal("저장…", saveCard.ActionLabel);
        await saveCard.ActCommand.ExecuteAsync(null);
        Assert.Equal([("TB 컬럼 목록.xlsx", "xlsx")], chat.Picker.Asked);
        Assert.True(saveCard.IsFinished, saveCard.Status);
        Assert.Equal("저장했습니다 · 3행 · TB 컬럼 목록.xlsx", saveCard.Status);
        Assert.Equal("NEW", await File.ReadAllTextAsync(path));
        var (query, options) = Assert.Single(chat.Transfer.Exports);
        Assert.Contains("ESCAPE", query.Text, StringComparison.Ordinal);
        Assert.Equal(TransferFormat.Xlsx, options.Format);
        Assert.Equal(0, chat.Database.Acquired); // 관문은 DB 세션을 잡지 않는다(실행은 탭 세션)
    });

    [Fact]
    public Task Saving_before_running_says_why_and_can_be_pressed_again() => Ui.Run(async () =>
    {
        using var chat = Open();
        chat.Picker.File = Path.Combine(_folder, "orders.csv");
        Chat.Result(await chat.CallAsync(AppToolNames.ExportResult, new JsonObject { ["format"] = "csv" }));
        var card = chat.Card(0);

        await card.ActCommand.ExecuteAsync(null);

        Assert.False(card.IsFinished);
        Assert.Equal(AssistantRunText.NoResultYet, card.Status);
        Assert.Empty(chat.Picker.Asked); // 결과가 없으면 경로부터 묻지 않는다

        Assert.False((await chat.Env.RunAsync()).IsError); // 사람이 실행했다
        await card.ActCommand.ExecuteAsync(null);
        Assert.True(card.IsFinished, card.Status);
        Assert.True(File.Exists(Path.Combine(_folder, "orders.csv")));
    });

    // ---------------------------------------------------------------- 실행 카드

    [Fact]
    public Task Run_card_does_not_run_when_the_tab_changed_after_it_was_made() => Ui.Run(async () =>
    {
        using var chat = Open();
        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, []));
        chat.Env.Tab.Document.Insert(0, " ");

        var card = chat.Card(0);
        await card.ActCommand.ExecuteAsync(null);

        Assert.True(card.IsFinished);
        Assert.Equal(AssistantRunText.Stale, card.Status);
        Assert.Empty(chat.Env.Rig.Exec.Statements);
    });

    [Fact]
    public Task Dismissing_a_card_runs_nothing_and_turns_the_buttons_off() => Ui.Run(async () =>
    {
        using var chat = Open();
        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, []));
        var card = chat.Card(0);

        card.DismissCommand.Execute(null);

        Assert.True(card.IsFinished);
        Assert.False(card.ActCommand.CanExecute(null));
        Assert.Equal("그만두었습니다. SQL 을 실행하지 않았습니다.", card.Status);
        Assert.Empty(chat.Env.Rig.Exec.Statements);
    });

    [Fact]
    public Task Same_request_twice_leaves_one_waiting_card() => Ui.Run(async () =>
    {
        using var chat = Open();
        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, []));
        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, []));

        Assert.Single(chat.Cards);
    });

    [Theory]
    [InlineData("SELECT 1 FROM dual;\nSELECT 2 FROM dual;", AgentErrorCodes.SqlNotSingleQuery)]
    [InlineData("DELETE FROM sample_orders", AgentErrorCodes.SqlNotSingleQuery)]
    [InlineData("", AgentErrorCodes.NoStatement)]
    public Task Run_card_is_not_made_for_what_cannot_run(string text, string code) => Ui.Run(async () =>
    {
        using var chat = Open(text);

        var response = await chat.CallAsync(AppToolNames.RunTab, []);

        Assert.Equal(code, Chat.Code(response));
        Assert.Empty(chat.Cards);
    });

    [Fact]
    public Task Tabs_of_another_connection_or_none_are_refused() => Ui.Run(async () =>
    {
        using var chat = Open();
        var other = chat.Env.Rig.Host.NewDocument("SELECT 1 FROM dual");
        other.ConnectionProfileId = Guid.NewGuid();
        var unbound = chat.Env.Rig.Host.NewDocument("SELECT 1 FROM dual");
        unbound.ConnectionProfileId = null;

        Assert.Equal(AgentErrorCodes.Locked, Chat.Code(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["tab"] = other.TabId.ToString() })));
        Assert.Equal(AgentErrorCodes.ConnectionRequired, Chat.Code(await chat.CallAsync(AppToolNames.ExportResult, new JsonObject { ["tab"] = unbound.TabId.ToString(), ["format"] = "csv" })));
        Assert.Equal(AgentErrorCodes.TabNotFound, Chat.Code(await chat.CallAsync(AppToolNames.RunTab, new JsonObject { ["tab"] = Guid.NewGuid().ToString() })));
        Assert.Empty(chat.Cards);
    });

    [Fact]
    public Task Production_tab_gets_a_card_with_a_warning_and_runs_only_after_the_press() => Ui.Run(async () =>
    {
        using var chat = Open(environment: ConnectionEnvironment.Production, vault: new LiteralVault(), mask: true);

        var made = Chat.Result(await chat.CallAsync(AppToolNames.RunTab, []));

        Assert.Equal("needs_user", (string?)made["status"]);
        var card = chat.Card(0);
        Assert.EndsWith(AssistantRunText.ProductionNote, card.Note, StringComparison.Ordinal);
        Assert.Empty(chat.Env.Rig.Exec.Statements);
        await card.ActCommand.ExecuteAsync(null);
        Assert.Single(chat.Env.Rig.Exec.Statements);
    });

    [Fact]
    public Task Turning_access_off_after_the_card_was_made_stops_the_press() => Ui.Run(async () =>
    {
        using var chat = Open();
        Chat.Result(await chat.CallAsync(AppToolNames.RunTab, []));
        chat.Store.Profiles = [chat.Env.Rig.Profile with { AiAccess = AiAccessLevel.Off }];

        var card = chat.Card(0);
        await card.ActCommand.ExecuteAsync(null);

        Assert.True(card.IsFinished);
        Assert.Equal(AssistantRunText.NotAllowed, card.Status);
        Assert.Empty(chat.Env.Rig.Exec.Statements);
    });

    [Fact]
    public Task Chat_connection_turned_off_refuses_every_run_tool() => Ui.Run(async () =>
    {
        using var chat = Open();
        chat.Store.Profiles = [chat.Env.Rig.Profile with { AiAccess = AiAccessLevel.Off }];

        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = "SELECT 1 FROM dual" })));
        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.RunTab, [])));
        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.ExportResult, new JsonObject { ["format"] = "xlsx" })));
        Assert.Empty(chat.Cards);
        Assert.Single(chat.Env.Rig.Host.Tabs);
    });

    [Fact]
    public Task A_finished_turn_takes_no_more_cards() => Ui.Run(async () =>
    {
        using var chat = Open();
        var session = new AgentSession(new AgentRunScope("run-other", chat.Session.Profile, chat.Session.Context) { Assistant = true });

        var response = await chat.Gate.CallToolAsync(session, AppToolNames.RunTab, new JsonObject(), CancellationToken.None);

        Assert.Equal(AgentErrorCodes.ConnectionRequired, Chat.Code(response)); // 붙은 범위가 없다: 접속 없는 범위로 닫는다
        Assert.Empty(chat.Cards);
    });

    // ---------------------------------------------------------------- 새 탭

    [Fact]
    public Task New_tab_on_production_takes_a_select_but_not_a_change() => Ui.Run(async () =>
    {
        using var chat = Open(environment: ConnectionEnvironment.Production, vault: new LiteralVault(), mask: true);

        var refused = await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = "INSERT INTO t VALUES (1)" });
        Assert.Equal(AgentErrorCodes.Environment, Chat.Code(refused));
        Assert.Single(chat.Env.Rig.Host.Tabs);

        var opened = Chat.Result(await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = "SELECT 1 FROM dual" }));
        Assert.Equal(2, chat.Env.Rig.Host.Tabs.Count);
        Assert.NotNull(opened["tab_id"]);
    });

    [Fact]
    public Task New_tab_in_a_masked_chat_gets_the_original_values_back() => Ui.Run(async () =>
    {
        var vault = new LiteralVault();
        var placeholder = vault.Add("'TB\\_%'");
        using var chat = Open(vault: vault, mask: true);

        var opened = Chat.Result(await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = $"SELECT table_name FROM all_tables WHERE table_name LIKE {placeholder} ESCAPE '\\'" }));

        var tab = Assert.Single(chat.Env.Rig.Host.Tabs, t => t.TabId.ToString() == (string)opened["tab_id"]!);
        Assert.Equal("SELECT table_name FROM all_tables WHERE table_name LIKE 'TB\\_%' ESCAPE '\\'", tab.Text);
    });

    [Fact]
    public Task New_tab_change_statement_on_development_opens_with_the_review_notice() => Ui.Run(async () =>
    {
        using var chat = Open();

        var opened = Chat.Result(await chat.CallAsync(AppToolNames.NewTab, new JsonObject { ["text"] = "UPDATE t SET a = 1" }));

        var tab = Assert.Single(chat.Env.Rig.Host.Tabs, t => t.TabId.ToString() == (string)opened["tab_id"]!);
        Assert.NotNull(tab.AgentBar);
        Assert.Empty(chat.Env.Rig.Exec.Statements);
    });

    // ---------------------------------------------------------------- 저장 카드

    [Fact]
    public Task Closing_the_save_dialog_saves_nothing_and_keeps_the_button() => Ui.Run(async () =>
    {
        using var chat = Open();
        Assert.False((await chat.Env.RunAsync()).IsError);
        Chat.Result(await chat.CallAsync(AppToolNames.ExportResult, new JsonObject { ["format"] = "sql", ["table"] = "SAMPLE_ORDERS" }));
        var card = chat.Card(0);

        await card.ActCommand.ExecuteAsync(null); // 대화상자를 닫았다(Picker.File = null)

        Assert.False(card.IsFinished);
        Assert.Equal(string.Empty, card.Status);
        Assert.Empty(chat.Transfer.Exports);
        Assert.Equal([(chat.Env.Tab.Title + ".sql", "sql")], chat.Picker.Asked); // 탭 제목으로 이름을 제안한다
    });

    [Fact]
    public Task Replacing_a_file_the_person_confirmed_writes_the_new_one_and_drops_the_old() => Ui.Run(async () =>
    {
        using var chat = Open();
        Assert.False((await chat.Env.RunAsync()).IsError);
        var path = Path.Combine(_folder, "orders.csv");
        await File.WriteAllTextAsync(path, "OLD");
        chat.Picker.File = path;
        Chat.Result(await chat.CallAsync(AppToolNames.ExportResult, new JsonObject { ["format"] = "csv" }));

        await chat.Card(0).ActCommand.ExecuteAsync(null);

        Assert.True(chat.Card(0).IsFinished, chat.Card(0).Status);
        Assert.Equal("NEW", await File.ReadAllTextAsync(path));
        Assert.Equal([path], Directory.GetFiles(_folder));
    });

    [Fact]
    public Task A_failed_replace_puts_the_old_file_back() => Ui.Run(async () =>
    {
        using var chat = Open();
        Assert.False((await chat.Env.RunAsync()).IsError);
        var path = Path.Combine(_folder, "orders.csv");
        await File.WriteAllTextAsync(path, "OLD");
        chat.Picker.File = path;
        chat.Transfer.Fail = new IOException("disk full");
        Chat.Result(await chat.CallAsync(AppToolNames.ExportResult, new JsonObject { ["format"] = "csv" }));

        await chat.Card(0).ActCommand.ExecuteAsync(null);

        Assert.False(chat.Card(0).IsFinished);
        Assert.Equal("OLD", await File.ReadAllTextAsync(path));
        Assert.Equal([path], Directory.GetFiles(_folder));
    });

    [Fact]
    public Task Csv_of_every_result_asks_for_a_folder() => Ui.Run(async () =>
    {
        using var chat = Open();
        Assert.False((await chat.Env.RunAsync()).IsError);
        chat.Picker.Folder = _folder;
        Chat.Result(await chat.CallAsync(AppToolNames.ExportResult, new JsonObject { ["format"] = "csv", ["all"] = true }));
        var card = chat.Card(0);
        Assert.Equal(AssistantRunText.SaveAll, card.Detail);

        await card.ActCommand.ExecuteAsync(null);

        Assert.Equal(1, chat.Picker.FolderAsked);
        Assert.Empty(chat.Picker.Asked);
        Assert.True(card.IsFinished, card.Status);
        Assert.NotEmpty(chat.Transfer.Exports);
    });

    [Fact]
    public void Suggested_names_drop_the_ai_prefix_and_characters_files_cannot_hold()
    {
        Assert.Equal("TB 컬럼 목록.xlsx", AvaloniaAssistantSavePicker.SuggestedName("AI·TB 컬럼 목록", "xlsx"));
        Assert.Equal("a_b_c.csv", AvaloniaAssistantSavePicker.SuggestedName("a/b:c", "csv"));
        Assert.Equal("result.sql", AvaloniaAssistantSavePicker.SuggestedName("AI·", "sql"));
    }

    [Fact]
    public void Card_results_map_codes_to_what_the_person_can_do()
    {
        Assert.False(RunTabCardHandler.Describe(AppToolOutputs.Deny(AgentErrorCodes.TabBusy, "busy")).Finished);
        Assert.False(RunTabCardHandler.Describe(AppToolOutputs.Deny(AgentErrorCodes.Connection, "x")).Finished);
        Assert.True(RunTabCardHandler.Describe(AppToolOutputs.Deny(AgentErrorCodes.SqlUnsafe, "x")).Finished);
        Assert.Equal(AssistantRunText.FileTaken, ExportResultCardHandler.Describe(AppToolOutputs.Deny(AgentErrorCodes.FileExists, "x"), "/a/b.csv").Status);
        Assert.Equal(AssistantRunText.TableRequired, ExportResultCardHandler.Describe(AppToolOutputs.Deny(AgentErrorCodes.TableRequired, "x"), "/a/b.sql").Status);
    }

    // ---------------------------------------------------------------- 등록부·글

    [Fact]
    public void Registry_detach_keeps_a_newer_attachment()
    {
        var runs = new AssistantRunRegistry();
        var first = runs.Attach("r", new AssistantRunInfo(null, null, false, false));
        var second = runs.Attach("r", new AssistantRunInfo(Guid.NewGuid(), null, true, false));

        first.Dispose();
        Assert.True(runs.Find("r")!.MaskLiterals);
        second.Dispose();
        Assert.Null(runs.Find("r"));
    }

    [Fact]
    public Task Scope_with_an_unreadable_store_is_closed() => Ui.Run(async () =>
    {
        var host = new AssistantCardHost();
        using var _ = host.Runs.Attach("r", new AssistantRunInfo(Guid.NewGuid(), null, false, false));

        var scope = await new AssistantRunScopes(host, new Connections()).FindAsync("r", CancellationToken.None);

        Assert.NotNull(scope);
        Assert.Null(scope!.Connection); // 사라진 접속: 실행·저장 도구가 접속 없음으로 거부된다
        Assert.Null(await new AssistantRunScopes(host, new Connections()).FindAsync("nope", CancellationToken.None));
    });

    [Fact]
    public void Every_card_text_has_an_english_entry()
    {
        var table = Oranda.App.Features.Localization.LiteralTranslator.Table;
        Assert.All(AssistantRunText.All, t => Assert.True(table.ContainsKey(t), t));
    }
}
