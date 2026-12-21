using System.Runtime.CompilerServices;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;
using Oranda.Core.Settings;
using Oranda.Core.Text;
using Oranda.Language.Ai.Literals;
using Oranda.Language.Ai.Wiki;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 위키로 보내기(설계 2026-12-10-llm-wiki-connection §5·§6): 위키 칩이 켜지면 일반 대화 대신 위키 실행기로 가고, 답의 SQL 을 새 SQL 탭으로 연다(사용자 결정 2026-12-11).
/// 프롬프트(①·②), 가리는 대화의 편집기 문장 빼기, 새 탭·실행 의도·바인드 값, 쓰기·여러 문장·SQL 없음, 되묻기 이어 가기, 확인 거절, 실행기 오류.
/// </summary>
public class AiWikiChatTests
{
    private static readonly AiContext Connection = new("DEV-APP", ConnectionEnvironment.Development, AiAccessLevel.Query);

    private static readonly AiWikiEntry SkillWiki = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), "업무 위키", "/tmp/example-wiki", WikiMode.Skill, "nl2sql", WikiAgentKind.ClaudeCode, "hash-1");

    private static readonly AiWikiEntry IndexWiki = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"), "색인 위키", "/tmp/example-index-wiki", WikiMode.Index, null, WikiAgentKind.ClaudeCode, "hash-2");

    private static readonly Guid ConnectionA = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static readonly Guid ConnectionB = Guid.Parse("33333333-3333-3333-3333-333333333333");

    /// <summary>보낼 곳이 시스템 Claude Code 이고 접속 A 에 <paramref name="active"/> 위키를 켠 설정(위키는 접속마다 고른다).</summary>
    private static AiSettings ClaudeCode(AiWikiEntry? active, int timeoutSeconds = 90) => new()
    {
        Wiki = new AiWikiSettings { Entries = [SkillWiki, IndexWiki], TimeoutSeconds = timeoutSeconds }.WithActive(ConnectionA, active?.Id),
    };

    private sealed class FakeEditor : IEditorContext
    {
        public const string DefaultSql = "SELECT * FROM tb_sample WHERE code = '10'";

        public bool HasDocument { get; set; } = true;

        public string Text { get; set; } = DefaultSql;

        public TextRange Selection { get; set; } = new(0, 0);

        public int Caret { get; set; } = 5;

        public bool Accept { get; set; } = true;

        public List<TextEdit> Edits { get; } = [];

        /// <summary>활성 탭 id(위키가 새 탭을 열면 그 탭이 활성이 된다: <see cref="Harness"/> 가 맞춘다).</summary>
        public Guid TabId { get; set; } = Guid.Empty;

        public string? Title { get; set; } = "SQL 1";

        public Guid? ConnectionProfileId { get; set; }

        /// <summary>캐럿에 문장이 없다(주석 안·빈 줄).</summary>
        public bool NoStatement { get; set; }

        public EditorSnapshot? GetActiveDocument() =>
            HasDocument ? new EditorSnapshot(TabId, Text, Selection, Caret) { Title = Title, ConnectionProfileId = ConnectionProfileId } : null;

        public SqlStatement? GetCurrentStatement() => HasDocument && !NoStatement ? new(Text, new TextRange(0, Text.Length), StatementKind.Query) : null;

        public Task<bool> ProposeEditAsync(TextEdit edit, CancellationToken ct)
        {
            Edits.Add(edit);
            return Task.FromResult(Accept);
        }
    }

    private sealed class RecordingDriver : IAiDriver
    {
        public List<AiRequest> Requests { get; } = [];

        public AiDriverCapabilities Capabilities { get; } = new(false, true, true, false, false, true);

        public async IAsyncEnumerable<AiEvent> RunAsync(AiRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            await Task.Yield();
            yield return new AiFinal("일반 답 " + Requests.Count, null, "general-" + Requests.Count);
        }
    }

    /// <summary>정해 둔 사건을 내는 가짜 위키 실행기.</summary>
    private sealed class FakeRunner : IWikiAgentRunner
    {
        public List<WikiRunRequest> Requests { get; } = [];

        /// <summary>요청마다 낼 사건(기본: 세션 시작 → 글 조각 → 끝).</summary>
        public Func<WikiRunRequest, IReadOnlyList<AiEvent>> Events { get; set; } = _ => Answer("```sql oranda\nSELECT 1 FROM dual\n```");

        public static IReadOnlyList<AiEvent> Answer(string text, string session = "wiki-sess") =>
            [new AiStarted(session), new AiToolCall("c1", "Read", "index.md"), new AiTextDelta(text), new AiUsage(10, 20), new AiFinal(text, null, session)];

        public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add(request);
            foreach (var e in Events(request))
            {
                await Task.Yield();
                yield return e;
            }
        }
    }

    private sealed class FakeConsent : IWikiConsentGate
    {
        public bool Answer { get; set; } = true;

        public List<AiWikiEntry> Asked { get; } = [];

        /// <summary>확인 중에 하는 일(진짜 흐름이 항목을 고쳐 저장하는 것을 흉내 낸다).</summary>
        public Action<AiWikiEntry>? OnAsk { get; set; }

        public Task<bool> EnsureConsentAsync(AiWikiEntry entry, CancellationToken ct)
        {
            Asked.Add(entry);
            OnAsk?.Invoke(entry);
            return Task.FromResult(Answer);
        }
    }

    /// <summary>새 탭을 연 기록과 실행 기록을 남기는 가짜(앱에서는 <see cref="HostWikiSqlTabs"/>).</summary>
    private sealed class FakeTabs : IWikiSqlTabs
    {
        public bool Available { get; set; } = true;

        public bool RunResult { get; set; } = true;

        public List<(Guid Id, string Title, string Sql, Guid? Connection, IReadOnlyDictionary<string, string> Binds)> Opened { get; } = [];

        public List<Guid> Runs { get; } = [];

        public HashSet<Guid> Closed { get; } = [];

        /// <summary>탭마다 지금 글·접속·값을 정한 바인드(사용자가 고친 것처럼 시험이 바꾼다).</summary>
        public Dictionary<Guid, (string Title, string Text, Guid? Connection, Dictionary<string, string> Binds)> State { get; } = [];

        /// <summary>바인드만 바꾼 기록.</summary>
        public List<(Guid Id, IReadOnlyDictionary<string, string> Binds)> BindSets { get; } = [];

        /// <summary>새 탭을 열면(활성이 된다) 부른다.</summary>
        public Action<Guid, string, string, Guid?>? Opening { get; set; }

        /// <summary>탭마다 열 때 받은 질문(위키 등록이 쓴다).</summary>
        public Dictionary<Guid, string?> Questions { get; } = [];

        /// <summary>「위키에 등록」 을 누른 탭.</summary>
        public List<Guid> Registered { get; } = [];

        public event EventHandler<Guid>? TabClosed;

        /// <summary>탭을 닫는다(앱처럼 닫힘을 알린다).</summary>
        public void Close(Guid id)
        {
            Closed.Add(id);
            TabClosed?.Invoke(this, id);
        }

        public Guid? Open(string title, string sql, Guid? connectionProfileId, IReadOnlyDictionary<string, string> binds, string? question = null)
        {
            if (!Available)
            {
                return null;
            }

            var id = Guid.NewGuid();
            Opened.Add((id, title, sql, connectionProfileId, binds));
            Questions[id] = question;
            State[id] = (title, sql, connectionProfileId, new Dictionary<string, string>(binds, StringComparer.OrdinalIgnoreCase));
            Opening?.Invoke(id, title, sql, connectionProfileId);
            return id;
        }

        public Task<bool> RunAsync(Guid tabId, CancellationToken ct)
        {
            Runs.Add(tabId);
            return Task.FromResult(!Closed.Contains(tabId) && RunResult);
        }

        public bool IsOpen(Guid tabId) => !Closed.Contains(tabId);

        public Task<bool?> RegisterAsync(Guid tabId, CancellationToken ct)
        {
            if (Closed.Contains(tabId))
            {
                return Task.FromResult<bool?>(null);
            }

            Registered.Add(tabId);
            return Task.FromResult<bool?>(true);
        }

        public WikiTabSnapshot? Snapshot(Guid tabId) =>
            Closed.Contains(tabId) || !State.TryGetValue(tabId, out var tab) ? null : new WikiTabSnapshot(tab.Title, tab.Text, tab.Connection, [.. tab.Binds]);

        public IReadOnlyList<KeyValuePair<string, string>>? SetBinds(Guid tabId, IReadOnlyDictionary<string, string> binds)
        {
            if (Closed.Contains(tabId) || !State.TryGetValue(tabId, out var tab))
            {
                return null;
            }

            BindSets.Add((tabId, binds));
            var applied = new List<KeyValuePair<string, string>>();
            foreach (var (name, value) in binds)
            {
                var upper = name.TrimStart(':').ToUpperInvariant();
                if (tab.Text.Contains(":" + upper, StringComparison.OrdinalIgnoreCase)) // 글에 있는 이름만(앱은 set_binds 와 같은 검사)
                {
                    tab.Binds[upper] = value;
                    applied.Add(new(upper, value));
                }
            }

            return applied;
        }
    }

    private sealed class Harness
    {
        public RecordingDriver Driver { get; } = new();

        public FakeRunner Runner { get; } = new();

        public FakeConsent Consent { get; } = new();

        public FakeEditor Editor { get; } = new();

        public AiChatViewModel Chat { get; } = new();

        public AiSettings Settings { get; set; } = ClaudeCode(SkillWiki);

        /// <summary>정해 두면 흐름·대화 창이 이 설정(저장소의 지금 값)을 읽는다. 없으면 <see cref="Settings"/>.</summary>
        public Func<AiSettings>? Live { get; set; }

        private AiSettings Current => Live?.Invoke() ?? Settings;

        public bool Mask { get; set; }

        /// <summary>업무·참고 위키 폴더가 있는가(가짜, 기본은 모두 있다).</summary>
        public Func<string, bool> DirectoryExists { get; set; } = _ => true;

        public bool? SqlDocumentActive { get; set; } = true;

        public Guid? ConnectionId { get; set; } = ConnectionA;

        public FakeTabs Tabs { get; } = new();

        public List<AiImageSendNotice> TextConfirmed { get; } = [];

        public List<AiImageSendNotice> ImagesConfirmed { get; } = [];

        public List<AiImageSendNotice> ImagesAudited { get; } = [];

        /// <summary>이미지 확인 창의 답.</summary>
        public bool ImageAnswer { get; set; } = true;

        /// <summary>정해 두면 접속 정보로 이 값을 그대로 준다(접속하지 않은 접속에 묶인 탭·닫힌 묶임 등).</summary>
        public AiGeneralScope? Scope { get; set; }

        public AiTuningFlow Flow { get; }

        /// <param name="masker">가림 구현(가리는 대화의 편집기 SQL 을 가려 보낸다). null 이면 가림 기능이 없는 흐름.</param>
        public Harness(ISqlLiteralMasker? masker = null)
        {
            Flow = new AiTuningFlow(
                Editor, Driver, Chat, (_, _, _) => { },
                masker: masker,
                maskRequired: _ => Mask,
                settings: () => Current,
                generalContext: _ => Task.FromResult(Scope ?? new AiGeneralScope(Connection, Mask, ConnectionId, SqlDocumentActive, Dbms: Dbms.Tibero, Schema: "APP_USER")),
                confirmText: (notice, _) =>
                {
                    TextConfirmed.Add(notice);
                    return Task.FromResult(true);
                },
                wikiRunner: Runner,
                wikiConsent: Consent,
                wikiTabs: Tabs,
                confirmImages: (notice, _) =>
                {
                    ImagesConfirmed.Add(notice);
                    return Task.FromResult(ImageAnswer);
                },
                auditImages: (notice, _) =>
                {
                    ImagesAudited.Add(notice);
                    return Task.CompletedTask;
                },
                wikiDirectoryExists: f => DirectoryExists(f));
            Chat.SettingsProvider = () => Current;
            Flow.Attach();
            Tabs.Opening = (id, title, sql, connection) =>
            {
                // 앱에서는 새 탭이 활성이 된다: 편집기 맥락도 그 탭을 본다
                Editor.TabId = id;
                Editor.Title = title;
                Editor.Text = sql;
                Editor.ConnectionProfileId = connection;
            };
        }

        public async Task SendAsync(string text)
        {
            Chat.Draft = text;
            Chat.SendCommand.Execute(null);
            await Task.Delay(10);
            while (Chat.IsRunning || Flow.IsRunning || Chat.IsBusy)
            {
                await Task.Delay(5);
            }

            await Task.Delay(20);
        }

        /// <summary>파일을 붙여 보낸다(읽기 판정을 거친 것처럼 붙인 그대로).</summary>
        public async Task SendWithFilesAsync(string text, params AiFileAttachment[] files)
        {
            await Flow.FollowUpAsync(new ChatFollowUp(text, []) { Files = [.. files.Select(f => new ChatFile(f, "/example/" + f.Name))] }, CancellationToken.None);
            while (Chat.IsRunning || Flow.IsRunning || Chat.IsBusy)
            {
                await Task.Delay(5);
            }
        }

        /// <summary>이미지를 붙여 보낸다(정규화를 거치지 않고 붙인 그대로).</summary>
        public async Task SendWithImagesAsync(string text, int count = 1)
        {
            var images = Enumerable.Range(1, count)
                .Select(i => new ChatImage(new AiNormalizedImage(new AiImageAttachment("image/png", [1, 2, (byte)i]), [1], 1, 1, false)))
                .ToList();
            await Flow.FollowUpAsync(new ChatFollowUp(text, images), CancellationToken.None);
            while (Chat.IsRunning || Flow.IsRunning || Chat.IsBusy)
            {
                await Task.Delay(5);
            }
        }

        public IEnumerable<string> Texts => Chat.Entries.OfType<ChatAssistantEntry>().Select(e => e.Text);

        public IEnumerable<WikiSqlRunCard> RunCards => Chat.Entries.OfType<ChatCardEntry>().Select(e => e.Card).OfType<WikiSqlRunCard>();
    }

    [Fact]
    public void The_claude_code_settings_used_here_resolve_to_system_claude_code()
    {
        Assert.Equal(AiActiveKind.ClaudeCode, AiActiveProfile.Find(ClaudeCode(SkillWiki), AiCommandTiers.General).Kind);
    }

    [Fact]
    public async Task An_active_wiki_takes_the_message_and_no_wiki_goes_to_the_general_driver()
    {
        var h = new Harness();

        await h.SendAsync("지난달 반품 건수를 공장별로");

        var request = Assert.Single(h.Runner.Requests);
        Assert.Empty(h.Driver.Requests);
        Assert.Equal(SkillWiki.Folder, request.Folder);
        Assert.Equal(WikiMode.Skill, request.Mode);
        Assert.Null(request.ResumeId);
        Assert.Equal(TimeSpan.FromSeconds(90), request.Timeout);
        Assert.Equal(WikiAgentKind.ClaudeCode, request.Agent);
        Assert.Contains(h.Chat.Entries.OfType<ChatModelEntry>(), e => e.Label == "위키 「업무 위키」 · ① /nl2sql 로 찾는 중…");
        Assert.Contains(h.Chat.Entries.OfType<ChatToolEntry>(), e => e.Name == "Read"); // 진행(도구 카드)을 흘려 보인다
        Assert.Null(h.Chat.ResumeId); // 위키 세션은 일반 대화의 이어받기 id 가 되지 않는다

        h.Settings = ClaudeCode(active: null);
        await h.SendAsync("NVL 과 COALESCE 차이");

        Assert.Single(h.Runner.Requests);
        var general = Assert.Single(h.Driver.Requests);
        Assert.Null(general.ResumeId); // 위키 세션을 이어 받지 않는다
    }

    [Fact]
    public async Task A_run_or_save_request_on_a_connection_without_a_wiki_says_once_where_to_turn_the_wiki_on()
    {
        var h = new Harness { ConnectionId = ConnectionB }; // 위키는 접속 A 에만 켜져 있다(사용자 문제 제보 2026-12-21)

        await h.SendAsync("NVL 과 COALESCE 차이");
        Assert.DoesNotContain(h.Texts, t => t.StartsWith("이 요청은 앱 안 AI 가", StringComparison.Ordinal)); // 실행·저장 요청이 아니면 알리지 않는다

        await h.SendAsync("쿼리 실행해서 엑셀파일 만들어줘");
        await h.SendAsync("그럼 쿼리 넣어서 실행해줘");

        Assert.Empty(h.Runner.Requests);
        Assert.Equal(3, h.Driver.Requests.Count); // 글은 그대로 앱 안 AI 에게 간다
        var hint = Assert.Single(h.Texts, t => t.StartsWith("이 요청은 앱 안 AI 가", StringComparison.Ordinal)); // 대화당 한 번(앱 안 AI 가 받되, 업무 SQL 은 위키가 더 잘 안다)
        Assert.Contains("「업무 위키」, 「색인 위키」", hint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("쿼리 실행해서 엑셀파일 만들어줘", true)]
    [InlineData("결과를 csv 로 저장해줘", true)]
    [InlineData("run it and save as xlsx", true)]
    [InlineData("실행 계획 설명해줘", false)]
    [InlineData("NVL 과 COALESCE 차이", false)]
    public void Run_or_save_words_are_recognized(string text, bool expected) => Assert.Equal(expected, AiTuningFlow.AsksToRunOrSave(text));

    [Fact]
    public async Task The_wiki_follows_the_connection_a_with_a_wiki_b_without()
    {
        var h = new Harness();

        await h.SendAsync("접속 A 질문");
        h.ConnectionId = ConnectionB;
        await h.SendAsync("접속 B 질문");

        Assert.Equal("/nl2sql 접속 A 질문", h.Runner.Requests.Single().Prompt.Split('\n')[0]);
        Assert.Contains("접속 B 질문", Assert.Single(h.Driver.Requests).Prompt, StringComparison.Ordinal);
        Assert.Single(h.Consent.Asked);
    }

    [Fact]
    public async Task A_question_back_is_not_resumed_after_the_connection_changes()
    {
        var h = new Harness();
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionB, SkillWiki.Id) }; // 두 접속 모두 같은 위키
        h.Runner.Events = _ => FakeRunner.Answer("어느 기간을 말하나요?", session: "wiki-q");

        await h.SendAsync("반품 건수");
        h.ConnectionId = ConnectionB;
        await h.SendAsync("지난달");
        Assert.Null(h.Runner.Requests[1].ResumeId); // 접속이 바뀌었다: 새로 시작한다

        h.ConnectionId = ConnectionA;
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionB, null) };
        await h.SendAsync("반품 건수");
        h.ConnectionId = ConnectionB; // 위키 없는 접속: 일반 대화로 가고 되묻기는 잊는다
        await h.SendAsync("일반 질문");
        h.ConnectionId = ConnectionA;
        await h.SendAsync("지난달");

        Assert.Single(h.Driver.Requests);
        Assert.Equal(4, h.Runner.Requests.Count);
        Assert.Null(h.Runner.Requests[3].ResumeId);
    }

    [Fact]
    public async Task A_wiki_with_a_non_claude_code_target_falls_back_to_the_general_driver_with_a_note()
    {
        var profileId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var h = new Harness();
        h.Settings = ClaudeCode(SkillWiki) with
        {
            Profiles = [new AiLlmProfile { Id = profileId, Name = "예제 LLM", Preset = AiProfilePreset.Custom, Format = AiApiFormat.OpenAi, BaseUrl = "http://llm.example:8080", Model = "example-model" }],
            ActiveProfileId = profileId,
        };

        await h.SendAsync("질문");

        Assert.Empty(h.Runner.Requests);
        Assert.Single(h.Driver.Requests);
        Assert.Contains(AiTuningFlow.WikiNotClaudeCodeText, h.Texts);
    }

    [Fact]
    public async Task The_skill_prompt_starts_with_the_skill_call_and_carries_db_schema_and_editor_sql()
    {
        var h = new Harness();

        await h.SendAsync("지난달 반품 건수를\n공장별로");

        var prompt = h.Runner.Requests.Single().Prompt;
        Assert.StartsWith("/nl2sql 지난달 반품 건수를 공장별로\n", prompt, StringComparison.Ordinal);
        Assert.Contains("- DB: Tibero · 접속 스키마: APP_USER", prompt, StringComparison.Ordinal);
        Assert.Contains(FakeEditor.DefaultSql, prompt, StringComparison.Ordinal);
        Assert.True(h.Consent.Asked.Count == 1 && h.Consent.Asked[0] == SkillWiki);
    }

    [Fact]
    public async Task A_nested_index_file_is_the_start_of_the_prompt_and_the_turn_header()
    {
        var nested = IndexWiki with { IndexPath = "modules/a/index.md" };
        var h = new Harness();
        h.Settings = h.Settings with { Wiki = new AiWikiSettings { Entries = [SkillWiki, nested] }.WithActive(ConnectionA, nested.Id) };

        await h.SendAsync("공장별 반품");

        var request = h.Runner.Requests.Single();
        Assert.Equal(nested.Folder, request.Folder); // 작업 폴더는 위키 맨 위 그대로
        Assert.Contains("1. modules/a/index.md 를 읽고", request.Prompt, StringComparison.Ordinal);
        Assert.Contains(h.Chat.Entries.OfType<ChatModelEntry>(), e => e.Label == "위키 「색인 위키」 · ② modules/a/index.md 로 찾는 중…");
    }

    [Fact]
    public async Task An_entry_changed_during_consent_is_read_again_and_used()
    {
        var h = new Harness();
        var rechosen = SkillWiki with { Mode = WikiMode.Index, SkillName = null, IndexPath = "modules/a/index.md", ConsentHash = "hash-9" };
        h.Consent.OnAsk = _ => h.Settings = h.Settings with
        {
            Wiki = h.Settings.Wiki with { Entries = [rechosen, IndexWiki] },
        };

        await h.SendAsync("공장별 반품");

        var request = Assert.Single(h.Runner.Requests);
        Assert.Equal(WikiMode.Index, request.Mode);
        Assert.Contains("1. modules/a/index.md 를 읽고", request.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_index_prompt_uses_the_karpathy_instructions()
    {
        var h = new Harness { Settings = ClaudeCode(IndexWiki) };

        await h.SendAsync("공장별 반품");

        var request = h.Runner.Requests.Single();
        Assert.Equal(WikiMode.Index, request.Mode);
        Assert.StartsWith("이 폴더는 Karpathy 식 llm-wiki 다.", request.Prompt, StringComparison.Ordinal);
        Assert.Contains("index.md 를 읽고", request.Prompt, StringComparison.Ordinal);
        Assert.EndsWith("[질문]\n공장별 반품\n", request.Prompt, StringComparison.Ordinal);
        Assert.Contains(h.Chat.Entries.OfType<ChatModelEntry>(), e => e.Label == "위키 「색인 위키」 · ② index.md 로 찾는 중…");
    }

    [Fact]
    public async Task A_masking_connection_without_a_masker_leaves_the_editor_sql_out_and_confirms_the_text()
    {
        var h = new Harness { Mask = true }; // 가림 기능이 없다: 원래 글을 보내지 않는다(닫힌 쪽)

        await h.SendAsync("공장별 반품");

        var prompt = h.Runner.Requests.Single().Prompt;
        Assert.DoesNotContain(FakeEditor.DefaultSql, prompt, StringComparison.Ordinal);
        Assert.Contains("- 지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.Contains("APP_USER", prompt, StringComparison.Ordinal); // 접속 스키마는 넘긴다
        Assert.Single(h.TextConfirmed);
    }

    [Fact]
    public async Task Another_document_leaves_the_editor_sql_out()
    {
        var h = new Harness { SqlDocumentActive = false };

        await h.SendAsync("공장별 반품");

        Assert.Contains("- 지금 편집기 SQL: 없음", h.Runner.Requests.Single().Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_query_answer_opens_a_new_tab_on_the_chat_connection_without_a_preview_and_offers_run()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("근거: 사원.md\n```sql oranda\nSELECT deptno, COUNT(*) FROM EMP GROUP BY deptno;\n```");

        await h.SendAsync("부서별 사원 수");

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Equal("SELECT deptno, COUNT(*) FROM EMP GROUP BY deptno", opened.Sql);
        Assert.Equal(ConnectionA, opened.Connection);
        Assert.Equal("부서별 사원 수", opened.Title);
        Assert.Empty(opened.Binds);
        Assert.Empty(h.Editor.Edits); // 차이 미리보기 없음
        Assert.Empty(h.Tabs.Runs); // 실행을 바라지 않았다
        Assert.Contains(AiTuningFlow.WikiOpenedText, h.Texts);
        Assert.Empty(h.Driver.Requests);

        var card = Assert.Single(h.RunCards); // 한 번에 실행하는 단추
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal([opened.Id], h.Tabs.Runs);
        Assert.Equal(WikiChatText.CardRan, card.Status);

        h.Tabs.Closed.Add(opened.Id);
        await card.RunCommand.ExecuteAsync(null);
        Assert.Equal(WikiChatText.CardTabClosed, card.Status);
    }

    [Fact]
    public async Task Asking_to_run_a_query_runs_it_once_in_the_new_tab()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\nSELECT ename FROM EMP WHERE deptno = 10\n```");

        await h.SendAsync("10번 부서 사원 조회해줘");

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Equal([opened.Id], h.Tabs.Runs);
        Assert.Contains(AiTuningFlow.WikiRanText, h.Texts);
        Assert.Single(h.RunCards); // 바로 실행해도 다시 실행·위키 등록 카드를 남긴다(2c 작업 6)
        Assert.Empty(h.Editor.Edits);
    }

    [Fact]
    public async Task Auto_run_answer_also_gets_card()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\nSELECT ename FROM EMP WHERE deptno = 10\n```");

        await h.SendAsync("10번 부서 사원 조회해줘");

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Equal("10번 부서 사원 조회해줘", h.Tabs.Questions[opened.Id]); // 등록이 쓸 질문을 탭과 함께 넘긴다
        Assert.Equal([opened.Id], h.Tabs.Runs);
        var card = Assert.Single(h.RunCards);
        Assert.True(card.HasRegister);

        await card.RegisterCommand.ExecuteAsync(null);
        Assert.Equal([opened.Id], h.Tabs.Registered);

        h.Tabs.Close(opened.Id);
        Assert.False(card.RegisterCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_stopped_run_says_so_and_leaves_the_run_card()
    {
        var h = new Harness();
        h.Tabs.RunResult = false; // 바인드 값이 모자라거나 취소했다

        await h.SendAsync("DEPT 조회해줘");

        Assert.Single(h.Tabs.Runs);
        Assert.Contains(AiTuningFlow.WikiRunStoppedText, h.Texts);
        Assert.DoesNotContain(AiTuningFlow.WikiRanText, h.Texts);
        Assert.Single(h.RunCards);
    }

    [Fact]
    public async Task Asking_to_run_without_a_connection_only_opens_a_tab_without_a_connection()
    {
        var h = new Harness { ConnectionId = null };
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(null, SkillWiki.Id) };

        await h.SendAsync("DEPT 조회해줘");

        Assert.Null(Assert.Single(h.Tabs.Opened).Connection);
        Assert.Empty(h.Tabs.Runs);
        Assert.Contains(AiTuningFlow.WikiNoConnectionText, h.Texts);
        Assert.Single(h.RunCards);
    }

    [Fact]
    public async Task A_write_answer_opens_a_tab_without_asking_and_is_never_run()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\nDELETE FROM EMP WHERE empno = :EMPNO\n```\n```binds oranda\n{\"EMPNO\":\"7369\"}\n```");

        await h.SendAsync("7369 사원 지우는 거 실행해줘");

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Equal("DELETE FROM EMP WHERE empno = :EMPNO", opened.Sql);
        Assert.Equal("7369", opened.Binds["EMPNO"]);
        Assert.Empty(h.Tabs.Runs);
        Assert.Empty(h.RunCards);
        Assert.Contains(AiTuningFlow.WikiWriteOpenedText, h.Texts);
    }

    [Fact]
    public async Task Multiple_statements_open_a_tab_and_are_never_run()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\nSELECT 1 FROM dual;\nSELECT 2 FROM dual;\n```");

        await h.SendAsync("둘 다 조회해줘");

        Assert.Contains("SELECT 2 FROM dual", Assert.Single(h.Tabs.Opened).Sql, StringComparison.Ordinal);
        Assert.Empty(h.Tabs.Runs);
        Assert.Empty(h.RunCards);
        Assert.Contains(AiTuningFlow.WikiMultipleOpenedText, h.Texts);
    }

    [Fact]
    public async Task No_sql_is_shown_without_opening_a_tab()
    {
        var h = new Harness();
        const string answer = "위키에서 관련 테이블을 찾지 못했습니다.";
        h.Runner.Events = _ => FakeRunner.Answer(answer);

        await h.SendAsync("DEPT 조회해줘");

        Assert.Empty(h.Tabs.Opened);
        Assert.Contains(AiTuningFlow.WikiNoSqlText, h.Texts);
        Assert.Contains(h.Texts, t => t.Contains(answer, StringComparison.Ordinal)); // 답은 보인다
    }

    /// <summary>Read 도구 부름. 경로는 JSON 글로 바르게 감싼다(Windows 경로의 \\ 가 그대로 들어가면 JSON 이 깨진다).</summary>
    private static AiToolCall ReadCall(string id, string path) =>
        new(id, "Read", System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["file_path"] = path }));

    /// <summary>사용자 결정 2026-12-18: 위키가 출처 주석을 적지 않으면 이 차례에 읽은 위키 파일로 Oranda 가 채운다(위키 폴더 기준 상대 경로만).</summary>
    [Fact]
    public async Task Missing_sources_are_filled_from_the_wiki_files_that_were_read()
    {
        var h = new Harness();
        var wiki = WithAreas(h.Settings.Wiki);
        h.Settings = h.Settings with { Wiki = wiki };
        const string answer = "```sql oranda\nSELECT DEPTNO, COUNT(*) FROM EMP GROUP BY DEPTNO\n```";
        h.Runner.Events = _ =>
        [
            new AiStarted("wiki-sess"),
            ReadCall("c1", SkillWiki.Folder + "/tables/EMP.md"),
            new AiToolResult("c1", "Read", 10, AiToolJudgement.Allowed),
            ReadCall("c2", OrderArea.SqlFolder + "/queries/m26/부서별.md"), // Windows 에서는 폴더에 \\ 가 섞인다: JSON 으로 바르게 감싼다
            ReadCall("c3", "/Users/someone/private/notes.md"),
            ReadCall("c4", SkillWiki.Folder + "/queries/broken.md"),
            new AiToolResult("c4", "Read", 0, AiToolJudgement.Failed),
            new AiTextDelta(answer),
            new AiFinal(answer, null, "wiki-sess"),
        ];

        await h.SendAsync("부서별 사원 수");

        var sql = Assert.Single(h.Tabs.Opened).Sql;
        Assert.StartsWith(
            "/* 출처 (위키가 읽은 파일 · Oranda 가 채움)\n - 원본 쿼리: 주문:queries/m26/부서별.md\n - 테이블 설명: tables/EMP.md\n*/\nSELECT DEPTNO",
            sql,
            StringComparison.Ordinal);
        Assert.DoesNotContain("/Users/", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("broken", sql, StringComparison.Ordinal); // 읽지 못한 파일은 근거가 아니다
    }

    /// <summary>위키가 출처 주석을 적었으면 그대로 둔다. 읽은 위키 파일이 없으면 붙이지 않는다.</summary>
    [Fact]
    public async Task Sources_written_by_the_wiki_are_kept_and_nothing_is_added_without_wiki_files()
    {
        var h = new Harness();
        const string own = "```sql oranda\n/* 출처\n - 원본 쿼리: queries/a.md\n*/\nSELECT 1 FROM dual\n```";
        h.Runner.Events = _ =>
        [
            new AiToolCall("c1", "Read", "{\"file_path\":\"" + SkillWiki.Folder + "/tables/EMP.md\"}"),
            new AiFinal(own, null, "wiki-sess"),
        ];
        await h.SendAsync("하나 조회");
        Assert.Equal("/* 출처\n - 원본 쿼리: queries/a.md\n*/\nSELECT 1 FROM dual", Assert.Single(h.Tabs.Opened).Sql);

        var plain = new Harness();
        await plain.SendAsync("하나 조회"); // 기본 가짜 답: Read 인자가 JSON 이 아니다(위키 파일을 모른다)
        Assert.Equal("SELECT 1 FROM dual", Assert.Single(plain.Tabs.Opened).Sql);
    }

    [Fact]
    public async Task No_editor_keeps_the_sql_in_the_answer_and_says_so()
    {
        var h = new Harness();
        h.Tabs.Available = false;

        await h.SendAsync("DEPT 조회해줘");

        Assert.Empty(h.Tabs.Runs);
        Assert.Contains(AiTuningFlow.WikiNoTabText, h.Texts);
        Assert.Contains(h.Texts, t => t.Contains("SELECT 1 FROM dual", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Bind_values_from_the_answer_go_to_the_tab_and_the_chat_lists_them()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer(
            "```sql oranda\nSELECT ename FROM EMP WHERE hiredate BETWEEN TO_DATE(:FR_DD, 'YYYYMMDD') AND TO_DATE(:TO_DD, 'YYYYMMDD') AND deptno = :DEPTNO\n```\n"
            + "```binds oranda\n{\":FR_DD\":\"20261201\",\"to_dd\":\"20261210\",\"OTHER\":\"1\"}\n```");

        await h.SendAsync("이번 달 1일부터 10일까지 입사한 사원 조회해줘");

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Contains(":FR_DD", opened.Sql, StringComparison.Ordinal); // SQL 의 바인드 변수는 그대로
        Assert.Equal(2, opened.Binds.Count);
        Assert.Equal("20261201", opened.Binds["FR_DD"]);
        Assert.Equal("20261210", opened.Binds["TO_DD"]);
        Assert.Single(h.Tabs.Runs); // 값이 모자라도 실행 길로 보낸다: 실행은 DEPTNO 에서 멈추고 「바인드 변수」 창이 값을 받는다
        Assert.Contains("바인드: FR_DD=20261201, TO_DD=20261210", h.Texts);
        Assert.Contains(h.Texts, t => t.StartsWith("값이 없는 바인드: DEPTNO", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_run_intent_before_a_question_back_still_runs_after_the_reply()
    {
        var h = new Harness();
        h.Runner.Events = request => request.ResumeId is null
            ? FakeRunner.Answer("어느 부서를 말하나요?", session: "wiki-q1")
            : FakeRunner.Answer("```sql oranda\nSELECT ename FROM EMP WHERE deptno = 10\n```", session: "wiki-q2");

        await h.SendAsync("사원 조회해줘");
        await h.SendAsync("10번");

        Assert.Equal("wiki-q1", h.Runner.Requests[1].ResumeId);
        Assert.Single(h.Tabs.Runs);
        Assert.Equal("사원 조회해줘", Assert.Single(h.Tabs.Opened).Title);
    }

    [Theory]
    [InlineData("부서별 사원 수", "부서별 사원 수")]
    [InlineData("  \n 첫 줄   제목\n둘째 줄", "첫 줄 제목")]
    [InlineData("", "SQL")]
    [InlineData("아주 긴 질문 글은 탭 제목으로 쓸 때 앞부분만 남기고 줄인다", "아주 긴 질문 글은 탭 제목으로 쓸 때 앞부…")]
    public void The_tab_title_is_the_short_question(string question, string title)
    {
        Assert.Equal(title, AiTuningFlow.WikiTabTitle(question));
    }

    [Fact]
    public async Task A_question_back_resumes_the_wiki_session_and_the_next_send_resumes_too()
    {
        var h = new Harness();
        h.Runner.Events = request => request.ResumeId is null && h.Runner.Requests.Count == 1
            ? FakeRunner.Answer("어느 기간을 말하나요?", session: "wiki-q1")
            : FakeRunner.Answer("```sql oranda\nSELECT 1 FROM dual\n```", session: "wiki-q2");

        await h.SendAsync("반품 건수");
        Assert.Contains(AiTuningFlow.WikiQuestionText, h.Texts);
        Assert.Null(h.Chat.ResumeId);

        await h.SendAsync("지난달");
        await h.SendAsync("다른 질문");

        Assert.Equal(3, h.Runner.Requests.Count);
        Assert.Equal("wiki-q1", h.Runner.Requests[1].ResumeId);
        Assert.StartsWith("지난달\n\n[Oranda 에서 온 정보]\n", h.Runner.Requests[1].Prompt, StringComparison.Ordinal); // 답 글 그대로 + 지금 편집기 SQL(설계 결정 13)
        Assert.DoesNotContain("/nl2sql", h.Runner.Requests[1].Prompt, StringComparison.Ordinal);
        Assert.Equal("wiki-q2", h.Runner.Requests[2].ResumeId); // SQL 을 받은 뒤에도 같은 대화면 잇는다(설계 결정 13)
        Assert.StartsWith("다른 질문\n\n", h.Runner.Requests[2].Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_question_back_is_not_resumed_after_the_wiki_or_the_conversation_changes()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("어느 기간을 말하나요?", session: "wiki-q");

        await h.SendAsync("반품 건수");
        h.Settings = ClaudeCode(IndexWiki);
        await h.SendAsync("지난달");
        Assert.Null(h.Runner.Requests[1].ResumeId);

        h.Chat.StartNewConversation();
        await h.SendAsync("지난달");
        Assert.Null(h.Runner.Requests[2].ResumeId);
    }

    [Fact]
    public async Task A_refused_consent_sends_nothing_and_gives_the_text_back()
    {
        var h = new Harness();
        h.Consent.Answer = false;

        await h.SendAsync("공장별 반품");

        Assert.Empty(h.Runner.Requests);
        Assert.Empty(h.Driver.Requests);
        Assert.Equal("공장별 반품", h.Chat.Draft);
        Assert.Contains(AiTuningFlow.WikiConsentRefusedText, h.Texts);
        Assert.Empty(h.Chat.Entries.OfType<ChatUserEntry>());
    }

    [Fact]
    public async Task A_runner_error_is_shown_and_nothing_is_inserted()
    {
        var h = new Harness();
        h.Runner.Events = _ => [new AiStarted("wiki-e"), new AiError("위키 실행 시간이 지났습니다.", "wiki_timeout")];

        await h.SendAsync("공장별 반품");

        Assert.Empty(h.Tabs.Opened);
        Assert.Contains(h.Texts, t => t.StartsWith("오류:", StringComparison.Ordinal));
        Assert.Null(h.Chat.ResumeId);
    }

    [Fact]
    public void Every_new_wiki_text_has_an_english_entry()
    {
        string[] texts =
        [
            AiTuningFlow.WikiNotClaudeCodeText, AiTuningFlow.WikiUnavailableText, AiTuningFlow.WikiImageOnlyQuestion, AiTuningFlow.WikiSkillMissingText,
            AiTuningFlow.WikiConsentRefusedText, AiTuningFlow.WikiOpenedText, AiTuningFlow.WikiRanText, AiTuningFlow.WikiRunStoppedText,
            AiTuningFlow.WikiNoConnectionText, AiTuningFlow.WikiWriteOpenedText, AiTuningFlow.WikiMultipleOpenedText, AiTuningFlow.WikiNoSqlText,
            AiTuningFlow.WikiNoTabText, AiTuningFlow.WikiQuestionText, AiTuningFlow.WikiDdlOpenedText, AiTuningFlow.WikiNotConnectedText, AiTuningFlow.WikiMaskFailedText, AiTuningFlow.WikiAccessOffText,
            AiTuningFlow.WikiBindsCarriedText, AiTuningFlow.RunHintNoWikiText, AiTuningFlow.RunHintCommandText,
            .. ChatModelText.All,
            .. WikiChatText.All,
            .. WikiDiagnosisText.All,
            Oranda.App.Features.Ai.Wiki.WikiText.TimeoutStopped, Oranda.App.Features.Ai.Wiki.WikiText.TimeoutRaised,
            Oranda.App.Features.Ai.Wiki.WikiText.RetryNoWiki, Oranda.App.Features.Ai.Wiki.WikiText.RetryBusy,
            "시간 늘려 다시 보내기", "위키 시간 제한(분)", // AXAML
            "새 탭에서 이 SQL 을 실행합니다(문장 실행과 같습니다)", // 「실행」 카드 단추 툴팁(AXAML)
            "위키에 등록", "이 탭의 SQL 을 위키에 한 질문과 함께 등록합니다", // 「위키에 등록」 카드 단추·툴팁(AXAML)
        ];
        foreach (var text in texts)
        {
            Assert.True(LiteralTranslator.Table.ContainsKey(text), "literals-en 없음: " + text);
        }
    }

    // ---- 설계 결정 13: 대화 안에서 위키 세션 이어 가기 · 직전 위키 탭 SQL 을 프롬프트에 · 바인드만 바꾸는 이어 묻기 ----

    private const string EmpSql = "SELECT ename FROM EMP WHERE hiredate BETWEEN TO_DATE(:FR_DD, 'YYYYMMDD') AND TO_DATE(:TO_DD, 'YYYYMMDD')";

    private static IReadOnlyList<AiEvent> EmpAnswer(string session = "wiki-1") => FakeRunner.Answer(
        "```sql oranda\n" + EmpSql + "\n```\n```binds oranda\n{\"FR_DD\":\"20261201\",\"TO_DD\":\"20261210\"}\n```", session);

    private static IReadOnlyList<AiEvent> BindsOnlyAnswer(string session = "wiki-1") => FakeRunner.Answer(
        "값만 바꿨습니다.\n```binds oranda\n{\"FR_DD\":\"20260101\",\"TO_DD\":\"20260131\"}\n```", session);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_second_send_in_the_same_conversation_resumes_the_session_without_the_skill_call(bool index)
    {
        var h = new Harness { Settings = ClaudeCode(index ? IndexWiki : SkillWiki) };
        h.Runner.Events = request => request.ResumeId is null ? EmpAnswer("wiki-1") : BindsOnlyAnswer("wiki-2");

        await h.SendAsync("이번 달 입사자");
        await h.SendAsync("올해 1월을 바인드 변수에 넣어줘");

        var second = h.Runner.Requests[1];
        Assert.Equal("wiki-1", second.ResumeId);
        Assert.StartsWith("올해 1월을 바인드 변수에 넣어줘\n\n[Oranda 에서 온 정보]\n", second.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("/nl2sql", second.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Karpathy", second.Prompt, StringComparison.Ordinal);
        Assert.Contains(WikiPrompt.FollowUpInstruction, second.Prompt, StringComparison.Ordinal);

        await h.SendAsync("다음 달도");
        Assert.Equal("wiki-2", h.Runner.Requests[2].ResumeId); // 답마다 남긴 세션을 잇는다
    }

    [Fact]
    public async Task The_session_is_dropped_on_error_new_conversation_wiki_off_mode_change_and_connection_change()
    {
        var h = new Harness();
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionB, SkillWiki.Id) }; // 두 접속 모두 같은 위키
        var fail = false;
        h.Runner.Events = _ => fail ? [new AiStarted("wiki-e"), new AiError("위키 실행 시간이 지났습니다.", "wiki_timeout")] : EmpAnswer("wiki-ok");

        await h.SendAsync("이번 달 입사자"); // 0: 새 세션
        fail = true;
        await h.SendAsync("다음 달"); // 1: 잇지만 오류
        fail = false;
        await h.SendAsync("다음 달"); // 2: 오류 뒤라 새 세션
        Assert.Equal("wiki-ok", h.Runner.Requests[1].ResumeId);
        Assert.Null(h.Runner.Requests[2].ResumeId);

        h.Chat.StartNewConversation();
        await h.SendAsync("이번 달 입사자"); // 3: 새 대화
        Assert.Null(h.Runner.Requests[3].ResumeId);

        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionA, null) };
        await h.SendAsync("일반 질문"); // 위키를 껐다: 일반 대화
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionA, SkillWiki.Id) };
        await h.SendAsync("이번 달 입사자"); // 4: 다시 켰다
        Assert.Single(h.Driver.Requests);
        Assert.Null(h.Runner.Requests[4].ResumeId);

        var otherSkill = SkillWiki with { SkillName = "wiki-sql" };
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki with { Entries = [otherSkill, IndexWiki] } };
        await h.SendAsync("다음 달"); // 5: 스킬이 바뀌었다
        Assert.Null(h.Runner.Requests[5].ResumeId);
        Assert.StartsWith("/wiki-sql 다음 달", h.Runner.Requests[5].Prompt, StringComparison.Ordinal);

        h.ConnectionId = ConnectionB;
        await h.SendAsync("다음 달"); // 6: 접속이 바뀌었다
        Assert.Null(h.Runner.Requests[6].ResumeId);
        Assert.Equal(7, h.Runner.Requests.Count);
    }

    [Fact]
    public async Task The_prompt_carries_the_last_wiki_tab_text_and_bind_values_once_when_it_is_the_active_tab()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer();

        await h.SendAsync("이번 달 입사자");
        var tabId = Assert.Single(h.Tabs.Opened).Id;
        var edited = EmpSql + " AND deptno = 10"; // 사용자가 탭 글을 고쳤다
        h.Tabs.State[tabId] = h.Tabs.State[tabId] with { Text = edited };
        h.Runner.Events = _ => BindsOnlyAnswer();
        await h.SendAsync("올해 1월을 바인드 변수에 넣어줘");

        var prompt = h.Runner.Requests[1].Prompt;
        Assert.Contains("- 직전 위키 SQL(새 탭 「이번 달 입사자」 · 지금 편집기 탭):\n```sql\n" + edited + "\n```\n", prompt, StringComparison.Ordinal);
        Assert.Contains("- 그 탭의 바인드 값: FR_DD=20261201, TO_DD=20261210\n", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("- 지금 편집기 SQL", prompt, StringComparison.Ordinal); // 같은 탭을 두 번 싣지 않는다
    }

    [Fact]
    public async Task Another_active_tab_is_sent_as_the_editor_sql_and_the_last_wiki_tab_too()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer();

        await h.SendAsync("이번 달 입사자");
        h.Editor.TabId = Guid.NewGuid(); // 사용자가 자기 탭으로 돌아갔다
        h.Editor.Title = "SQL 2";
        h.Editor.Text = "SELECT * FROM DEPT";
        h.Editor.ConnectionProfileId = ConnectionA;
        await h.SendAsync("부서 이름도 붙여줘");

        var prompt = h.Runner.Requests[1].Prompt;
        Assert.Contains("- 지금 편집기 SQL:\n```sql\nSELECT * FROM DEPT\n```\n", prompt, StringComparison.Ordinal);
        Assert.Contains("- 직전 위키 SQL(새 탭 「이번 달 입사자」):\n", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_masking_connection_without_a_masker_sends_neither_the_last_wiki_tab_nor_its_binds()
    {
        var h = new Harness { Mask = true }; // 가림 기능이 없다
        h.Runner.Events = _ => EmpAnswer();

        await h.SendAsync("이번 달 입사자");
        await h.SendAsync("다음 달로 바꿔줘");

        var prompt = h.Runner.Requests[1].Prompt;
        Assert.Equal("wiki-1", h.Runner.Requests[1].ResumeId);
        Assert.DoesNotContain("TO_DATE(:FR_DD", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("20261201", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("- 직전 위키 SQL(", prompt, StringComparison.Ordinal);
        Assert.Contains("- 지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_statement_at_the_caret_the_whole_document_is_sent_and_labelled()
    {
        var h = new Harness();
        h.Editor.NoStatement = true;
        h.Editor.Text = "/* 메모 */\nSELECT * FROM DEPT";

        await h.SendAsync("이 쿼리에 설명을 붙여줘");

        Assert.Contains("- 지금 편집기 SQL(문서 전체):\n```sql\n/* 메모 */\nSELECT * FROM DEPT\n```", h.Runner.Requests[0].Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_follow_up_after_the_wiki_opened_a_tab_sees_that_tab_even_without_a_statement_at_the_caret()
    {
        // 사용자 제보 2026-12-11: 위키가 연 탭을 앞에 두고 「지금 열려있는 쿼리에 …」 를 보냈는데 「지금 편집기 SQL: 없음」 이었다.
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer();
        await h.SendAsync("이번 달 입사자");
        h.Editor.NoStatement = true;

        await h.SendAsync("지금 열려있는 쿼리에 비즈니스 설명을 붙여줘");

        var prompt = h.Runner.Requests[1].Prompt;
        Assert.DoesNotContain("지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.Contains(EmpSql, prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_binds_only_answer_changes_the_last_tab_without_a_new_tab_and_offers_run()
    {
        var h = new Harness();
        h.Runner.Events = request => request.ResumeId is null ? EmpAnswer() : BindsOnlyAnswer();

        await h.SendAsync("이번 달 입사자"); // 실행을 바라지 않았다
        await h.SendAsync("올해 1월을 바인드 변수에 넣어줘");

        var opened = Assert.Single(h.Tabs.Opened); // 새 탭을 열지 않았다
        var set = Assert.Single(h.Tabs.BindSets);
        Assert.Equal(opened.Id, set.Id);
        Assert.Equal("20260101", h.Tabs.State[opened.Id].Binds["FR_DD"]);
        Assert.Contains("직전 탭 「이번 달 입사자」 의 바인드를 바꿨습니다: FR_DD=20260101, TO_DD=20260131", h.Texts);
        Assert.Empty(h.Tabs.Runs);
        Assert.Equal(2, h.RunCards.Count()); // 처음 연 탭 카드 + 값을 바꾼 탭 카드
    }

    [Fact]
    public async Task A_binds_only_answer_runs_the_last_tab_when_asked()
    {
        var h = new Harness();
        h.Runner.Events = request => request.ResumeId is null ? EmpAnswer() : BindsOnlyAnswer();

        await h.SendAsync("이번 달 입사자");
        await h.SendAsync("올해 1월로 바꿔서 조회해줘");

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Equal([opened.Id], h.Tabs.Runs);
        Assert.Contains(WikiChatText.F(WikiChatText.LastTabRan, "이번 달 입사자"), h.Texts);
    }

    [Fact]
    public async Task A_binds_only_answer_for_a_closed_tab_says_so()
    {
        var h = new Harness();
        h.Runner.Events = request => request.ResumeId is null ? EmpAnswer() : BindsOnlyAnswer();

        await h.SendAsync("이번 달 입사자");
        h.Tabs.Closed.Add(h.Tabs.Opened[0].Id);
        await h.SendAsync("올해 1월로 바꿔서 조회해줘");

        Assert.Single(h.Tabs.Opened);
        Assert.Empty(h.Tabs.Runs);
        Assert.Contains("직전 탭 「이번 달 입사자」 이 닫혀 바인드 값을 넣지 못했습니다: FR_DD=20260101, TO_DD=20260131", h.Texts);
    }

    [Fact]
    public async Task A_binds_only_answer_without_a_wiki_tab_says_so()
    {
        var h = new Harness();
        h.Runner.Events = _ => BindsOnlyAnswer();

        await h.SendAsync("FR_DD 를 올해 1월 1일로");

        Assert.Empty(h.Tabs.Opened);
        Assert.Contains(WikiChatText.F(WikiChatText.NoLastTab, "FR_DD=20260101, TO_DD=20260131"), h.Texts);
    }

    [Fact]
    public async Task The_same_sql_with_new_binds_changes_the_last_tab_and_a_changed_sql_opens_a_new_tab()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer();
        await h.SendAsync("이번 달 입사자");

        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\n" + EmpSql + ";\n```\n```binds oranda\n{\"FR_DD\":\"20260101\"}\n```", "wiki-1");
        await h.SendAsync("1월부터");
        Assert.Single(h.Tabs.Opened);
        Assert.Contains("직전 탭 「이번 달 입사자」 의 바인드를 바꿨습니다: FR_DD=20260101", h.Texts);

        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\n" + EmpSql + " AND deptno = :DEPTNO\n```", "wiki-1");
        await h.SendAsync("부서 조건 추가");
        Assert.Equal(2, h.Tabs.Opened.Count); // SQL 이 바뀌었다: 새 탭(위키 탭을 덮어쓰지 않는다)
        Assert.Contains(WikiChatText.F(WikiChatText.BasedOn, "이번 달 입사자"), h.Texts);

        h.Runner.Events = _ => BindsOnlyAnswer();
        await h.SendAsync("올해 1월");
        Assert.Equal(h.Tabs.Opened[1].Id, h.Tabs.BindSets[^1].Id); // 직전 위키 탭 = 마지막으로 연 탭
    }

    [Fact]
    public async Task The_same_statement_under_a_different_sources_comment_is_still_the_same_sql()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\n/* 출처\n - 해석: 입사 = 입사일\n*/\n" + EmpSql + "\n```");
        await h.SendAsync("이번 달 입사자");

        h.Runner.Events = _ => FakeRunner.Answer(
            "```sql oranda\n/* 출처\n - 해석: 입사 = 입사일자(다시 씀)\n*/\n" + EmpSql + ";\n```\n```binds oranda\n{\"FR_DD\":\"20260101\",\"TO_DD\":\"20260131\"}\n```", "wiki-1");
        await h.SendAsync("올해 1월을 바인드 변수에 넣어줘");

        Assert.Single(h.Tabs.Opened); // 출처 주석만 다르다: 새 탭을 열지 않는다
        Assert.Contains("직전 탭 「이번 달 입사자」 의 바인드를 바꿨습니다: FR_DD=20260101, TO_DD=20260131", h.Texts);
    }

    /// <summary>추적 기록을 모으는 듣는 곳(시험 동안만 붙인다).</summary>
    private sealed class CollectingListener : System.Diagnostics.TraceListener
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public override void Write(string? message) => Add(message);

        public override void WriteLine(string? message) => Add(message);

        private void Add(string? message)
        {
            lock (_lines)
            {
                _lines.Add(message ?? string.Empty);
            }
        }
    }

    [Fact]
    public async Task The_gate_that_dropped_the_editor_sql_is_traced_without_the_sql_text()
    {
        var listener = new CollectingListener();
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            var h = new Harness { Mask = true }; // 가리는 대화인데 가림 기능이 없다
            await h.SendAsync("공장별 반품");

            var h2 = new Harness { SqlDocumentActive = false };
            await h2.SendAsync("공장별 반품");
        }
        finally
        {
            System.Diagnostics.Trace.Listeners.Remove(listener);
        }

        var wiki = listener.Lines.Where(l => l.Contains("[wiki] editor SQL:", StringComparison.Ordinal)).ToList();
        Assert.Contains(wiki, l => l.Contains("[wiki] editor SQL: masker-missing", StringComparison.Ordinal));
        Assert.Contains(wiki, l => l.Contains("[wiki] editor SQL: other-document", StringComparison.Ordinal));
        Assert.DoesNotContain(wiki, l => l.Contains("SELECT", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_changed_user_sql_opens_a_new_tab_and_names_the_tab_it_was_based_on()
    {
        var h = new Harness();
        h.Editor.Title = "SQL 2";
        h.Editor.Text = "SELECT * FROM DEPT";
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\n/* 부서 */\nSELECT * FROM DEPT\n```");

        await h.SendAsync("이 쿼리에 주석을 붙여줘");

        Assert.Single(h.Tabs.Opened);
        Assert.Contains(WikiChatText.F(WikiChatText.BasedOn, "SQL 2"), h.Texts);
        Assert.Empty(h.Editor.Edits); // 사용자 탭은 그대로
    }

    // ---- 위키가 쓰는 DML·DDL·PL/SQL: 새 탭에 열기만 한다(사용자 결정 2026-12-11) ----

    [Theory]
    [InlineData("UPDATE EMP SET sal = sal * 1.1 WHERE deptno = 10", "실행해줘")]
    [InlineData("DELETE FROM EMP WHERE empno = 7369", "조회해줘")]
    [InlineData("INSERT INTO DEPT (deptno, dname) VALUES (50, 'EXAMPLE')", "실행해줘")]
    [InlineData("MERGE INTO EMP e USING DEPT d ON (e.deptno = d.deptno) WHEN MATCHED THEN UPDATE SET e.sal = e.sal", "돌려줘")]
    public async Task A_dml_answer_is_opened_and_never_run_even_when_asked(string sql, string ask)
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\n" + sql + ";\n```");

        await h.SendAsync("사원 급여 " + ask);

        Assert.Equal(sql, Assert.Single(h.Tabs.Opened).Sql);
        Assert.Empty(h.Tabs.Runs);
        Assert.Empty(h.RunCards);
        Assert.Contains(AiTuningFlow.WikiWriteOpenedText, h.Texts);
    }

    [Fact]
    public async Task A_package_body_with_a_closing_slash_is_one_ddl_tab_that_keeps_the_slash()
    {
        const string body = "CREATE OR REPLACE PACKAGE BODY EMP_PKG AS\n  PROCEDURE RAISE_SAL(p_deptno NUMBER) IS\n  BEGIN\n    UPDATE EMP SET sal = sal * 1.1 WHERE deptno = p_deptno;\n  END;\nEND EMP_PKG;\n/";
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\n" + body + "\n```");

        await h.SendAsync("급여 패키지 만들어서 실행해줘");

        Assert.Equal(body, Assert.Single(h.Tabs.Opened).Sql);
        Assert.Empty(h.Tabs.Runs);
        Assert.Empty(h.RunCards);
        Assert.Contains(AiTuningFlow.WikiDdlOpenedText, h.Texts);
    }

    [Fact]
    public async Task A_procedure_with_inner_semicolons_is_one_ddl_tab()
    {
        const string proc = "CREATE OR REPLACE PROCEDURE RAISE_DEPT(p_deptno IN NUMBER) AS\n  v_cnt NUMBER;\nBEGIN\n  SELECT COUNT(*) INTO v_cnt FROM EMP WHERE deptno = p_deptno;\n  UPDATE EMP SET sal = sal + 100 WHERE deptno = p_deptno;\nEND;";
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\n" + proc + "\n/\n```");

        await h.SendAsync("부서 급여 올리는 프로시저 실행해줘");

        Assert.Equal(proc + "\n/", Assert.Single(h.Tabs.Opened).Sql);
        Assert.Empty(h.Tabs.Runs);
        Assert.Contains(AiTuningFlow.WikiDdlOpenedText, h.Texts);
    }

    [Fact]
    public async Task Ddl_with_comments_and_an_index_opens_the_whole_block_in_one_tab_and_is_not_run()
    {
        const string block = "/* 출처\n - 테이블 설명: tables/EMP_HIST.md\n*/\nCREATE TABLE EMP_HIST (empno NUMBER(4), chg_dt DATE);\n"
            + "COMMENT ON TABLE EMP_HIST IS '사원 이력';\nCOMMENT ON COLUMN EMP_HIST.empno IS '사번';\nCREATE INDEX EMP_HIST_IX1 ON EMP_HIST (empno, chg_dt);";
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\n" + block + "\n```");

        await h.SendAsync("사원 이력 테이블 만들어서 실행해줘");

        Assert.Equal(block, Assert.Single(h.Tabs.Opened).Sql);
        Assert.Empty(h.Tabs.Runs);
        Assert.Empty(h.RunCards);
        Assert.Contains(AiTuningFlow.WikiMultipleOpenedText, h.Texts);
    }

    // ---- 사용자 문제 제보 2026-12-11: 가리는 대화는 값을 가린 편집기 SQL 을 보내고 답에서 되돌린다 · 접속하지 않은 접속에 묶인 탭 ----

    private const string MaskedSql = "SELECT * FROM EMP WHERE ename = 'EMP' AND deptno = 10";

    // 서식 인자(TO_DATE 의 둘째 인자 등)·주석은 가림 설정에 따라 가리지 않을 수 있다: 가림을 보는 시험은 보통 값(숫자)만 쓴다.
    private const string DeptSql = "SELECT ename FROM EMP WHERE deptno = 10 AND hiredate BETWEEN :FR_DD AND :TO_DD";

    private static IReadOnlyList<AiEvent> DeptAnswer(string sql = DeptSql, string from = "20261201", string to = "20261210", string session = "wiki-1") => FakeRunner.Answer(
        "```sql oranda\n" + sql + "\n```\n```binds oranda\n{\"FR_DD\":\"" + from + "\",\"TO_DD\":\"" + to + "\"}\n```", session);

    private static Harness MaskingHarness()
    {
        var h = new Harness(new SqlLiteralMasker()) { Mask = true };
        h.Editor.Text = MaskedSql;
        return h;
    }

    [Fact]
    public async Task A_masking_connection_sends_the_editor_sql_masked_and_the_new_tab_gets_the_real_values()
    {
        var h = MaskingHarness();
        h.Runner.Events = _ => FakeRunner.Answer("설명을 붙였습니다.\n```sql oranda\n/* 사원 조회 */\nSELECT * FROM EMP WHERE ename = :v1 AND deptno = :v2\n```");

        await h.SendAsync("쿼리에 비즈니스 설명을 붙여줘");

        var prompt = h.Runner.Requests.Single().Prompt;
        Assert.Contains("- 지금 편집기 SQL(값은 가림: 따옴표 값·숫자는 자리표시로 바뀜):\n```sql\nSELECT * FROM EMP WHERE ename = :v1 AND deptno = :v2\n```", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("'EMP'", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("= 10", prompt, StringComparison.Ordinal);
        Assert.Contains("답의 SQL 에도 자리표시를 바꾸지 말고 그대로 쓰고", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("- 지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.Single(h.TextConfirmed); // 입력 글 확인은 그대로 대화당 한 번

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Equal("/* 사원 조회 */\nSELECT * FROM EMP WHERE ename = 'EMP' AND deptno = 10", opened.Sql);
        Assert.DoesNotContain(h.Texts, t => t.StartsWith("값이 없는 바인드", StringComparison.Ordinal)); // 자리표시를 바인드로 보지 않았다
        Assert.Contains(WikiChatText.F(WikiChatText.BasedOn, "SQL 1"), h.Texts);
    }

    [Fact]
    public async Task A_masked_wiki_answer_is_shown_restored_with_the_wiki_vault_only()
    {
        var h = MaskingHarness();
        h.Runner.Events = _ => FakeRunner.Answer("설명을 붙였습니다(:v1, `:v7`).\n```sql oranda\n/* 사원 조회 */\nSELECT * FROM EMP WHERE ename = :v1 AND deptno = :v2\n```");

        await h.SendAsync("쿼리에 비즈니스 설명을 붙여줘");

        // 화면·복사는 이 위키 세션의 사전이 발급한 자리표시만 되돌린 글, 받은 글(문제 보고서 등)은 가린 그대로.
        var answer = h.Chat.Entries.OfType<ChatAssistantEntry>().Single(e => e.Text.Contains("```sql", StringComparison.Ordinal));
        Assert.Contains("ename = :v1 AND deptno = :v2", answer.Text, StringComparison.Ordinal);
        Assert.Contains("ename = 'EMP' AND deptno = 10", answer.DisplayText, StringComparison.Ordinal);
        Assert.Contains("설명을 붙였습니다('EMP', `:v7`)", answer.DisplayText, StringComparison.Ordinal);
        Assert.Null(h.Chat.DisplayVault); // 차례가 끝나면 다음 안내 글에 붙지 않는다
    }

    [Fact]
    public async Task A_follow_up_reuses_the_vault_of_the_wiki_session()
    {
        var h = MaskingHarness();
        h.Runner.Events = request => request.ResumeId is null
            ? FakeRunner.Answer("```sql oranda\nSELECT * FROM EMP WHERE ename = :v1 AND deptno = :v2\n```\n```binds oranda\n{}\n```", "wiki-1")
            : FakeRunner.Answer("```sql oranda\nSELECT * FROM EMP WHERE ename = :v1 AND deptno = :v2 AND job = :v3\n```", "wiki-2");

        await h.SendAsync("이 쿼리 정리해줘");

        // 다른 SQL 탭으로 옮겨 묻는다: 직전 위키 탭은 따로 실리고, 편집기의 새 값은 같은 사전에서 다음 번호를 받는다.
        h.Editor.TabId = Guid.NewGuid();
        h.Editor.Title = "SQL 2";
        h.Editor.Text = "SELECT * FROM EMP WHERE job = 'CLERK'";
        h.Editor.ConnectionProfileId = ConnectionA;
        await h.SendAsync("직무 조건도 넣어줘");

        var second = h.Runner.Requests[1];
        Assert.Equal("wiki-1", second.ResumeId);
        Assert.Contains("SELECT * FROM EMP WHERE job = :v3", second.Prompt, StringComparison.Ordinal); // 새 사전이면 :v1 이었을 것
        Assert.Contains("ename = :v1 AND deptno = :v2", second.Prompt, StringComparison.Ordinal); // 직전 위키 SQL 도 같은 자리표시
        Assert.Contains(", 값은 가림: 따옴표 값·숫자는 자리표시로 바뀜):", second.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("CLERK", second.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("'EMP'", second.Prompt, StringComparison.Ordinal);
        Assert.Equal("SELECT * FROM EMP WHERE ename = 'EMP' AND deptno = 10 AND job = 'CLERK'", h.Tabs.Opened[1].Sql);
        Assert.Single(h.TextConfirmed);
    }

    [Fact]
    public async Task The_last_wiki_tab_binds_are_sent_by_name_only_in_a_masking_conversation()
    {
        var h = new Harness(new SqlLiteralMasker()) { Mask = true };
        h.Editor.Text = "SELECT * FROM EMP"; // 값이 없는 글: 탭 SQL 의 첫 값이 :v1 이 된다
        h.Runner.Events = _ => DeptAnswer();

        await h.SendAsync("이번 달 입사자");
        await h.SendAsync("다음 달로 바꿔줘");

        var prompt = h.Runner.Requests[1].Prompt;
        Assert.Contains("- 그 탭의 바인드 값: 가림(FR_DD, TO_DD)", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("20261201", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("deptno = 10", prompt, StringComparison.Ordinal); // 탭 SQL 의 값도 가렸다
        Assert.Contains("deptno = :v1 AND hiredate BETWEEN :FR_DD AND :TO_DD", prompt, StringComparison.Ordinal); // 진짜 바인드는 그대로

        // 같은 SQL 에 값만 바꾼 답: 직전 탭과 같아 새 탭을 열지 않고 그 탭에 넣는다(위키가 준 값은 그대로).
        Assert.Equal(DeptSql, Assert.Single(h.Tabs.Opened).Sql);
        Assert.Equal("20261201", h.Tabs.State[h.Tabs.Opened[0].Id].Binds["FR_DD"]);
    }

    [Fact]
    public async Task A_masked_answer_that_keeps_the_masked_sql_with_new_binds_goes_to_the_last_tab()
    {
        var h = new Harness(new SqlLiteralMasker()) { Mask = true };
        h.Editor.Text = "SELECT * FROM EMP";
        h.Runner.Events = request => request.ResumeId is null
            ? DeptAnswer()
            : DeptAnswer("SELECT ename FROM EMP WHERE deptno = :v1 AND hiredate BETWEEN :FR_DD AND :TO_DD", "20260101", "20260131", "wiki-2");

        await h.SendAsync("이번 달 입사자");
        await h.SendAsync("올해 1월로 바꿔줘");

        Assert.Single(h.Tabs.Opened); // 되돌리면 직전 탭과 같은 SQL
        var binds = h.Tabs.State[h.Tabs.Opened[0].Id].Binds;
        Assert.Equal("20260101", binds["FR_DD"]);
        Assert.Equal("20260131", binds["TO_DD"]);
    }

    [Fact]
    public async Task An_unknown_placeholder_in_the_answer_is_left_as_is_with_a_note()
    {
        var h = MaskingHarness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\nSELECT * FROM EMP WHERE ename = :v1 AND deptno = :v9\n```");

        await h.SendAsync("부서 조건을 바꿔줘");

        Assert.Equal("SELECT * FROM EMP WHERE ename = 'EMP' AND deptno = :v9", Assert.Single(h.Tabs.Opened).Sql);
        Assert.Contains(WikiChatText.F(WikiChatText.UnknownPlaceholders, ":v9"), h.Texts);
    }

    [Fact]
    public async Task An_unclosed_string_is_not_sent_and_says_so()
    {
        var h = new Harness(new SqlLiteralMasker()) { Mask = true };
        h.Editor.Text = "SELECT * FROM EMP WHERE ename = 'EMP";

        await h.SendAsync("이 쿼리 고쳐줘");

        var prompt = h.Runner.Requests.Single().Prompt;
        Assert.DoesNotContain("ename = ", prompt, StringComparison.Ordinal);
        Assert.Contains("- 지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.Contains(AiTuningFlow.WikiMaskFailedText, h.Texts);
    }

    [Fact]
    public async Task A_closed_production_binding_still_sends_no_sql_even_with_a_masker()
    {
        var h = new Harness(new SqlLiteralMasker());
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(null, SkillWiki.Id) }; // 접속 없음 자리의 위키
        h.Scope = new AiGeneralScope(null, Masking: false, UnsafeBinding: true);

        await h.SendAsync("공장별 반품");

        var prompt = h.Runner.Requests.Single().Prompt;
        Assert.Contains("- 지금 편집기 SQL: 없음", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("tb_sample", prompt, StringComparison.Ordinal);
        Assert.Contains("- DB: 모름 · 접속 스키마: 모름", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_closed_binding_with_an_id_uses_that_connections_wiki_but_still_sends_no_sql()
    {
        var h = new Harness(new SqlLiteralMasker());
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionB, IndexWiki.Id) };
        h.Scope = new AiGeneralScope(null, Masking: false, UnsafeBinding: true, Bound: new AiBoundConnection(ConnectionB, null, false, null, null, AiAccessLevel.Off));
        h.Editor.ConnectionProfileId = ConnectionB;
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\nSELECT ename FROM EMP\n```");

        await h.SendAsync("사원 이름 조회해줘");

        var request = h.Runner.Requests.Single();
        Assert.Equal(IndexWiki.Folder, request.Folder);
        Assert.Contains("- 지금 편집기 SQL: 없음", request.Prompt, StringComparison.Ordinal);
        Assert.Contains("- DB: 모름 · 접속 스키마: 모름", request.Prompt, StringComparison.Ordinal);
        Assert.Equal(ConnectionB, Assert.Single(h.Tabs.Opened).Connection);
        Assert.Empty(h.Tabs.Runs);
    }

    // ---- I5: AI 허용 「끔」 접속의 위키 질문은 편집기 SQL 을 싣지 않는다 ----

    [Fact]
    public async Task An_ai_access_off_connection_sends_the_question_without_editor_sql_or_the_last_wiki_tab()
    {
        // 같은 대화에서 두 번: 첫 답이 연 탭이 둘째 차례의 「직전 위키 탭」 이 된다. 허용 「조회」 면 둘째에 그 탭 SQL·바인드가 실린다.
        static async Task<Harness> TwoSends(AiAccessLevel level)
        {
            var h = new Harness
            {
                Scope = new AiGeneralScope(new AiContext("DEV-APP", ConnectionEnvironment.Development, level), false, ConnectionA, true, Dbms: Dbms.Tibero, Schema: "APP_USER"),
            };
            h.Runner.Events = request => request.ResumeId is null ? EmpAnswer("wiki-1") : BindsOnlyAnswer("wiki-2");
            await h.SendAsync("이번 달 입사자");
            await h.SendAsync("올해 1월로");
            return h;
        }

        var query = await TwoSends(AiAccessLevel.Query);
        Assert.Contains(FakeEditor.DefaultSql, query.Runner.Requests[0].Prompt, StringComparison.Ordinal);
        Assert.Contains("- 직전 위키 SQL", query.Runner.Requests[1].Prompt, StringComparison.Ordinal); // 대조군
        Assert.Contains(EmpSql, query.Runner.Requests[1].Prompt, StringComparison.Ordinal);

        var off = await TwoSends(AiAccessLevel.Off);
        Assert.Single(off.Tabs.Opened); // 답은 그대로 새 탭에 열린다
        foreach (var request in off.Runner.Requests)
        {
            Assert.DoesNotContain(FakeEditor.DefaultSql, request.Prompt, StringComparison.Ordinal);
            Assert.DoesNotContain("- 직전 위키 SQL", request.Prompt, StringComparison.Ordinal);
            Assert.DoesNotContain(EmpSql, request.Prompt, StringComparison.Ordinal); // 직전 탭의 SQL(과 그 바인드 줄)도 싣지 않는다
        }

        Assert.Contains("이번 달 입사자", off.Runner.Requests[0].Prompt, StringComparison.Ordinal); // 질문은 간다
        Assert.Contains("올해 1월로", off.Runner.Requests[1].Prompt, StringComparison.Ordinal);
        Assert.Single(off.Texts, t => t == AiTuningFlow.WikiAccessOffText); // 범위 줄은 바뀔 때만
        Assert.DoesNotContain(AiTuningFlow.WikiAccessOffText, query.Texts);
    }

    [Fact]
    public async Task A_metadata_connection_still_sends_editor_sql()
    {
        var h = new Harness
        {
            Scope = new AiGeneralScope(new AiContext("DEV-APP", ConnectionEnvironment.Development, AiAccessLevel.Metadata), false, ConnectionA, true),
        };

        await h.SendAsync("공장별 반품");

        Assert.Contains(FakeEditor.DefaultSql, h.Runner.Requests.Single().Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(AiTuningFlow.WikiAccessOffText, h.Texts);
    }

    [Theory]
    [InlineData(AiAccessLevel.Metadata, true)]
    [InlineData(AiAccessLevel.Query, true)]
    [InlineData(AiAccessLevel.Off, false)]
    public async Task A_bound_tab_uses_the_profiles_real_access_level_not_the_placeholder(AiAccessLevel level, bool sendsSql)
    {
        // 묶인 접속의 문맥은 도구를 닫는 자리값 「끔」 을 늘 갖는다: 그것이 아니라 접속의 실제 수준으로 판단한다.
        var h = new Harness();
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionB, IndexWiki.Id) };
        h.Scope = new AiGeneralScope(
            null, Masking: false,
            Bound: new AiBoundConnection(ConnectionB, new AiContext("DEV-B", ConnectionEnvironment.Development, AiAccessLevel.Off), false, Dbms.Oracle, "SCOTT", level));
        h.Editor.ConnectionProfileId = ConnectionB;

        await h.SendAsync("사원 이름 조회해줘");

        var prompt = h.Runner.Requests.Single().Prompt;
        Assert.Equal(sendsSql, prompt.Contains(FakeEditor.DefaultSql, StringComparison.Ordinal));
        Assert.Contains("사원 이름 조회해줘", prompt, StringComparison.Ordinal);
        Assert.Equal(!sendsSql, h.Texts.Contains(AiTuningFlow.WikiAccessOffText));
    }

    private static AiGeneralScope BoundScope(bool masking) => new(
        null, Masking: false,
        Bound: new AiBoundConnection(ConnectionB, new AiContext("DEV-B", ConnectionEnvironment.Development, AiAccessLevel.Off), masking, Dbms.Oracle, "SCOTT", AiAccessLevel.Query));

    [Fact]
    public async Task A_tab_bound_to_a_development_connection_that_is_not_connected_uses_that_connection()
    {
        var h = new Harness();
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionB, IndexWiki.Id) }; // 접속 A = 스킬 위키, 접속 B = 색인 위키
        h.Scope = BoundScope(masking: false);
        h.Editor.ConnectionProfileId = ConnectionB;
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\nSELECT ename FROM EMP\n```");

        await h.SendAsync("사원 이름 조회해줘");

        var request = h.Runner.Requests.Single();
        Assert.Equal(IndexWiki.Folder, request.Folder); // 그 접속의 위키
        Assert.Contains("- DB: Oracle · 접속 스키마: SCOTT", request.Prompt, StringComparison.Ordinal);
        Assert.Contains(FakeEditor.DefaultSql, request.Prompt, StringComparison.Ordinal);
        Assert.Empty(h.TextConfirmed);

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Equal(ConnectionB, opened.Connection); // 새 탭은 그 접속으로
        Assert.Empty(h.Tabs.Runs); // 접속하지 않았다: 스스로 실행하지 않는다(접속 창이 저절로 뜨지 않게)
        Assert.Contains(AiTuningFlow.WikiNotConnectedText, h.Texts);
        Assert.Single(h.RunCards);
    }

    [Fact]
    public async Task A_masking_tab_bound_to_a_connection_that_is_not_connected_masks_and_confirms_with_its_name()
    {
        var h = new Harness(new SqlLiteralMasker());
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithActive(ConnectionB, SkillWiki.Id) };
        h.Scope = BoundScope(masking: true);
        h.Editor.ConnectionProfileId = ConnectionB;
        h.Editor.Text = MaskedSql;

        await h.SendAsync("쿼리에 비즈니스 설명을 붙여줘");

        var prompt = h.Runner.Requests.Single().Prompt;
        Assert.Contains("ename = :v1 AND deptno = :v2", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("'EMP'", prompt, StringComparison.Ordinal);
        Assert.Equal("DEV-B", Assert.Single(h.TextConfirmed).ConnectionName);
    }

    // ---- 설계 결정 15(사용자 제보 2026-12-11): 고친 SQL 의 새 탭은 원래 탭의 바인드 값을 이어받는다 ----

    /// <summary>컬럼 별칭만 바꾼 <see cref="EmpSql"/>(같은 바인드 이름).</summary>
    private const string EmpAliasSql = "SELECT ename AS 사원명 FROM EMP WHERE hiredate BETWEEN TO_DATE(:FR_DD, 'YYYYMMDD') AND TO_DATE(:TO_DD, 'YYYYMMDD')";

    private static IReadOnlyList<AiEvent> SqlOnly(string sql, string? binds = null, string session = "wiki-2") => FakeRunner.Answer(
        "별칭을 바꿨습니다. 바인드 값은 기존 탭 값을 그대로 쓰면 됩니다.\n```sql oranda\n" + sql + "\n```" + (binds is null ? string.Empty : "\n```binds oranda\n" + binds + "\n```"), session);

    /// <summary>사용자가 연 자기 탭(위키가 연 탭 아님)을 활성으로 두고 그 탭의 바인드 값을 정해 둔다.</summary>
    private static Guid UserTab(Harness h, string title, string sql, Dictionary<string, string> binds)
    {
        var id = Guid.NewGuid();
        h.Tabs.State[id] = (title, sql, ConnectionA, new Dictionary<string, string>(binds, StringComparer.OrdinalIgnoreCase));
        h.Editor.TabId = id;
        h.Editor.Title = title;
        h.Editor.Text = sql;
        h.Editor.ConnectionProfileId = ConnectionA;
        return id;
    }

    [Fact]
    public async Task A_modified_sql_with_the_same_bind_names_opens_a_new_tab_with_the_source_tab_current_values()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer();
        await h.SendAsync("이번 달 입사자");
        var first = Assert.Single(h.Tabs.Opened).Id;
        h.Tabs.State[first].Binds["FR_DD"] = "20260101"; // 사용자가 그 탭의 값을 고쳤다: 지금 값을 이어받는다
        h.Tabs.State[first].Binds["TO_DD"] = "20260131";

        h.Runner.Events = _ => SqlOnly(EmpAliasSql);
        await h.SendAsync("엑셀 출력을 해야 하는데 컬럼을 한글로 바꿔줘");

        Assert.Contains("Oranda 가 원래 탭(지금 편집기·직전 위키 탭)의 바인드 값을 새 탭에 이어 넣는다", h.Runner.Requests[1].Prompt, StringComparison.Ordinal);
        Assert.Equal(2, h.Tabs.Opened.Count);
        var opened = h.Tabs.Opened[1];
        Assert.Equal(EmpAliasSql, opened.Sql);
        Assert.Equal("20260101", opened.Binds["FR_DD"]);
        Assert.Equal("20260131", opened.Binds["TO_DD"]);
        Assert.Contains("바인드: FR_DD=20260101, TO_DD=20260131 (「이번 달 입사자」 탭에서 가져옴)", h.Texts);
        Assert.DoesNotContain(h.Texts, t => t.StartsWith("값이 없는 바인드", StringComparison.Ordinal));
        Assert.Empty(h.Tabs.Runs); // 실행을 바라지 않았다: 「실행」 카드
        Assert.Contains(AiTuningFlow.WikiOpenedText, h.Texts);
    }

    [Fact]
    public async Task Answer_binds_override_carried_values_and_names_missing_from_the_source_stay_missing()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer();
        await h.SendAsync("이번 달 입사자");

        h.Runner.Events = _ => SqlOnly(EmpAliasSql + " AND deptno = :DEPTNO", "{\"FR_DD\":\"20270101\"}");
        await h.SendAsync("부서 조건도 넣어줘");

        var opened = h.Tabs.Opened[1];
        Assert.Equal("20270101", opened.Binds["FR_DD"]); // 답의 값이 먼저
        Assert.Equal("20261210", opened.Binds["TO_DD"]); // 나머지는 원래 탭에서
        Assert.False(opened.Binds.ContainsKey("DEPTNO"));
        Assert.Contains("바인드: FR_DD=20270101", h.Texts);
        Assert.Contains("바인드: TO_DD=20261210 (「이번 달 입사자」 탭에서 가져옴)", h.Texts);
        Assert.Contains(WikiChatText.F(WikiChatText.BindsMissing, "DEPTNO"), h.Texts);
    }

    [Fact]
    public async Task The_source_is_the_editor_tab_captured_at_send_time_even_if_the_user_switches_tabs_during_the_run()
    {
        var h = new Harness();
        UserTab(h, "SQL 3", "SELECT * FROM EMP WHERE deptno = :DEPTNO", new() { ["DEPTNO"] = "10" });
        var other = Guid.NewGuid();
        h.Tabs.State[other] = ("SQL 4", "SELECT * FROM EMP WHERE deptno = :DEPTNO", ConnectionA, new(StringComparer.OrdinalIgnoreCase) { ["DEPTNO"] = "20" });
        h.Runner.Events = _ =>
        {
            h.Editor.TabId = other; // 실행 중에 다른 탭으로 옮겼다
            h.Editor.Title = "SQL 4";
            return SqlOnly("SELECT ename AS 사원명 FROM EMP WHERE deptno = :DEPTNO");
        };

        await h.SendAsync("컬럼을 한글로 바꿔줘");

        var opened = Assert.Single(h.Tabs.Opened);
        Assert.Equal("10", opened.Binds["DEPTNO"]);
        Assert.Contains("바인드: DEPTNO=10 (「SQL 3」 탭에서 가져옴)", h.Texts);
    }

    [Fact]
    public async Task The_editor_tab_wins_over_the_last_wiki_tab_and_a_closed_source_falls_back_to_the_last_wiki_tab_then_to_none()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer();
        await h.SendAsync("이번 달 입사자");

        // 편집기 탭과 직전 위키 탭이 다 열려 있다: 편집기 탭 값이 먼저
        var mine = UserTab(h, "SQL 3", EmpSql, new() { ["FR_DD"] = "20250101", ["TO_DD"] = "20250131" });
        h.Runner.Events = _ => SqlOnly(EmpAliasSql);
        await h.SendAsync("컬럼을 한글로 바꿔줘");
        Assert.Equal("20250101", h.Tabs.Opened[1].Binds["FR_DD"]);
        Assert.Contains("바인드: FR_DD=20250101, TO_DD=20250131 (「SQL 3」 탭에서 가져옴)", h.Texts);

        // 실행 중에 편집기 탭을 닫았다: 직전 위키 탭(이번 차례가 볼 수 있는 탭)의 값
        var lastWiki = h.Tabs.Opened[1].Id;
        h.Tabs.State[lastWiki].Binds["FR_DD"] = "20240101";
        mine = UserTab(h, "SQL 5", EmpSql, new() { ["FR_DD"] = "20250101", ["TO_DD"] = "20250131" });
        h.Runner.Events = _ =>
        {
            h.Tabs.Closed.Add(mine);
            return SqlOnly(EmpAliasSql.Replace("사원명", "이름", StringComparison.Ordinal));
        };
        await h.SendAsync("별칭을 이름으로");
        Assert.Equal("20240101", h.Tabs.Opened[2].Binds["FR_DD"]);
        Assert.Contains(h.Texts, t => t.StartsWith("바인드: FR_DD=20240101, TO_DD=", StringComparison.Ordinal) && t.EndsWith("(「컬럼을 한글로 바꿔줘」 탭에서 가져옴)", StringComparison.Ordinal));

        // 편집기 탭도 직전 위키 탭도 닫혔다: 이어받을 값이 없다
        mine = UserTab(h, "SQL 6", EmpSql, new() { ["FR_DD"] = "20250101" });
        var lastBefore = h.Tabs.Opened[2].Id;
        h.Runner.Events = _ =>
        {
            h.Tabs.Closed.Add(mine);
            h.Tabs.Closed.Add(lastBefore);
            return SqlOnly(EmpAliasSql.Replace("사원명", "성명", StringComparison.Ordinal));
        };
        await h.SendAsync("별칭을 성명으로");
        Assert.Empty(h.Tabs.Opened[3].Binds);
        Assert.Equal(WikiChatText.F(WikiChatText.BindsMissing, "FR_DD, TO_DD"), h.Texts.Last(t => t.StartsWith("값이 없는 바인드", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_modified_sql_runs_by_itself_when_every_value_is_carried_and_the_question_asks_to_run()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer();
        await h.SendAsync("이번 달 입사자 SQL 만 만들어줘");
        Assert.Empty(h.Tabs.Runs);

        h.Runner.Events = _ => SqlOnly(EmpAliasSql);
        await h.SendAsync("컬럼을 한글로 바꿔서 조회해줘");

        var opened = h.Tabs.Opened[1];
        Assert.Equal([opened.Id], h.Tabs.Runs);
        Assert.Contains(AiTuningFlow.WikiRanText, h.Texts);
        Assert.Equal("20261201", opened.Binds["FR_DD"]);
        Assert.DoesNotContain(h.Texts, t => t.StartsWith("값이 없는 바인드", StringComparison.Ordinal));
    }

    // ---- 위키에도 이미지(사용자 요청 2026-12-11) ----

    [Fact]
    public async Task Images_go_to_the_wiki_runner_with_an_image_section_in_the_skill_prompt()
    {
        var h = new Harness();

        await h.SendWithImagesAsync("이 화면의 오류 원인", count: 2);

        var request = Assert.Single(h.Runner.Requests);
        Assert.NotNull(request.Images);
        Assert.Equal(2, request.Images!.Count);
        Assert.All(request.Images, i => Assert.Equal("image/png", i.MediaType));
        Assert.StartsWith("/nl2sql 이 화면의 오류 원인", request.Prompt, StringComparison.Ordinal);
        Assert.Contains(WikiPrompt.ImagesHeading + "\n- 사용자가 이미지 2장을", request.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(h.Texts, t => t.Contains("이미지를 보낼 수 없습니다", StringComparison.Ordinal));
        Assert.Equal(2, h.Chat.Entries.OfType<ChatUserEntry>().Single().Images.Count); // 사용자 줄에 축소 이미지
        Assert.Empty(h.ImagesConfirmed); // 가리지 않는 대화: 확인 없이 감사만
        Assert.Single(h.ImagesAudited);
        Assert.Equal(new long[] { 3, 3 }, h.Chat.ProblemLog.WikiTurns.Single().ImageBytes); // 문제 보고서: 장수·크기만
    }

    [Fact]
    public async Task Index_mode_sends_images_too()
    {
        var h = new Harness { Settings = ClaudeCode(IndexWiki) };

        await h.SendWithImagesAsync("이 표를 만드는 SQL");

        var request = Assert.Single(h.Runner.Requests);
        Assert.Equal(WikiMode.Index, request.Mode);
        Assert.Single(request.Images!);
        Assert.Contains(WikiPrompt.ImagesHeading, request.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_only_wiki_turns_carry_no_images_and_no_image_section()
    {
        var h = new Harness();

        await h.SendAsync("공장별 반품");

        var request = Assert.Single(h.Runner.Requests);
        Assert.Null(request.Images);
        Assert.DoesNotContain(WikiPrompt.ImagesHeading, request.Prompt, StringComparison.Ordinal);
        Assert.Empty(h.Chat.ProblemLog.WikiTurns.Single().ImageBytes);
    }

    [Fact]
    public async Task A_follow_up_with_new_images_resumes_the_same_wiki_session()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer("wiki-img");

        await h.SendAsync("사원 조회");
        await h.SendWithImagesAsync("이 결과와 다르게 나와", count: 3);

        Assert.Equal(2, h.Runner.Requests.Count);
        var second = h.Runner.Requests[1];
        Assert.Equal("wiki-img", second.ResumeId);
        Assert.Equal(3, second.Images!.Count);
        Assert.StartsWith("이 결과와 다르게 나와", second.Prompt, StringComparison.Ordinal); // 이어 묻기 틀
        Assert.Contains(WikiPrompt.ImagesHeading + "\n- 사용자가 이미지 3장을", second.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Images_only_are_sent_with_a_stand_in_question()
    {
        var h = new Harness();

        await h.SendWithImagesAsync(string.Empty);

        var request = Assert.Single(h.Runner.Requests);
        Assert.StartsWith("/nl2sql " + AiTuningFlow.WikiImageOnlyQuestion, request.Prompt, StringComparison.Ordinal);
        Assert.Single(request.Images!);
    }

    [Fact]
    public async Task More_than_five_images_are_refused_like_the_general_chat()
    {
        var h = new Harness();

        await h.SendWithImagesAsync("질문", count: AiImageNormalizer.MaxCount + 1);

        Assert.Empty(h.Runner.Requests);
        Assert.Contains(h.Texts, t => t.Contains("장까지 보낼 수 있습니다", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_masking_conversation_asks_the_existing_text_and_image_confirmations()
    {
        var h = new Harness(new SqlLiteralMasker()) { Mask = true };

        await h.SendWithImagesAsync("이 화면 설명");

        Assert.Single(h.TextConfirmed);
        var notice = Assert.Single(h.ImagesConfirmed);
        Assert.True(notice.Masking);
        Assert.Equal(1, notice.Count);
        Assert.Single(h.ImagesAudited);
        Assert.Single(h.Runner.Requests);
        Assert.True(h.Chat.ProblemLog.WikiTurns.Single().Masking);
    }

    [Fact]
    public async Task Refusing_the_image_confirmation_sends_nothing_and_records_no_audit()
    {
        var h = new Harness(new SqlLiteralMasker()) { Mask = true, ImageAnswer = false };

        await h.SendWithImagesAsync("이 화면 설명");

        Assert.Single(h.ImagesConfirmed);
        Assert.Empty(h.ImagesAudited);
        Assert.Empty(h.Runner.Requests);
    }

    [Fact]
    public async Task Refusing_the_wiki_consent_does_not_ask_or_audit_images()
    {
        var h = new Harness();
        h.Consent.Answer = false;

        await h.SendWithImagesAsync("이 화면 설명");

        Assert.Empty(h.ImagesConfirmed);
        Assert.Empty(h.ImagesAudited);
        Assert.Empty(h.Runner.Requests);
    }

    // ---- 위키에도 파일(사용자 요청 2026-12-11) ----

    private static AiFileAttachment SqlFile(string name = "query.sql") => new(name, AiFileKind.Text, 8, Text: "SELECT 1");

    private static AiFileAttachment Pdf(string name = "spec.pdf") => new(name, AiFileKind.Pdf, 9, Data: "%PDF-1.4\n"u8.ToArray());

    [Theory]
    [InlineData(WikiMode.Skill)]
    [InlineData(WikiMode.Index)]
    public async Task Files_including_pdf_go_to_the_wiki_runner_in_both_modes(WikiMode mode)
    {
        var h = new Harness { Settings = ClaudeCode(mode == WikiMode.Skill ? SkillWiki : IndexWiki) };

        await h.SendWithFilesAsync("이 쿼리와 문서를 참고해", SqlFile(), Pdf());

        var request = Assert.Single(h.Runner.Requests);
        Assert.Equal(["query.sql", "spec.pdf"], request.Files!.Select(f => f.Name));
        Assert.DoesNotContain("/example/", request.Prompt, StringComparison.Ordinal); // 원래 경로는 보내지 않는다(실행기가 임시 폴더 경로를 붙인다)
        Assert.Equal(2, h.Chat.Entries.OfType<ChatUserEntry>().Single().Files.Count);
        var record = h.Chat.ProblemLog.WikiTurns.Single();
        Assert.Equal([("query.sql", 8L, "Text"), ("spec.pdf", 9L, "Pdf")], record.Files.Select(f => (f.Name, f.SizeBytes, f.Kind)));
    }

    [Fact]
    public async Task A_follow_up_with_files_resumes_the_wiki_session()
    {
        var h = new Harness();
        h.Runner.Events = _ => EmpAnswer("wiki-files");

        await h.SendAsync("사원 조회");
        await h.SendWithFilesAsync(string.Empty, SqlFile("expected.sql"));

        var second = h.Runner.Requests[1];
        Assert.Equal("wiki-files", second.ResumeId);
        Assert.Equal("expected.sql", Assert.Single(second.Files!).Name);
        Assert.StartsWith(AiFileText.FileOnlyQuestion, second.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_masking_wiki_conversation_confirms_files_with_the_text_confirmation()
    {
        var h = new Harness(new SqlLiteralMasker()) { Mask = true };

        await h.SendWithFilesAsync(string.Empty, SqlFile());

        Assert.Single(h.TextConfirmed);
        Assert.Empty(h.ImagesConfirmed);
        Assert.Single(h.Runner.Requests);
    }

    [Fact]
    public async Task More_than_five_files_are_refused()
    {
        var h = new Harness();

        await h.SendWithFilesAsync("질문", [.. Enumerable.Range(1, 6).Select(i => SqlFile($"f{i}.sql"))]);

        Assert.Empty(h.Runner.Requests);
        Assert.Contains(AiFileText.F(AiFileText.TooMany, 5), h.Texts);
    }

    [Fact]
    public async Task An_attached_file_with_v1_binds_moves_the_wiki_placeholder_prefix()
    {
        var h = MaskingHarness();

        await h.SendWithFilesAsync("이 파일과 비교해", new AiFileAttachment("mine.sql", AiFileKind.Text, 30, Text: "SELECT * FROM EMP WHERE ename = :v1"));

        var prompt = h.Runner.Requests.Single().Prompt;
        Assert.Contains("값은 가림", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("ename = :v1 AND", prompt, StringComparison.Ordinal); // 편집기 SQL 은 :v 가 아닌 접두로 가렸다
    }

    // ---- 시간 제한(사용자 제보 2026-12-11: 「180초 어디에 설정된거야?」) ----

    private const string Places = "위키 칩 ▾ > 시간 제한 또는 설정 > AI > 위키 시간 제한";

    private static AiError Timeout(int seconds) => new($"위키 실행이 제한 시간({seconds}초) 안에 끝나지 않아 중단했습니다.", "wiki_timeout");

    private sealed class NoScanner : Oranda.Core.Ai.Wiki.IWikiFolderScanner
    {
        public WikiFolderScan Scan(string folder) => new(folder, [], []);
    }

    private sealed class NoDialogs : Oranda.App.Features.Ai.Wiki.IWikiDialogs
    {
        public Task<string?> PickFolderAsync(CancellationToken ct, string? title = null) => Task.FromResult<string?>(null);

        public Task<Oranda.App.Features.Ai.Wiki.WikiMethodChoice?> ChooseMethodAsync(Oranda.App.Features.Ai.Wiki.WikiMethodRequest request, CancellationToken ct) =>
            Task.FromResult<Oranda.App.Features.Ai.Wiki.WikiMethodChoice?>(null);

        public Task<bool> ConfirmAsync(Oranda.App.Features.Ai.Wiki.WikiConsentRequest request, CancellationToken ct) => Task.FromResult(false);

        public Task<string?> RenameAsync(Oranda.App.Features.Ai.Wiki.WikiRenameRequest request, CancellationToken ct) => Task.FromResult<string?>(null);

        public Task<int?> ChooseTimeoutAsync(int currentSeconds, CancellationToken ct) => Task.FromResult<int?>(null);
    }

    /// <summary>앱처럼 설정을 저장소(메모리)에 두고, 대화 창에 위키 붙이기 흐름을 잇는다(「시간 늘려 다시 보내기」 가 저장하는 곳).</summary>
    private static Oranda.App.Shell.Settings.SettingsService UseStore(Harness h)
    {
        var store = new Oranda.Testing.InMemorySettingsStore { Current = new AppSettings { Ai = h.Settings } };
        var settings = new Oranda.App.Shell.Settings.SettingsService(store);
        settings.LoadAsync().GetAwaiter().GetResult();
        h.Live = () => settings.Current.Ai;
        h.Chat.ConnectionIdProvider = () => h.ConnectionId;
        h.Chat.Wiki = new Oranda.App.Features.Ai.Wiki.WikiAttachFlow(new NoScanner(), settings, new NoDialogs());
        return settings;
    }

    private static async Task SettleAsync(Harness h)
    {
        await Task.Delay(10);
        while (h.Chat.IsRunning || h.Flow.IsRunning || h.Chat.IsBusy)
        {
            await Task.Delay(5);
        }

        await Task.Delay(20);
    }

    private static WikiDiagnosisCard DiagnosisCard(Harness h) =>
        h.Chat.Entries.OfType<ChatCardEntry>().Select(e => e.Card).OfType<WikiDiagnosisCard>().Last();

    [Fact]
    public async Task The_timeout_line_and_card_name_where_to_raise_the_limit()
    {
        var h = new Harness { Settings = ClaudeCode(SkillWiki, timeoutSeconds: 600) };
        h.Runner.Events = _ => [new AiStarted("wiki-e"), Timeout(600)];

        await h.SendAsync("공장별 반품");

        Assert.Contains("오류: 위키 실행이 제한 시간(10분) 안에 끝나지 않아 중단했습니다. " + Places + "에서 늘릴 수 있습니다.", h.Texts);
        var card = DiagnosisCard(h);
        var item = Assert.Single(card.Items);
        Assert.Contains(Places, item.Headline, StringComparison.Ordinal);
        Assert.Contains("시간 늘려 다시 보내기", item.Headline, StringComparison.Ordinal);
        Assert.Contains(Places, item.Who, StringComparison.Ordinal);
        Assert.Contains("위키 실행이 제한 시간(600초)", item.What, StringComparison.Ordinal); // 무엇: 은 실행기가 낸 원래 오류 줄
        Assert.True(card.CanRetry);
        Assert.True(card.OpenReportCommand.CanExecute(null)); // 「문제 보고서 저장…」 은 그대로
    }

    [Fact]
    public async Task A_non_timeout_error_card_has_no_retry_button()
    {
        var h = new Harness();
        h.Runner.Events = _ => [new AiStarted("wiki-e"), new AiError("Not logged in · Please run /login", "cli_not_logged_in")];

        await h.SendAsync("공장별 반품");

        var card = DiagnosisCard(h);
        Assert.Equal(WikiProblemKind.NotLoggedIn, Assert.Single(card.Problems).Kind);
        Assert.False(card.CanRetry);
        Assert.False(card.RetryCommand.CanExecute(null));

        Assert.False(new WikiDiagnosisCard([new WikiProblem(WikiProblemKind.Timeout, "x", "x", "x")], null, () => { }).CanRetry);
    }

    [Fact]
    public async Task Retry_doubles_and_saves_the_limit_and_resends_the_same_question_and_files_in_a_new_session()
    {
        var h = new Harness { Settings = ClaudeCode(SkillWiki, timeoutSeconds: 600) };
        var settings = UseStore(h);
        h.Runner.Events = request => h.Runner.Requests.Count switch
        {
            1 => EmpAnswer("wiki-1"),
            2 => [new AiStarted("wiki-2"), Timeout(600)],
            _ => EmpAnswer("wiki-3"),
        };

        await h.SendAsync("이번 달 입사자"); // 새 세션 wiki-1
        await h.SendWithFilesAsync("다음 달도", SqlFile()); // 그 세션을 이어 가다 시간 초과
        await SettleAsync(h);
        Assert.Equal("wiki-1", h.Runner.Requests[1].ResumeId);
        Assert.DoesNotContain("/nl2sql", h.Runner.Requests[1].Prompt, StringComparison.Ordinal); // 이어 묻기 틀

        var card = DiagnosisCard(h);
        await card.RetryCommand.ExecuteAsync(null);
        await SettleAsync(h);

        Assert.Equal(3, h.Runner.Requests.Count);
        var retry = h.Runner.Requests[2];
        Assert.Null(retry.ResumeId); // 끊긴 세션은 쓰지 않는다
        Assert.StartsWith("/nl2sql 다음 달도", retry.Prompt, StringComparison.Ordinal); // 새 세션의 처음 틀
        Assert.Equal(TimeSpan.FromMinutes(20), retry.Timeout);
        Assert.Equal("query.sql", Assert.Single(retry.Files!).Name);
        Assert.Equal(1200, settings.Current.Ai.Wiki.TimeoutSeconds);
        Assert.Contains("위키 시간 제한을 20분(으)로 늘려 저장하고 같은 질문을 새 위키 세션으로 다시 보냅니다.", h.Texts);
        Assert.False(card.RetryCommand.CanExecute(null)); // 한 번만
    }

    [Fact]
    public async Task Retry_from_a_short_limit_goes_to_at_least_ten_minutes_and_never_past_thirty()
    {
        var h = new Harness { Settings = ClaudeCode(SkillWiki, timeoutSeconds: 120) };
        var settings = UseStore(h);
        h.Runner.Events = request => request.Timeout.TotalSeconds < 1800 ? [new AiStarted("wiki-e"), Timeout((int)request.Timeout.TotalSeconds)] : EmpAnswer("wiki-ok");

        await h.SendAsync("공장별 반품");
        await DiagnosisCard(h).RetryCommand.ExecuteAsync(null);
        await SettleAsync(h);
        Assert.Equal(600, settings.Current.Ai.Wiki.TimeoutSeconds);
        Assert.Equal(TimeSpan.FromMinutes(10), h.Runner.Requests[1].Timeout);

        await DiagnosisCard(h).RetryCommand.ExecuteAsync(null);
        await SettleAsync(h);
        await DiagnosisCard(h).RetryCommand.ExecuteAsync(null);
        await SettleAsync(h);
        Assert.Equal(1800, settings.Current.Ai.Wiki.TimeoutSeconds);
        Assert.Equal(TimeSpan.FromMinutes(30), h.Runner.Requests[^1].Timeout);
        Assert.All(h.Runner.Requests.Skip(1), r => Assert.StartsWith("/nl2sql 공장별 반품", r.Prompt, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Retry_does_not_fall_back_to_the_general_chat_when_the_wiki_was_turned_off()
    {
        var h = new Harness { Settings = ClaudeCode(SkillWiki, timeoutSeconds: 600) };
        var settings = UseStore(h);
        h.Runner.Events = _ => [new AiStarted("wiki-e"), Timeout(600)];
        await h.SendAsync("공장별 반품");

        await settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = s.Ai.Wiki.WithActive(ConnectionA, null) } });
        await DiagnosisCard(h).RetryCommand.ExecuteAsync(null);
        await SettleAsync(h);

        Assert.Single(h.Runner.Requests);
        Assert.Empty(h.Driver.Requests);
        Assert.Equal(600, settings.Current.Ai.Wiki.TimeoutSeconds);
        Assert.Contains(Oranda.App.Features.Ai.Wiki.WikiText.RetryNoWiki, h.Texts);
        Assert.True(DiagnosisCard(h).RetryCommand.CanExecute(null)); // 보내지 않았으니 다시 누를 수 있다

        // 위키를 다시 켜면 누를 수 있고, 보낸 뒤에는 꺼진다.
        await settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = s.Ai.Wiki.WithActive(ConnectionA, SkillWiki.Id) } });
        var card = DiagnosisCard(h);
        await card.RetryCommand.ExecuteAsync(null);
        await SettleAsync(h);
        Assert.Equal(2, h.Runner.Requests.Count);
        Assert.Null(h.Runner.Requests[1].ResumeId);
        Assert.False(card.RetryCommand.CanExecute(null));
    }

    [Fact]
    public async Task Retry_never_lowers_a_limit_raised_in_the_meantime()
    {
        var h = new Harness { Settings = ClaudeCode(SkillWiki, timeoutSeconds: 600) };
        var settings = UseStore(h);
        h.Runner.Events = request => h.Runner.Requests.Count == 1 ? [new AiStarted("wiki-e"), Timeout(600)] : EmpAnswer("wiki-ok");
        await h.SendAsync("공장별 반품");

        await settings.UpdateAsync(s => s with { Ai = s.Ai with { Wiki = s.Ai.Wiki with { TimeoutSeconds = 1800 } } }); // 칩에서 30분으로
        await DiagnosisCard(h).RetryCommand.ExecuteAsync(null);
        await SettleAsync(h);

        Assert.Equal(1800, settings.Current.Ai.Wiki.TimeoutSeconds); // 두 배(20분)로 줄이지 않는다
        Assert.Equal(TimeSpan.FromMinutes(30), h.Runner.Requests[1].Timeout);
    }

    private static readonly SqlWikiArea OrderArea = new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001"), "주문", "/tmp/example-areas/order");

    private static readonly SqlWikiArea StockArea = new(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002"), "재고", "/tmp/example-areas/stock");

    private static readonly ReferenceWiki MemoWiki = new(Guid.Parse("cccccccc-0000-0000-0000-000000000001"), "업무 메모", "/tmp/example-memo");

    private static readonly AiWikiEntry OrderAreaEntry = new(
        Guid.Parse("aaaaaaaa-0000-0000-0000-000000000009"), "주문 SQL", OrderArea.SqlFolder, WikiMode.Skill, "sql", WikiAgentKind.ClaudeCode, "hash-9");

    /// <summary>업무 둘(기본 = 주문)·참고 위키 하나를 더한 위키 설정.</summary>
    private static AiWikiSettings WithAreas(AiWikiSettings wiki) =>
        (wiki with { Areas = [OrderArea, StockArea], References = [MemoWiki] }).WithAreaFor(ConnectionA, OrderArea.Id);

    [Fact]
    public async Task Wiki_question_passes_read_directories_and_scope_prompt()
    {
        var h = new Harness();
        var wiki = WithAreas(h.Settings.Wiki).WithAreaOn(ConnectionA, StockArea.Id, on: true).WithReferenceOn(ConnectionA, MemoWiki.Id, on: true);
        h.Settings = h.Settings with { Wiki = wiki };

        await h.SendAsync("지난달 반품 건수");

        var request = Assert.Single(h.Runner.Requests);
        Assert.Equal(SkillWiki.Folder, request.Folder); // 주 위키(팀) 폴더에서 돈다
        Assert.Equal([OrderArea.SqlFolder, StockArea.SqlFolder, MemoWiki.Folder], request.ReadDirectories);
        Assert.Contains("- 주문 (기본): " + OrderArea.SqlFolder + "\n", request.Prompt, StringComparison.Ordinal);
        Assert.Contains("- 재고: " + StockArea.SqlFolder + "\n", request.Prompt, StringComparison.Ordinal);
        Assert.Contains("참고 위키 (읽기만, 업무 메모):\n- 업무 메모: " + MemoWiki.Folder + "\n", request.Prompt, StringComparison.Ordinal);
        Assert.Contains(WikiPrompt.TeamPriority, request.Prompt, StringComparison.Ordinal); // 팀 위키에서 돈다: 뜻은 팀 위키를 따른다(사용자 결정 2026-12-18)
        Assert.Equal([SkillWiki], h.Consent.Asked);

        // 이어 묻기: 같은 세션을 잇고, 범위는 차례마다 다시 계산한다(그사이 끈 업무는 빠진다).
        h.Settings = h.Settings with { Wiki = h.Settings.Wiki.WithAreaOn(ConnectionA, StockArea.Id, on: false) };
        await h.SendAsync("공장별로");

        Assert.Equal(2, h.Runner.Requests.Count);
        var next = h.Runner.Requests[1];
        Assert.Equal("wiki-sess", next.ResumeId);
        Assert.Equal([OrderArea.SqlFolder, MemoWiki.Folder], next.ReadDirectories);
        Assert.Contains("- 주문 (기본): " + OrderArea.SqlFolder + "\n", next.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain(StockArea.SqlFolder, next.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Wiki_question_without_areas_sends_unchanged_request()
    {
        var plain = new Harness();
        await plain.SendAsync("지난달 반품 건수");

        var missing = new Harness { DirectoryExists = _ => false }; // 업무·참고 위키가 있지만 폴더가 없다: 범위에서 빠진다
        missing.Settings = missing.Settings with { Wiki = WithAreas(missing.Settings.Wiki).WithReferenceOn(ConnectionA, MemoWiki.Id, on: true) };
        await missing.SendAsync("지난달 반품 건수");

        var expected = Assert.Single(plain.Runner.Requests);
        var actual = Assert.Single(missing.Runner.Requests);
        Assert.Null(expected.ReadDirectories);
        Assert.Null(actual.ReadDirectories);
        Assert.Equal(expected.Folder, actual.Folder);
        Assert.Equal(expected.Prompt, actual.Prompt);
        Assert.DoesNotContain("개인 SQL 위키", actual.Prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("참고 위키", actual.Prompt, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Default_area_wiki_alone_runs_with_consent_gate()
    {
        var h = new Harness();
        var areas = WithAreas(new AiWikiSettings { Entries = [OrderAreaEntry], TimeoutSeconds = 90 }); // 주 위키 없음
        h.Settings = h.Settings with { Wiki = areas };

        await h.SendAsync("위키 끔");

        Assert.Empty(h.Runner.Requests); // 칩이 「없음」이면 업무가 있어도 일반 대화
        Assert.Single(h.Driver.Requests);
        Assert.Empty(h.Consent.Asked);

        h.Settings = h.Settings with { Wiki = areas.WithActive(ConnectionA, OrderAreaEntry.Id) }; // 「내 SQL 위키만」
        h.Consent.Answer = false;

        await h.SendAsync("지난달 주문 건수");

        Assert.Empty(h.Runner.Requests);
        Assert.Single(h.Driver.Requests); // 위키 쪽에서 거절했다: 일반 대화로 새지 않는다
        Assert.Equal([OrderAreaEntry], h.Consent.Asked);
        Assert.Contains(AiTuningFlow.WikiConsentRefusedText, h.Texts);

        h.Consent.Answer = true;
        await h.SendAsync("지난달 주문 건수");

        var request = Assert.Single(h.Runner.Requests);
        Assert.Equal(OrderArea.SqlFolder, request.Folder); // 기본 업무 SQL 위키 폴더에서 돈다
        Assert.Null(request.ReadDirectories); // 실행 폴더는 더하지 않는다
        Assert.Equal("/sql 지난달 주문 건수", request.Prompt.Split('\n')[0]);
        Assert.Contains("- 주문 (기본): " + OrderArea.SqlFolder + "\n", request.Prompt, StringComparison.Ordinal);
        Assert.Contains(WikiPrompt.PersonalOnlyPriority, request.Prompt, StringComparison.Ordinal); // 팀 위키가 없다: 기본 업무의 위키가 기준이다
        Assert.DoesNotContain(WikiPrompt.TeamPriority, request.Prompt, StringComparison.Ordinal);
        Assert.Equal([OrderAreaEntry, OrderAreaEntry], h.Consent.Asked);
    }
}
