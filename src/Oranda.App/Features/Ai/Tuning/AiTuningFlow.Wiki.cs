using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Extensibility;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Language.Ai.Wiki;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 위키로 보내기(설계 2026-12-10-llm-wiki-connection §5·§6·§8·§9): 입력칸의 위키 칩이 켜져 있고 보낼 곳이 Claude Code 이면 일반 대화 대신 이 길로 간다.
/// 위키 폴더에서 에이전트(<see cref="IWikiAgentRunner"/>)를 띄우고, 진행을 대화 창에 흘려 보이고, 답의 SQL 을 새 SQL 탭으로 연다(사용자 결정 2026-12-11).
/// 질문이 조회·실행을 바랐고(<see cref="WikiRunIntent"/>) 답이 조회 한 문장이면 그 탭에서 「문장 실행」 과 같은 길로 바로 실행한다.
/// 일반 대화의 드라이버·도구·이어받기 id(<see cref="AiChatViewModel.ResumeId"/>)는 쓰지 않는다: 위키 세션 id 는 이 흐름이 따로 기억한다.
/// 같은 대화·같은 접속·같은 위키(방식·스킬·index 파일까지)면 답을 받을 때마다 세션을 남겨 다음 보내기가 그 세션을 잇는다(설계 결정 13).
/// 프롬프트에는 지금 편집기 SQL 과 이 대화에서 위키가 마지막으로 연 탭(지금 글·바인드 값)을 싣고, 바인드 값만 바꾼 답은 그 탭에 넣는다.
/// </summary>
public sealed partial class AiTuningFlow
{
    /// <summary>위키 칩이 켜져 있지만 보낼 곳이 Claude Code 가 아닐 때(대화당 한 번).</summary>
    public const string WikiNotClaudeCodeText = "위키는 Claude Code 로만 실행할 수 있어 위키 없이 답합니다. 위키를 쓰려면 AI 모델을 Claude Code 로 바꾸세요.";

    /// <summary>위키 실행기나 확인 창이 없을 때.</summary>
    public const string WikiUnavailableText = "위키를 실행할 수 없어 보내지 않았습니다. 위키 칩을 끄면 위키 없이 답합니다.";

    /// <summary>위키로는 이미지를 보내지 않는다.</summary>
    public const string WikiImagesText = "위키로는 이미지를 보낼 수 없습니다. 이미지를 빼고 다시 보내세요.";

    /// <summary>스킬 방식인데 고른 스킬이 없을 때.</summary>
    public const string WikiSkillMissingText = "이 위키는 스킬 방식인데 고른 스킬이 없습니다. 위키 칩에서 방식을 다시 고르세요.";

    /// <summary>위키 확인을 받지 못했을 때.</summary>
    public const string WikiConsentRefusedText = "위키로 보내도 된다는 확인을 받지 못해 보내지 않았습니다.";

    /// <summary>조회 SQL 을 새 탭에 열었다(실행은 묻지 않았다: 대화 창의 「실행」 카드로 실행한다).</summary>
    public const string WikiOpenedText = "새 탭에 SQL 을 열었습니다. 실행하지 않았습니다(아래 「실행」 으로 실행할 수 있습니다).";

    /// <summary>새 탭에 열고 실행했다.</summary>
    public const string WikiRanText = "새 탭에 SQL 을 열고 실행했습니다.";

    /// <summary>새 탭에 열고 실행하려 했지만 실행이 멈췄다(취소·접속 안 됨·바인드 값 모자람·오류).</summary>
    public const string WikiRunStoppedText = "새 탭에 SQL 을 열었지만 실행하지 못했습니다(취소했거나 바인드 값이 모자라거나 실행할 수 없습니다). 그 탭의 메시지를 보세요.";

    /// <summary>실행을 바랐지만 접속이 없어 열기만 했다.</summary>
    public const string WikiNoConnectionText = "접속이 없어 새 탭에 열기만 했습니다(실행하지 않음). 탭의 접속을 정한 뒤 실행하세요.";

    /// <summary>쓰기 문장(DML 등)은 열기만 한다.</summary>
    public const string WikiWriteOpenedText = "쓰기 문장이라 새 탭에 열기만 했습니다(실행하지 않음).";

    /// <summary>DDL·PL/SQL 은 열기만 한다.</summary>
    public const string WikiDdlOpenedText = "DDL·PL/SQL 문장이라 새 탭에 열기만 했습니다(실행하지 않음).";

    /// <summary>문장이 여럿이면 열기만 한다.</summary>
    public const string WikiMultipleOpenedText = "문장이 여럿이라 새 탭에 열기만 했습니다(실행하지 않음).";

    /// <summary>답에 SQL 블록이 없다.</summary>
    public const string WikiNoSqlText = "답에 SQL 블록이 없어 새 탭을 열지 않았습니다.";

    /// <summary>새 SQL 탭을 열 수 없다(편집기가 없다).</summary>
    public const string WikiNoTabText = "SQL 탭을 열 수 없어 답에만 보입니다. 답의 SQL 을 복사해 쓰세요.";

    /// <summary>새 탭 제목으로 쓰는 질문 글의 최대 길이.</summary>
    public const int WikiTabTitleLength = 24;

    /// <summary>위키가 되물었다.</summary>
    public const string WikiQuestionText = "위키가 되물었습니다. 답을 보내면 같은 위키 세션에서 이어 갑니다.";

    private WikiSession? _wikiSession; // 이어 갈 위키 세션(설계 결정 13)
    private WikiLastTab? _wikiLastTab; // 이 대화에서 위키가 마지막으로 연 탭(세션이 끊겨도 남는다: 다음 프롬프트에 싣는다)
    private int? _wikiNoticeShown; // 「Claude Code 만」 안내를 보인 대화

    /// <summary>
    /// 이어 갈 위키 세션: 답을 받을 때마다 남긴다. 같은 대화·같은 위키(<see cref="SameWiki"/>: 방식·스킬·index 파일까지)·같은 접속·가림 상태
    /// (<c>Signature</c> 가 접속 id 를 담는다)일 때만 잇는다. 새 대화·접속·위키·방식이 바뀌거나 오류·시간 초과·위키를 끄면 버린다.
    /// </summary>
    /// <param name="AskedQuestion">마지막 답이 되물음이었으면 그 전까지의 질문(실행 의도·탭 제목에 쓴다). 아니면 null.</param>
    private sealed record WikiSession(AiWikiEntry Wiki, string SessionId, int Generation, string Signature, string? AskedQuestion);

    /// <summary>이 대화(<c>Generation</c>)·접속(<c>Signature</c>)에서 위키가 마지막으로 연 탭.</summary>
    private sealed record WikiLastTab(Guid TabId, string Title, int Generation, string Signature);

    /// <summary>준비를 마친 위키 한 차례.</summary>
    private sealed record WikiTurn(AiWikiEntry Wiki, WikiRunRequest Request, int Generation, string Signature, bool? SqlDocumentActive)
    {
        /// <summary>대화가 쓴 접속(새 탭을 이 접속으로 연다). 접속이 없으면 null.</summary>
        public Guid? ConnectionId { get; init; }

        /// <summary>되물음에 답하는 차례면 되물음 전까지의 질문. 아니면 null.</summary>
        public string? AskedQuestion { get; init; }

        /// <summary>이 차례에 쓸 수 있는 직전 위키 탭(같은 대화·접속). 없으면 null.</summary>
        public WikiLastTab? LastTab { get; init; }

        /// <summary>프롬프트에 SQL 을 실은 편집기 탭의 제목(새 탭을 열면 「그 탭은 그대로 두었다」 고 알린다). 없으면 null.</summary>
        public string? BasedOn { get; init; }
    }

    /// <summary>프롬프트에 실을 편집기 SQL(<see cref="WikiEditorSqlFor"/>).</summary>
    private readonly record struct WikiEditorSql(string? EditorSql, bool Whole, WikiPromptTab? LastTab, string? BasedOn);

    /// <summary>위키 실행의 사건에서 이 흐름이 따로 받아 두는 값(세션 id·답 전체 글).</summary>
    private sealed class WikiCapture
    {
        public string? SessionId { get; set; }

        public StringBuilder Streamed { get; } = new();

        public string? Final { get; set; }
    }

    /// <summary>
    /// 이 접속(<paramref name="connectionId"/>, null = 접속 없음)에서 위키로 보낼지: 그 접속에 켠 위키가 있고 보낼 곳(일반 대화 등급)이 Claude Code 일 때 그 위키.
    /// 위키가 켜져 있어도 Claude Code 가 아니면 대화당 한 번 안내하고 null(일반 대화로 간다). 설정을 모르면 null.
    /// </summary>
    private AiWikiEntry? ActiveWiki(Guid? connectionId)
    {
        if (settings?.Invoke() is not { } current || current.Wiki.ActiveFor(connectionId) is not { } wiki)
        {
            return null;
        }

        if (AiActiveProfile.Find(current, AiCommandTiers.General).Kind == AiActiveKind.ClaudeCode)
        {
            return wiki;
        }

        if (_wikiNoticeShown != chat.ConversationGeneration)
        {
            _wikiNoticeShown = chat.ConversationGeneration;
            chat.AddAssistantText(WikiNotClaudeCodeText);
        }

        return null;
    }

    /// <summary>같은 위키인가(확인 지문은 확인 창이 새로 적을 수 있어 보지 않는다).</summary>
    private static bool SameWiki(AiWikiEntry a, AiWikiEntry b) => a with { ConsentHash = null } == b with { ConsentHash = null };

    /// <summary>
    /// 위키로 보낸다. 접속 정보를 읽어 그 접속에 켠 위키가 없으면(또는 Claude Code 가 아니면) 아무것도 하지 않고 false 를 돌려준다(일반 대화로 간다).
    /// 위키 쪽에서 처리했으면(보냄·거절·되돌림) true.
    /// </summary>
    private async Task<bool> WikiFollowUpAsync(ChatFollowUp followUp, CancellationToken ct)
    {
        if (_preparing)
        {
            chat.AddAssistantText("앞서 보낸 글을 준비하는 중입니다. 끝난 뒤 다시 보내세요.");
            chat.RestoreFollowUp(followUp);
            return true;
        }

        if (IsRunning)
        {
            chat.RestoreFollowUp(followUp);
            return true;
        }

        WikiTurn? turn;
        _preparing = true;
        chat.IsBusy = true; // 준비하는 동안(확인 창) 새 대화로 바뀌지 않게
        try
        {
            try
            {
                var generation = chat.ConversationGeneration;
                var scope = generalContext is null ? new AiGeneralScope(null, false) : await generalContext(ct).ConfigureAwait(true);
                if (generation != chat.ConversationGeneration)
                {
                    turn = null; // 읽는 사이 대화가 바뀌었다
                }
                else if (ActiveWiki(scope.ConnectionId) is not { } wiki)
                {
                    return false; // 이 접속에는 위키가 없다: 일반 대화로
                }
                else
                {
                    _command = null; // 튜닝 없이 보내는 대화다: 앞 명령 대화의 종류가 남지 않게
                    turn = await PrepareWikiAsync(followUp, wiki, scope, generation, ct).ConfigureAwait(true);
                }
            }
            catch
            {
                chat.RestoreFollowUp(followUp);
                throw;
            }
            finally
            {
                _preparing = false;
            }

            if (turn is null)
            {
                chat.RestoreFollowUp(followUp);
                return true;
            }

            await RunWikiAsync(turn, followUp, ct).ConfigureAwait(true);
            return true;
        }
        finally
        {
            chat.IsBusy = false;
        }
    }

    /// <summary>
    /// 위키 한 차례를 보내도 되는지 확인하고 요청을 만든다. 보내면 안 되면 사유를 남기고 null.
    /// 가리는 대화(운영·가림 설정, 접속을 알 수 없음)에서는 편집기 문장을 넣지 않는다(설계 결정 1). 같은 대화·접속·위키의 다음 보내기는 앞 세션을 이어 이어 묻기 틀로 보낸다(설계 결정 13).
    /// </summary>
    private async Task<WikiTurn?> PrepareWikiAsync(ChatFollowUp followUp, AiWikiEntry wiki, AiGeneralScope scope, int generation, CancellationToken ct)
    {
        if (followUp.Images.Count > 0)
        {
            chat.AddAssistantText(WikiImagesText);
            return null;
        }

        if (string.IsNullOrWhiteSpace(followUp.Text))
        {
            return null;
        }

        if (wikiRunner is null || wikiConsent is null)
        {
            chat.AddAssistantText(WikiUnavailableText);
            return null;
        }

        if (wiki.Mode == WikiMode.Skill && string.IsNullOrWhiteSpace(wiki.SkillName))
        {
            chat.AddAssistantText(WikiSkillMissingText);
            return null;
        }

        var signature = SignatureOf(scope);
        var masking = scope.Masking || scope.UnsafeBinding || generalContext is null; // 알 수 없으면 가리는 대화로(닫힌 쪽)

        // 입력한 글은 가려지지 않고 나간다: 가리는 대화면 일반 대화와 같은 확인을 대화당 한 번 받는다.
        var context = scope.Context ?? new AiContext(null, null, AiAccessLevel.Off);
        if (scope.Masking && !await ConfirmTextAsync(context, CurrentTarget(AiCommandTiers.General), signature, generation, ct).ConfigureAwait(true))
        {
            return null;
        }

        if (!await wikiConsent.EnsureConsentAsync(wiki, ct).ConfigureAwait(true))
        {
            chat.AddAssistantText(WikiConsentRefusedText);
            return null;
        }

        // 확인을 기다리는 사이 대화·위키·보낼 곳이 바뀌었으면 보내지 않는다(확인한 위키와 다른 곳으로 나가지 않게).
        // 같은 위키(id)면 확인 중에 고친 항목(다시 고른 방식·스킬·index 파일)을 다시 읽어 쓴다.
        if (generation != chat.ConversationGeneration || IsRunning || ActiveWiki(scope.ConnectionId) is not { } now || now.Id != wiki.Id)
        {
            return null;
        }

        wiki = now;
        if (wiki.Mode == WikiMode.Skill && string.IsNullOrWhiteSpace(wiki.SkillName))
        {
            chat.AddAssistantText(WikiSkillMissingText);
            return null;
        }

        // 같은 대화·위키·접속이면 앞 세션을 잇는다(설계 결정 13): 스킬 호출·위키 읽기 절차는 세션에 있으므로 이어 묻기 틀(글 + Oranda 정보)만 보낸다.
        // 되물음에 답할 때도 같은 틀이다(사용자 결정 2026-12-11: 위키는 보낼 때마다 지금 편집기 SQL 을 본다).
        var session = _wikiSession is { } kept && SameWiki(kept.Wiki, wiki) && kept.Generation == generation && kept.Signature == signature ? kept : null;
        if (session is null)
        {
            _wikiSession = null;
        }

        var lastTab = _wikiLastTab is { } last && last.Generation == generation && last.Signature == signature ? last : null;
        var sent = WikiEditorSqlFor(scope, masking, lastTab);
        var input = new WikiPromptInput(
            wiki.Mode, wiki.SkillName, followUp.Text, scope.Dbms?.ToString(), scope.Schema, sent.EditorSql, IndexPath: wiki.IndexPath, EditorWholeDocument: sent.Whole, LastWikiTab: sent.LastTab);
        var prompt = session is null ? WikiPrompt.Build(input) : WikiPrompt.BuildFollowUp(input);

        var seconds = settings?.Invoke()?.Wiki.TimeoutSeconds is int configured and > 0 ? configured : AiWikiSettings.DefaultTimeoutSeconds;
        var request = new WikiRunRequest(wiki.Folder, wiki.Mode, prompt, session?.SessionId, TimeSpan.FromSeconds(seconds), wiki.Agent);
        return new WikiTurn(wiki, request, generation, signature, scope.SqlDocumentActive)
        {
            ConnectionId = scope.ConnectionId,
            AskedQuestion = session?.AskedQuestion,
            LastTab = lastTab,
            BasedOn = sent.BasedOn,
        };
    }

    /// <summary>
    /// 프롬프트에 실을 편집기 SQL(설계 결정 1·13). 가리는 대화(가림·접속을 알 수 없음·닫힌 접속에 묶인 탭)면 아무것도 싣지 않는다.
    /// <list type="bullet">
    /// <item>직전 위키 탭: 이 대화에서 위키가 연 탭이 아직 열려 있고 그 탭의 접속이 지금 접속과 같으면 지금 글과 값을 정한 바인드.</item>
    /// <item>지금 편집기: 활성 문서가 이 접속의 SQL 탭이면 캐럿의 문장, 캐럿에 문장이 없으면 글 전체(「문서 전체」). 활성 탭이 직전 위키 탭이면 한 번만 싣는다.</item>
    /// </list>
    /// 빠뜨린 까닭은 추적 기록에 남긴다(SQL 글은 남기지 않는다): 다음 제보에서 어느 관문이 막았는지 보게.
    /// </summary>
    private WikiEditorSql WikiEditorSqlFor(AiGeneralScope scope, bool masking, WikiLastTab? lastTab)
    {
        if (masking)
        {
            TraceWikiSql(scope.UnsafeBinding ? "unsafe-binding" : scope.Masking ? "masking" : "no-scope");
            return default;
        }

        WikiPromptTab? tab = null;
        if (lastTab is not null)
        {
            if (wikiTabs?.Snapshot(lastTab.TabId) is not { } snapshot)
            {
                TraceWikiSql("last-wiki-tab-closed");
            }
            else if (snapshot.ConnectionProfileId != scope.ConnectionId)
            {
                TraceWikiSql("last-wiki-tab-connection-mismatch");
            }
            else
            {
                tab = new WikiPromptTab(snapshot.Title, snapshot.Text, snapshot.Binds);
            }
        }

        var document = editor.GetActiveDocument();
        string? reason = null;
        string? sql = null;
        var whole = false;
        if (scope.SqlDocumentActive != true)
        {
            reason = scope.SqlDocumentActive is null ? "sql-document-unknown" : "other-document";
        }
        else if (document is null)
        {
            reason = "no-document";
        }
        else if (document.ConnectionProfileId is { } tabConnection && tabConnection != scope.ConnectionId)
        {
            reason = "connection-mismatch";
        }
        else if (tab is not null && lastTab is not null && document.TabId == lastTab.TabId)
        {
            tab = tab with { IsEditor = true }; // 활성 탭이 직전 위키 탭: 한 번만 싣는다
        }
        else if (editor.GetCurrentStatement() is { } statement && !string.IsNullOrWhiteSpace(statement.Text))
        {
            sql = statement.Text;
        }
        else if (!string.IsNullOrWhiteSpace(document.Text))
        {
            sql = document.Text; // 캐럿에 문장이 없다(주석 안·빈 줄): 글 전체
            whole = true;
            reason = "no-statement-whole-document";
        }
        else
        {
            reason = "empty-document";
        }

        if (reason is not null)
        {
            TraceWikiSql(reason);
        }

        return new WikiEditorSql(sql, whole, tab, sql is not null ? (document?.Title is { Length: > 0 } title ? title : "SQL") : tab?.Title);
    }

    /// <summary>위키 프롬프트의 편집기 SQL 판단을 추적 기록(<c>logs/oranda-*.log</c>)에 남긴다(SQL 글 없이 까닭만).</summary>
    private static void TraceWikiSql(string reason) => System.Diagnostics.Trace.TraceInformation("[wiki] editor SQL: {0}", reason);

    private async Task RunWikiAsync(WikiTurn turn, ChatFollowUp followUp, CancellationToken ct)
    {
        if (turn.Generation != chat.ConversationGeneration)
        {
            chat.RestoreFollowUp(followUp);
            return;
        }

        // 되물음에 답한 차례면 처음 질문까지 함께 본다(「반품 조회해줘」 → 「기간은?」 → 「지난달」 도 실행을 바란 것이다).
        var question = turn.AskedQuestion is { } asked ? asked + "\n" + followUp.Text : followUp.Text;
        chat.BeginTurn(followUp.Text);
        chat.Apply(new AiModelChosen(WikiHeader(turn.Wiki), AiTier.Main)); // 차례 머리에 작게: 어느 위키·방식으로 찾는지(글 조각이 이 줄에 붙지 않게 답 줄과 따로)

        var capture = new WikiCapture();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = cts;
        try
        {
            var events = chat.ProblemLog.Watch(wikiRunner!.RunAsync(turn.Request, cts.Token), question, turn.Wiki, turn.Request, turn.Signature.EndsWith("|mask", StringComparison.Ordinal), cts.Token); // 문제 보고서 기록
            await chat.RunAsync(Relay(events, capture, cts.Token), cts.Token).ConfigureAwait(true);
        }
        finally
        {
            _running = null;
        }

        if (capture.Final is not { } answer || turn.Generation != chat.ConversationGeneration)
        {
            _wikiSession = null; // 오류·시간 초과·멈춤·대화 바뀜: 세션을 잇지 않는다(다음 보내기는 새 세션)
            return;
        }

        var result = WikiAnswer.Read(answer);
        _wikiSession = capture.SessionId is { Length: > 0 } session
            ? new WikiSession(turn.Wiki, session, turn.Generation, turn.Signature, result.Kind == WikiAnswerKind.Question ? question : null)
            : null;
        await ApplyWikiAnswerAsync(result, turn, question, ct).ConfigureAwait(true);
        chat.ProblemLog.FinishWiki(result.Kind.ToString()); // 문제 보고서 기록: 답 종류와 Oranda 가 한 일
    }

    /// <summary>차례 머리 한 줄: 「위키 「이름」 · ① /스킬 로 찾는 중…」.</summary>
    private static string WikiHeader(AiWikiEntry wiki) =>
        "위키 「" + wiki.Name + "」 · " + (wiki.Mode == WikiMode.Skill ? "① /" + (wiki.SkillName ?? string.Empty).Trim().TrimStart('/') : "② " + (wiki.IndexPath ?? "index.md")) + " 로 찾는 중…";

    /// <summary>
    /// 실행기의 사건을 대화 창에 넘기면서 세션 id 와 답 전체 글을 따로 받아 둔다. 세션 id 는 대화 창에 넘기지 않는다:
    /// 대화 창의 이어받기 id 는 일반 대화의 것이라, 위키 세션이 들어가면 칩을 끈 뒤 일반 대화가 위키 세션을 이어 받는다.
    /// </summary>
    private static async IAsyncEnumerable<AiEvent> Relay(IAsyncEnumerable<AiEvent> events, WikiCapture capture, [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var e in events.WithCancellation(ct).ConfigureAwait(true))
        {
            switch (e)
            {
                case AiStarted started:
                    capture.SessionId = started.ResumeId ?? capture.SessionId;
                    yield return new AiStarted(null);
                    break;
                case AiTextDelta delta:
                    capture.Streamed.Append(delta.Text);
                    yield return e;
                    break;
                case AiFinal final:
                    capture.SessionId = final.ResumeId ?? capture.SessionId;
                    capture.Final = string.IsNullOrEmpty(final.Text) ? capture.Streamed.ToString() : final.Text;
                    yield return final with { ResumeId = null };
                    break;
                default:
                    yield return e;
                    break;
            }
        }
    }

    /// <summary>
    /// 답을 반영한다(사용자 결정 2026-12-11): SQL 이 있으면 대화가 쓴 접속으로 새 SQL 탭을 열어 바로 넣는다(차이 미리보기·확인 없음).
    /// 조회 한 문장이고 질문이 실행을 바랐으면 그 탭에서 실행하고, 그 밖의 조회는 「실행」 카드를 남긴다. 쓰기·여러 문장은 열기만 한다(실행하지 않는다).
    /// </summary>
    private async Task ApplyWikiAnswerAsync(WikiAnswerResult result, WikiTurn turn, string question, CancellationToken ct)
    {
        switch (result.Kind)
        {
            case WikiAnswerKind.Query or WikiAnswerKind.Write when SameAsLastTab(result, turn) is { } same:
                // 직전 위키 탭과 같은 SQL: 새 탭을 열지 않고 그 탭의 바인드만 바꾼다(설계 결정 13).
                if (result.Binds.Count == 0)
                {
                    chat.AddAssistantText(WikiChatText.F(WikiChatText.LastTabSameSql, same.Title));
                }
                else
                {
                    await ApplyWikiBindsToLastTabAsync(result.Binds, turn, question, ct).ConfigureAwait(true);
                }

                break;
            case WikiAnswerKind.Query:
            case WikiAnswerKind.Write:
            case WikiAnswerKind.MultipleStatements:
                await OpenWikiSqlAsync(result, turn, question, ct).ConfigureAwait(true);
                break;
            case WikiAnswerKind.BindsOnly:
                await ApplyWikiBindsToLastTabAsync(result.Binds, turn, question, ct).ConfigureAwait(true);
                break;
            case WikiAnswerKind.Question:
                chat.AddAssistantText(WikiQuestionText);
                break;
            default:
                chat.AddAssistantText(WikiNoSqlText);
                break;
        }
    }

    /// <summary>
    /// 답의 SQL 이 직전 위키 탭의 지금 글과 같은 문장이면 그 탭. 아니면(탭이 없거나 닫힘) null.
    /// 맨 앞 출처 주석·공백·끝 표지 차이는 보지 않는다(위키가 같은 SQL 에 출처 주석만 달리 써 보내도 새 탭을 열지 않게).
    /// </summary>
    private WikiLastTab? SameAsLastTab(WikiAnswerResult result, WikiTurn turn) =>
        turn.LastTab is { } last && result.Sql is { } sql && wikiTabs?.Snapshot(last.TabId) is { } snapshot
        && string.Equals(SqlShape(sql), SqlShape(snapshot.Text), StringComparison.Ordinal) ? last : null;

    /// <summary>
    /// 견줄 모양: 한 문장이면 그 문장 글(문장 나누기가 앞 주석·끝 <c>;</c>·<c>/</c> 를 뗀다, 힌트 주석은 남는다), 아니면 글 전체. 공백은 하나로.
    /// </summary>
    private static string SqlShape(string sql)
    {
        var statements = StatementSplitter.Split(sql, SplitOptions.Default).Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList();
        var text = statements.Count == 1 ? statements[0].Text : sql;
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).TrimEnd(' ', ';', '/');
    }

    /// <summary>
    /// 바인드 값만 온 답(또는 같은 SQL)을 직전 위키 탭의 「바인드 변수」 목록에 넣는다(설계 결정 13). 새 탭은 열지 않는다.
    /// 그 탭이 조회 한 문장이고 질문이 실행을 바랐고 접속이 있으면 그 탭을 실행한다(새 탭 실행과 같은 길). 탭이 없거나 닫혔으면 그렇다고 알리고 값만 보인다.
    /// </summary>
    private async Task ApplyWikiBindsToLastTabAsync(IReadOnlyDictionary<string, string> binds, WikiTurn turn, string question, CancellationToken ct)
    {
        var given = string.Join(", ", binds.Select(b => b.Key + "=" + b.Value));
        if (turn.LastTab is not { } last || wikiTabs is not { } tabs)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.NoLastTab, given));
            return;
        }

        if (tabs.SetBinds(last.TabId, binds) is not { } applied)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.LastTabClosed, last.Title, given));
            return;
        }

        if (applied.Count == 0)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.LastTabNoMatchingBinds, last.Title, given));
            return;
        }

        chat.AddAssistantText(WikiChatText.F(WikiChatText.LastTabBindsChanged, last.Title, string.Join(", ", applied.Select(b => b.Key + "=" + b.Value))));
        if (tabs.Snapshot(last.TabId) is not { } snapshot || !IsSingleQuery(snapshot.Text))
        {
            return; // 쓰기·여러 문장은 실행하지 않는다
        }

        if (!WikiRunIntent.AsksToRun(question) || turn.ConnectionId is null)
        {
            chat.AddCard(RunCard(tabs, last.TabId, last.Title));
            return;
        }

        var ran = await tabs.RunAsync(last.TabId, ct).ConfigureAwait(true);
        chat.AddAssistantText(WikiChatText.F(ran ? WikiChatText.LastTabRan : WikiChatText.LastTabRunStopped, last.Title));
        if (!ran)
        {
            chat.AddCard(RunCard(tabs, last.TabId, last.Title));
        }
    }

    /// <summary>글이 조회 한 문장인가(위키 흐름이 스스로 실행해도 되는 것).</summary>
    private static bool IsSingleQuery(string text) =>
        StatementSplitter.Split(text, SplitOptions.Default).Where(s => !string.IsNullOrWhiteSpace(s.Text)).ToList() is [{ Kind: StatementKind.Query }];

    /// <summary>
    /// 새 SQL 탭(활성)에 답의 SQL 을 넣고 답이 준 바인드 값을 그 탭의 「바인드 변수」 목록에 넣는다(SQL 의 바인드 변수는 그대로 둔다).
    /// 실행은 조회 한 문장·실행을 바란 질문·접속이 있을 때만, 사용자가 「문장 실행」 을 누른 것과 같은 길로 한다(바인드 확인·운영 안전장치를 건너뛰지 않는다).
    /// </summary>
    private async Task OpenWikiSqlAsync(WikiAnswerResult result, WikiTurn turn, string question, CancellationToken ct)
    {
        var title = WikiTabTitle(question);
        if (wikiTabs is not { } tabs || tabs.Open(title, result.Sql!, turn.ConnectionId, result.Binds) is not { } tabId)
        {
            chat.AddAssistantText(WikiNoTabText);
            return;
        }

        _wikiLastTab = new WikiLastTab(tabId, title, turn.Generation, turn.Signature);
        if (turn.BasedOn is { } basedOn)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.BasedOn, basedOn)); // 프롬프트에 실은 편집기 탭은 덮어쓰지 않았다
        }

        if (result.Kind != WikiAnswerKind.Query)
        {
            chat.AddAssistantText(result.Kind switch
            {
                WikiAnswerKind.Write when result.StatementKind is StatementKind.Ddl or StatementKind.PlSql => WikiDdlOpenedText,
                WikiAnswerKind.Write => WikiWriteOpenedText,
                _ => WikiMultipleOpenedText,
            });
            AddWikiBindNotes(result);
            return;
        }

        var asks = WikiRunIntent.AsksToRun(question);
        if (!asks || turn.ConnectionId is null)
        {
            chat.AddAssistantText(asks ? WikiNoConnectionText : WikiOpenedText); // 접속 없는 탭은 스스로 실행하지 않는다(접속 고르기 창이 저절로 뜨지 않게)
            AddWikiBindNotes(result);
            chat.AddCard(RunCard(tabs, tabId, title));
            return;
        }

        var ran = await tabs.RunAsync(tabId, ct).ConfigureAwait(true);
        chat.AddAssistantText(ran ? WikiRanText : WikiRunStoppedText);
        AddWikiBindNotes(result);
        if (!ran)
        {
            chat.AddCard(RunCard(tabs, tabId, title)); // 값을 넣거나 접속한 뒤 한 번에 다시 실행하게
        }
    }

    /// <summary>「실행」 카드: 누를 때 탭이 아직 있으면 실행한다(닫혔으면 null).</summary>
    private static WikiSqlRunCard RunCard(IWikiSqlTabs tabs, Guid tabId, string title) =>
        new(title, async token => await tabs.RunAsync(tabId, token).ConfigureAwait(true) ? true : tabs.IsOpen(tabId) ? false : null);

    /// <summary>답이 준 바인드 값과 값을 받지 못한 바인드 이름을 한 줄씩 남긴다(없으면 남기지 않는다).</summary>
    private void AddWikiBindNotes(WikiAnswerResult result)
    {
        if (result.Binds.Count > 0)
        {
            var used = result.BindNames.Where(result.Binds.ContainsKey).Select(n => n + "=" + result.Binds[n]);
            chat.AddAssistantText(WikiChatText.F(WikiChatText.BindsUsed, string.Join(", ", used)));
        }

        if (result.MissingBinds.Count > 0)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.BindsMissing, string.Join(", ", result.MissingBinds)));
        }
    }

    /// <summary>새 탭 제목: 질문의 첫 줄(공백을 하나로)을 <see cref="WikiTabTitleLength"/> 자까지. 비면 「SQL」.</summary>
    internal static string WikiTabTitle(string question)
    {
        var line = (question ?? string.Empty).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;
        line = string.Join(' ', line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length == 0 ? "SQL" : line.Length <= WikiTabTitleLength ? line : line[..WikiTabTitleLength].TrimEnd() + "…";
    }
}
