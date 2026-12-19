using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Wiki;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Wiki;
using Oranda.Language.Ai.Wiki;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>위키 한 차례 실행: 에이전트 진행을 대화 창에 흘리고, 답의 가린 값을 되돌리고, 실패를 진단 카드로 보인다.</summary>
public sealed partial class AiTuningFlow
{
    private async Task RunWikiAsync(WikiTurn turn, ChatFollowUp followUp, CancellationToken ct)
    {
        if (turn.Generation != chat.ConversationGeneration)
        {
            chat.RestoreFollowUp(followUp);
            return;
        }

        // 되물음에 답한 차례면 처음 질문까지 함께 본다(「반품 조회해줘」 → 「기간은?」 → 「지난달」 도 실행을 바란 것이다).
        var said = WikiQuestionOf(followUp); // 이미지·파일만 보낸 차례는 대신 쓰는 질문
        var question = turn.AskedQuestion is { } asked ? asked + "\n" + said : said;
        chat.BeginTurn(followUp.DisplayText, followUp.Images, followUp.Files);
        chat.Apply(new AiModelChosen(WikiHeader(turn.Wiki), AiTier.Main)); // 차례 머리에 작게: 어느 위키·방식으로 찾는지(글 조각이 이 줄에 붙지 않게 답 줄과 따로)

        var capture = new WikiCapture();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _running = cts;
        AgentSession? appSession = null;
        try
        {
            // 앱 도구(설계 2026-12-18 wiki-app-tools §B): 일반 대화의 「끔」 범위와 같은 실행 범위를 이 차례에만 만든다(DB 도구 없음, 앱 도구만).
            // 실행기는 다리·orandactl 이 있을 때만 붙인다. 앱 도구가 만든 카드는 이 실행 동안만 이 대화에 받는다(대화가 바뀌었으면 늦은 카드를 받지 않는다).
            appSession = OffSession(turn.Context ?? new AiContext(null, null, AiAccessLevel.Off), assistant: true);
            using var cards = assistantCards?.Attach(appSession.RunId, chat.AddCard, () => turn.Generation == chat.ConversationGeneration);
            var request = turn.Request with { AppSession = appSession };
            var events = chat.ProblemLog.Watch(wikiRunner!.RunAsync(request, cts.Token), question, turn.Wiki, request, turn.Vault is not null || turn.Signature.EndsWith("|mask", StringComparison.Ordinal), cts.Token); // 문제 보고서 기록(가린 차례: 값 가림)
            chat.DisplayVault = turn.Vault; // 위키 답 글도 이 세션의 사전이 발급한 자리표시만 되돌려 보인다(화면·복사 전용)
            await chat.RunAsync(Relay(events, capture, turn.Request.Timeout, cts.Token), cts.Token).ConfigureAwait(true);
        }
        finally
        {
            _running = null;
            chat.DisplayVault = null;
            chat.ProblemLog.LastChildPath = (wikiRunner as IWikiRunEnvironment)?.LastChildPath ?? chat.ProblemLog.LastChildPath; // 문제 보고서 「실행 환경」 용
            appSession?.Revoke();
        }

        if (capture.Final is not { } answer || turn.Generation != chat.ConversationGeneration)
        {
            _wikiSession = null; // 오류·시간 초과·멈춤·대화 바뀜: 세션을 잇지 않는다(다음 보내기는 새 세션)
            if (capture.Error is { } error && turn.Generation == chat.ConversationGeneration)
            {
                // 오류·시간 초과: 무엇이 왜 실패했는지 진단 카드로 알린다(사용자 요청 2026-12-11). 멈춤(취소)은 오류가 없어 카드를 남기지 않는다.
                // 시간 초과면 카드에 「시간 늘려 다시 보내기」 를 단다(사용자 제보 2026-12-11): 제한을 두 배로 저장하고 같은 질문·첨부를 새 세션으로 다시 보낸다.
                // 되물음에 답하던 차례면 새 세션에는 앞 질문이 없으므로 처음 질문까지 이은 글로 보낸다.
                Func<Task<bool>>? retry = null;
                if (error.Code == WikiTimeoutCode)
                {
                    var again = turn.AskedQuestion is null ? followUp : followUp with { Text = question };
                    var limit = (int)Math.Round(turn.Request.Timeout.TotalSeconds);
                    retry = () => chat.RetryWikiAfterTimeoutAsync(again, limit);
                }

                AddWikiDiagnosis(WikiDiagnosisFor(capture, null, error, turn, retry));
            }

            return;
        }

        // 가린 대화: SQL 블록의 자리표시를 나누기 전에 되돌린다(자리표시는 바인드처럼 읽힌다). 바인드 블록의 값은 질문에서 온 값이라 그대로 둔다.
        var restore = new WikiRestore();
        var result = WithFilledSources(WikiAnswer.Read(answer, turn.Vault is { } vault ? sql => RestoreWikiSql(sql, vault, restore) : null), capture, turn);
        _wikiSession = capture.SessionId is { Length: > 0 } session
            ? new WikiSession(turn.Wiki, session, turn.Generation, turn.Signature, result.Kind == WikiAnswerKind.Question ? question : null, turn.Vault)
            : null;
        var diagnosis = result.Kind is WikiAnswerKind.NoSql or WikiAnswerKind.Question ? WikiDiagnosisFor(capture, answer, null, turn) : null;
        // 앱 부탁을 앱 도구로 다뤘다(실패하지 않은 앱 도구 호출이 하나라도 있다: 허용·확인 대기·거부 모두): SQL 이 없는 것이 맞는 답이다.
        // 모두 실패했으면(이어 실행에 서버가 없어 「없는 도구」 등) 다루지 못한 것이라 다시 보내기 카드를 남긴다(리드 결정 2026-12-18).
        var appHandled = capture.Tools.Any(t => WikiRunDiagnosis.IsAppTool(t.Name) && t.Result != AiToolJudgement.Failed);
        await ApplyWikiAnswerAsync(result, turn, question, ct, diagnosis, appHandled).ConfigureAwait(true);
        if (result.Kind == WikiAnswerKind.NoSql && diagnosis is null && !appHandled && turn.AskedQuestion is null && !followUp.IsFromSurface && !followUp.ForceApp
            && followUp.Images.Count == 0 && followUp.Files.Count == 0 && !string.IsNullOrWhiteSpace(followUp.Text))
        {
            chat.AddCard(AppResendCard(followUp, turn.Generation)); // SQL 없는 답: 앱에 대한 부탁이었다면 앱 명령으로 다시 보낸다(사용자 결정 2026-12-18)
        }

        chat.ProblemLog.FinishWiki(result.Kind.ToString()); // 문제 보고서 기록: 답 종류와 Oranda 가 한 일
        if (restore.Unknown.Count > 0)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.UnknownPlaceholders, string.Join(", ", restore.Unknown.Distinct(StringComparer.OrdinalIgnoreCase))));
        }
        else if (restore.Failed)
        {
            chat.AddAssistantText(WikiChatText.L(WikiChatText.RestoreFailed));
        }
    }

    /// <summary>답의 SQL 을 되돌린 결과: 사전에 없는 자리표시와 되돌리지 못했는지.</summary>
    private sealed class WikiRestore
    {
        public List<string> Unknown { get; } = [];

        public bool Failed { get; set; }
    }

    /// <summary>
    /// 위키가 출처 주석을 적지 않은 한 문장 SQL 에 이 차례에 Read 도구로 읽은 위키 파일로 출처 주석을 붙인다(사용자 결정 2026-12-18, <see cref="WikiSourceComment"/>).
    /// 위키가 적었거나(맨 앞 <c>/* 출처</c>) 읽은 위키 파일이 없거나 여러 문장이면 그대로. 경로는 위키 폴더 기준 상대 경로만 쓴다.
    /// </summary>
    private static WikiAnswerResult WithFilledSources(WikiAnswerResult result, WikiCapture capture, WikiTurn turn)
    {
        if (result is not { Kind: WikiAnswerKind.Query or WikiAnswerKind.Write, Sql: { } sql } || WikiSourceComment.HasSources(sql))
        {
            return result;
        }

        var read = capture.Tools
            .Where(t => t.Result is null or AiToolJudgement.Allowed or AiToolJudgement.Masked)
            .Select(t => WikiSourceComment.ReadPath(t.Name, t.Arguments))
            .OfType<string>();
        return WikiSourceComment.Build(read, turn.Wiki.Folder, turn.OtherWikis) is { } comment
            ? result with { Sql = WikiSourceComment.Prepend(sql, comment) }
            : result;
    }

    /// <summary>
    /// 「앱 명령으로 다시 보내기」 카드(사용자 결정 2026-12-18): 누르면 같은 글을 앱 요청(<see cref="ChatFollowUp.ForceApp"/>)으로 다시 보낸다.
    /// 그사이 대화가 바뀌었으면 보내지 않고(null), 다른 답을 기다리는 중이면 기다리게 한다(false).
    /// </summary>
    private WikiAppResendCard AppResendCard(ChatFollowUp followUp, int generation) => new(() =>
    {
        if (generation != chat.ConversationGeneration)
        {
            return null;
        }

        if (IsRunning || _preparing || chat.IsBusy || chat.IsRunning)
        {
            return false;
        }

        chat.SubmitFollowUp(new ChatFollowUp(followUp.Text, []) { ForceApp = true });
        return true;
    });

    /// <summary>되돌리지 못한 자리표시를 잠시 바꿔 둘 바인드 이름의 머리(끝에 번호와 <c>_</c> 가 붙어 사전의 자리표시 모양이 아니다).</summary>
    private const string UnknownSentinel = ":oranda_unknown_";

    /// <summary>
    /// 답의 SQL 블록에서 이 대화의 사전이 만든 자리표시를 원래 값·주석으로 되돌린다(일반 대화·튜닝과 같은 <see cref="ISqlLiteralMasker.Restore"/>).
    /// 사전에 없는 자리표시(위키가 지어냈다)는 그대로 두고 모은다: 되돌림은 첫 모르는 자리표시에서 멈추므로
    /// 그 자리표시를 사전 모양이 아닌 이름으로 잠시 바꿔 다시 되돌리고, 끝나면 원래 글로 돌려놓는다. 되돌리다 실패하면 받은 글 그대로(가린 글이라 값이 새지 않는다).
    /// </summary>
    private string RestoreWikiSql(string sql, LiteralVault vault, WikiRestore outcome)
    {
        if (masker is null)
        {
            outcome.Failed = true;
            return sql;
        }

        var text = sql;
        var parked = new List<(string Sentinel, string Original)>();
        try
        {
            for (var i = 0; i < 200; i++)
            {
                var restored = masker.Restore(text, vault);
                if (restored.Succeeded)
                {
                    text = restored.Text;
                    foreach (var (sentinel, original) in parked)
                    {
                        text = text.Replace(sentinel, original, StringComparison.Ordinal);
                    }

                    return text;
                }

                var placeholder = restored.UnknownPlaceholder!;
                outcome.Unknown.Add(placeholder);
                var pattern = new System.Text.RegularExpressions.Regex(
                    @"(?<![A-Za-z0-9_$#])" + System.Text.RegularExpressions.Regex.Escape(placeholder) + @"(?![A-Za-z0-9_$#])",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                var replaced = pattern.Replace(text, match =>
                {
                    var sentinel = UnknownSentinel + parked.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + "_";
                    parked.Add((sentinel, match.Value));
                    return sentinel;
                });
                if (string.Equals(replaced, text, StringComparison.Ordinal))
                {
                    break; // 바꿀 곳을 찾지 못했다: 같은 자리에서 다시 멈추지 않게 끝낸다
                }

                text = replaced;
            }
        }
#pragma warning disable CA1031 // 되돌림이 어떤 이유로 실패해도 받은 글(가린 글) 그대로 넣고 알리기만 한다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
        }

        outcome.Failed = true;
        return sql;
    }

    /// <summary>차례 머리 한 줄: 「위키 「이름」 · ① /스킬 로 찾는 중…」.</summary>
    private static string WikiHeader(AiWikiEntry wiki) =>
        "위키 「" + wiki.Name + "」 · " + (wiki.Mode == WikiMode.Skill ? "① /" + (wiki.SkillName ?? string.Empty).Trim().TrimStart('/') : "② " + (wiki.IndexPath ?? "index.md")) + " 로 찾는 중…";

    /// <summary>
    /// 실행기의 사건을 대화 창에 넘기면서 세션 id 와 답 전체 글을 따로 받아 둔다. 세션 id 는 대화 창에 넘기지 않는다:
    /// 대화 창의 이어받기 id 는 일반 대화의 것이라, 위키 세션이 들어가면 칩을 끈 뒤 일반 대화가 위키 세션을 이어 받는다.
    /// </summary>
    /// <remarks>
    /// 시간 초과 오류(<c>wiki_timeout</c>)는 대화 창에 보일 글만 바꾼다(사용자 제보 2026-12-11: 「180초 어디에 설정된거야?」): 제한을 분으로 적고 늘리는 곳
    /// (위키 칩 ▾ > 시간 제한 · 설정 > AI > 위키 시간 제한)을 그대로 적는다. 진단·문제 보고서는 실행기가 낸 원래 오류를 쓴다(<see cref="WikiCapture.Error"/>).
    /// </remarks>
    private static async IAsyncEnumerable<AiEvent> Relay(IAsyncEnumerable<AiEvent> events, WikiCapture capture, TimeSpan timeout, [EnumeratorCancellation] CancellationToken ct = default)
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
                case AiToolCall call:
                    capture.Tools.Add(new WikiToolTrace(capture.Tools.Count + 1, call.ToolName, call.ArgumentsSummary ?? string.Empty, null, null, call.CallId));
                    yield return e;
                    break;
                case AiToolResult result:
                    var index = capture.Tools.FindLastIndex(t => t.Result is null && string.Equals(t.CallId, result.CallId, StringComparison.Ordinal));
                    if (index >= 0)
                    {
                        capture.Tools[index] = capture.Tools[index] with { Result = result.Judgement, Output = result.Output };
                    }
                    else
                    {
                        capture.Tools.Add(new WikiToolTrace(capture.Tools.Count + 1, result.ToolName, string.Empty, result.Judgement, result.Output, result.CallId));
                    }

                    yield return e;
                    break;
                case AiError { Code: WikiTimeoutCode } timedOut:
                    capture.Error = timedOut;
                    yield return timedOut with { Message = WikiText.F(WikiText.TimeoutStopped, WikiText.Timeout((int)Math.Round(timeout.TotalSeconds))) };
                    break;
                case AiError error:
                    capture.Error = error;
                    yield return e;
                    break;
                default:
                    yield return e;
                    break;
            }
        }
    }

    /// <summary>
    /// 이 차례의 도구 발췌·답·오류에서 실행 문제를 찾아 진단 카드를 만든다(<see cref="WikiRunDiagnosis"/>). 찾은 문제가 없으면 null.
    /// 카드의 화면 글은 이 차례의 사전으로 자리표시를 되돌려 보인다(가리는 대화, 화면 전용).
    /// </summary>
    private WikiDiagnosisCard? WikiDiagnosisFor(WikiCapture capture, string? answer, AiError? error, WikiTurn turn, Func<Task<bool>>? retry = null)
    {
        var problems = WikiRunDiagnosis.Diagnose(capture.Tools, answer, error);
        return problems.Count == 0 ? null : new WikiDiagnosisCard(problems, turn.Vault, chat.RequestProblemReport, retry);
    }

    /// <summary>위키 실행기의 시간 초과 오류 코드.</summary>
    private const string WikiTimeoutCode = "wiki_timeout";

    /// <summary>진단 카드를 대화 창에 남기고 문제 보고서 기록(이 차례의 진단 줄)에도 적는다.</summary>
    private void AddWikiDiagnosis(WikiDiagnosisCard? card)
    {
        if (card is null)
        {
            return;
        }

        chat.AddCard(card);
        chat.ProblemLog.AddDiagnosis(card.ReportLines);
    }
}
