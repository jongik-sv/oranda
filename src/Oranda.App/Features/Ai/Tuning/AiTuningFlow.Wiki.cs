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
using Oranda.Language.Ai.Wiki;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 위키로 보내기(설계 2026-12-10-llm-wiki-connection §5·§6·§8·§9): 입력칸의 위키 칩이 켜져 있고 보낼 곳이 Claude Code 이면 일반 대화 대신 이 길로 간다.
/// 위키 폴더에서 에이전트(<see cref="IWikiAgentRunner"/>)를 띄우고, 진행을 대화 창에 흘려 보이고, 답의 SQL 을 새 SQL 탭으로 연다(사용자 결정 2026-12-11).
/// 질문이 조회·실행을 바랐고(<see cref="WikiRunIntent"/>) 답이 조회 한 문장이면 그 탭에서 「문장 실행」 과 같은 길로 바로 실행한다.
/// 일반 대화의 드라이버·도구·이어받기 id(<see cref="AiChatViewModel.ResumeId"/>)는 쓰지 않는다: 위키 세션 id 는 이 흐름이 따로 기억해 되묻기에 답할 때만 쓴다.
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

    /// <summary>쓰기 문장은 열기만 한다.</summary>
    public const string WikiWriteOpenedText = "쓰기 문장이라 새 탭에 열기만 했습니다(실행하지 않음).";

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

    private (AiWikiEntry Wiki, string SessionId, int Generation, string Signature, string Question)? _wikiResume; // 위키가 되물은 세션(같은 대화·같은 위키·같은 접속·가림 상태일 때만 이어 간다: Signature 가 접속 id 를 담는다). Question = 되물음 전까지의 질문(실행 의도·탭 제목)
    private int? _wikiNoticeShown; // 「Claude Code 만」 안내를 보인 대화

    /// <summary>준비를 마친 위키 한 차례.</summary>
    private sealed record WikiTurn(AiWikiEntry Wiki, WikiRunRequest Request, int Generation, string Signature, bool? SqlDocumentActive)
    {
        /// <summary>대화가 쓴 접속(새 탭을 이 접속으로 연다). 접속이 없으면 null.</summary>
        public Guid? ConnectionId { get; init; }
    }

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
    /// 가리는 대화(운영·가림 설정, 접속을 알 수 없음)에서는 편집기 문장을 넣지 않는다(설계 결정 1). 위키가 되물은 뒤의 답은 같은 세션으로 이어 보내고 글을 그대로 보낸다.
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

        string prompt;
        string? resumeId = null;
        if (_wikiResume is { } resume && SameWiki(resume.Wiki, wiki) && resume.Generation == generation && resume.Signature == signature)
        {
            resumeId = resume.SessionId;
            prompt = followUp.Text; // 되물음에 대한 답: 틀 없이 사용자가 쓴 글 그대로
        }
        else
        {
            _wikiResume = null;
            string? editorSql = null;
            if (!masking && AiStatementScope.Resolve(editor, scope.SqlDocumentActive, scope.ConnectionId) is (AiStatementSource.Found, { } statement))
            {
                editorSql = statement.Text;
            }

            prompt = WikiPrompt.Build(new WikiPromptInput(wiki.Mode, wiki.SkillName, followUp.Text, scope.Dbms?.ToString(), scope.Schema, editorSql, IndexPath: wiki.IndexPath));
        }

        var seconds = settings?.Invoke()?.Wiki.TimeoutSeconds is int configured and > 0 ? configured : AiWikiSettings.DefaultTimeoutSeconds;
        var request = new WikiRunRequest(wiki.Folder, wiki.Mode, prompt, resumeId, TimeSpan.FromSeconds(seconds), wiki.Agent);
        return new WikiTurn(wiki, request, generation, signature, scope.SqlDocumentActive) { ConnectionId = scope.ConnectionId };
    }

    private async Task RunWikiAsync(WikiTurn turn, ChatFollowUp followUp, CancellationToken ct)
    {
        if (turn.Generation != chat.ConversationGeneration)
        {
            chat.RestoreFollowUp(followUp);
            return;
        }

        // 되물음에 답한 차례면 처음 질문까지 함께 본다(「반품 조회해줘」 → 「기간은?」 → 「지난달」 도 실행을 바란 것이다).
        var question = turn.Request.ResumeId is not null && _wikiResume is { } asked ? asked.Question + "\n" + followUp.Text : followUp.Text;
        chat.BeginTurn(followUp.Text);
        chat.Apply(new AiModelChosen(WikiHeader(turn.Wiki), AiTier.Main)); // 차례 머리에 작게: 어느 위키·방식으로 찾는지(글 조각이 이 줄에 붙지 않게 답 줄과 따로)

        var capture = new WikiCapture();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = cts;
        try
        {
            await chat.RunAsync(Relay(wikiRunner!.RunAsync(turn.Request, cts.Token), capture, cts.Token), cts.Token).ConfigureAwait(true);
        }
        finally
        {
            _running = null;
        }

        if (capture.Final is not { } answer || turn.Generation != chat.ConversationGeneration)
        {
            _wikiResume = null; // 오류·멈춤·대화 바뀜: 되묻기를 이어 가지 않는다
            return;
        }

        var result = WikiAnswer.Read(answer);
        _wikiResume = result.Kind == WikiAnswerKind.Question && capture.SessionId is { Length: > 0 } session
            ? (turn.Wiki, session, turn.Generation, turn.Signature, question)
            : null;
        await ApplyWikiAnswerAsync(result, turn, question, ct).ConfigureAwait(true);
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
            case WikiAnswerKind.Query:
            case WikiAnswerKind.Write:
            case WikiAnswerKind.MultipleStatements:
                await OpenWikiSqlAsync(result, turn, question, ct).ConfigureAwait(true);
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

        if (result.Kind != WikiAnswerKind.Query)
        {
            chat.AddAssistantText(result.Kind == WikiAnswerKind.Write ? WikiWriteOpenedText : WikiMultipleOpenedText);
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
