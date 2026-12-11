using System.Runtime.CompilerServices;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Features.Localization;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;
using Oranda.Core.Settings;
using Oranda.Core.Text;

namespace Oranda.App.Tests.Features.Ai;

/// <summary>
/// 위키로 보내기(설계 2026-12-10-llm-wiki-connection §5·§6): 위키 칩이 켜지면 일반 대화 대신 위키 실행기로 가고, 답의 SQL 을 편집기 제안으로 넣는다.
/// 프롬프트(①·②), 가리는 대화의 편집기 문장 빼기, 쓰기 문장 확인, 여러 문장·SQL 없음, 되묻기 이어 가기, 확인 거절, 실행기 오류.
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

        public EditorSnapshot? GetActiveDocument() => HasDocument ? new EditorSnapshot(Guid.Empty, Text, Selection, Caret) : null;

        public SqlStatement? GetCurrentStatement() => HasDocument ? new(Text, new TextRange(0, Text.Length), StatementKind.Query) : null;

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

    private sealed class Harness
    {
        public RecordingDriver Driver { get; } = new();

        public FakeRunner Runner { get; } = new();

        public FakeConsent Consent { get; } = new();

        public FakeEditor Editor { get; } = new();

        public AiChatViewModel Chat { get; } = new();

        public AiSettings Settings { get; set; } = ClaudeCode(SkillWiki);

        public bool Mask { get; set; }

        public bool? SqlDocumentActive { get; set; } = true;

        public Guid? ConnectionId { get; set; } = ConnectionA;

        public bool WriteAnswer { get; set; }

        public List<string> WriteAsked { get; } = [];

        public List<AiImageSendNotice> TextConfirmed { get; } = [];

        public AiTuningFlow Flow { get; }

        public Harness()
        {
            Flow = new AiTuningFlow(
                Editor, Driver, Chat, (_, _, _) => { },
                maskRequired: _ => Mask,
                settings: () => Settings,
                generalContext: _ => Task.FromResult(new AiGeneralScope(Connection, Mask, ConnectionId, SqlDocumentActive, Dbms: Dbms.Tibero, Schema: "APP_USER")),
                confirmText: (notice, _) =>
                {
                    TextConfirmed.Add(notice);
                    return Task.FromResult(true);
                },
                wikiRunner: Runner,
                wikiConsent: Consent,
                confirmWrite: (message, _) =>
                {
                    WriteAsked.Add(message);
                    return Task.FromResult(WriteAnswer);
                });
            Chat.SettingsProvider = () => Settings;
            Flow.Attach();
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

        public IEnumerable<string> Texts => Chat.Entries.OfType<ChatAssistantEntry>().Select(e => e.Text);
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
    public async Task A_masking_connection_leaves_the_editor_sql_out_and_confirms_the_text()
    {
        var h = new Harness { Mask = true };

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
    public async Task A_query_answer_is_proposed_at_the_caret_and_never_run()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("근거: 반품.md\n```sql oranda\nSELECT plant, COUNT(*) FROM tb_return GROUP BY plant;\n```");

        await h.SendAsync("공장별 반품");

        var edit = Assert.Single(h.Editor.Edits);
        Assert.Equal(new TextRange(5, 0), edit.Range);
        Assert.Equal("SELECT plant, COUNT(*) FROM tb_return GROUP BY plant", edit.NewText);
        Assert.Equal(AiTuningFlow.WikiEditTitle, edit.Description);
        Assert.Contains(AiTuningFlow.WikiInsertedText, h.Texts);
        Assert.Empty(h.Driver.Requests);
    }

    [Fact]
    public async Task A_selection_is_replaced_and_a_rejected_preview_says_so()
    {
        var h = new Harness();
        h.Editor.Selection = new TextRange(2, 6);
        h.Editor.Accept = false;

        await h.SendAsync("공장별 반품");

        Assert.Equal(new TextRange(2, 6), Assert.Single(h.Editor.Edits).Range);
        Assert.Contains(AiTuningFlow.WikiNotInsertedText, h.Texts);
    }

    [Fact]
    public async Task A_write_answer_asks_before_inserting()
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer("```sql oranda\nDELETE FROM tb_sample WHERE id = 1\n```");

        await h.SendAsync("지워 줘");

        Assert.Equal([AiTuningFlow.WikiWriteConfirmText], h.WriteAsked);
        Assert.Empty(h.Editor.Edits);
        Assert.Contains(AiTuningFlow.WikiWriteDeclinedText, h.Texts);

        h.WriteAnswer = true;
        await h.SendAsync("다시 지워 줘");

        Assert.Equal(2, h.WriteAsked.Count);
        Assert.Equal("DELETE FROM tb_sample WHERE id = 1", Assert.Single(h.Editor.Edits).NewText);
    }

    [Theory]
    [InlineData("```sql oranda\nSELECT 1 FROM dual;\nSELECT 2 FROM dual;\n```", AiTuningFlow.WikiMultipleText)]
    [InlineData("위키에서 관련 테이블을 찾지 못했습니다.", AiTuningFlow.WikiNoSqlText)]
    public async Task Multiple_statements_or_no_sql_are_shown_without_inserting(string answer, string note)
    {
        var h = new Harness();
        h.Runner.Events = _ => FakeRunner.Answer(answer);

        await h.SendAsync("공장별 반품");

        Assert.Empty(h.Editor.Edits);
        Assert.Contains(note, h.Texts);
        Assert.Contains(h.Texts, t => t.Contains(answer, StringComparison.Ordinal)); // 답은 보인다
    }

    [Fact]
    public async Task No_sql_tab_keeps_the_sql_in_the_answer_and_says_so()
    {
        var h = new Harness();
        h.Editor.HasDocument = false;

        await h.SendAsync("공장별 반품");

        Assert.Empty(h.Editor.Edits);
        Assert.Contains(AiTuningFlow.WikiNoTabText, h.Texts);
        Assert.Contains(h.Texts, t => t.Contains("SELECT 1 FROM dual", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_question_back_resumes_the_wiki_session_with_the_raw_reply_once()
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
        Assert.Equal("지난달", h.Runner.Requests[1].Prompt); // 틀 없이 답 글 그대로
        Assert.Null(h.Runner.Requests[2].ResumeId); // SQL 을 받은 뒤에는 새로 시작한다
        Assert.StartsWith("/nl2sql 다른 질문", h.Runner.Requests[2].Prompt, StringComparison.Ordinal);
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

        Assert.Empty(h.Editor.Edits);
        Assert.Contains(h.Texts, t => t.StartsWith("오류:", StringComparison.Ordinal));
        Assert.Null(h.Chat.ResumeId);
    }

    [Fact]
    public void Every_new_wiki_text_has_an_english_entry()
    {
        string[] texts =
        [
            AiTuningFlow.WikiNotClaudeCodeText, AiTuningFlow.WikiUnavailableText, AiTuningFlow.WikiImagesText, AiTuningFlow.WikiSkillMissingText,
            AiTuningFlow.WikiConsentRefusedText, AiTuningFlow.WikiWriteConfirmText, AiTuningFlow.WikiEditTitle, AiTuningFlow.WikiInsertedText,
            AiTuningFlow.WikiNotInsertedText, AiTuningFlow.WikiWriteDeclinedText, AiTuningFlow.WikiMultipleText, AiTuningFlow.WikiNoSqlText,
            AiTuningFlow.WikiNoTabText, AiTuningFlow.WikiQuestionText,
        ];
        foreach (var text in texts)
        {
            Assert.True(LiteralTranslator.Table.ContainsKey(text), "literals-en 없음: " + text);
        }
    }
}
