using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.Core.Execution;
using Oranda.Core.Language;
using Oranda.Language.Ai.Wiki;
using Oranda.Language.Lexing;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>위키 답 반영: 답의 SQL 을 새 SQL 탭으로 열거나 직전 위키 탭에 바인드 값만 넣고, 조회 한 문장이면 바로 실행한다.</summary>
public sealed partial class AiTuningFlow
{
    /// <summary>
    /// 답을 반영한다(사용자 결정 2026-12-11): SQL 이 있으면 대화가 쓴 접속으로 새 SQL 탭을 열어 바로 넣는다(차이 미리보기·확인 없음).
    /// 조회 한 문장이고 질문이 실행을 바랐으면 그 탭에서 실행하고, 그 밖의 조회는 「실행」 카드를 남긴다. 쓰기·여러 문장은 열기만 한다(실행하지 않는다).
    /// </summary>
    /// <param name="diagnosis">SQL 없이 끝난 차례(NoSql·Question)에서 찾은 실행 문제 카드. 있으면 NoSql 의 「SQL 블록이 없어」 안내 대신, Question 이면 되물음 안내 뒤에 남긴다.</param>
    /// <param name="appHandled">이 차례에 앱 도구로 앱 부탁을 다뤘다(실패하지 않은 앱 도구 호출이 있다, 설계 2026-12-18 wiki-app-tools §B). NoSql 이어도 「SQL 블록이 없어」 안내를 붙이지 않는다.</param>
    private async Task ApplyWikiAnswerAsync(WikiAnswerResult result, WikiTurn turn, string question, CancellationToken ct, WikiDiagnosisCard? diagnosis = null, bool appHandled = false)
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
                AddWikiDiagnosis(diagnosis);
                break;
            default:
                if (diagnosis is null && !appHandled)
                {
                    chat.AddAssistantText(WikiNoSqlText);
                }
                else
                {
                    AddWikiDiagnosis(diagnosis);
                }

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

        if (!WikiRunIntent.AsksToRun(question) || turn.ConnectionId is null || !turn.Connected)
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
    /// 새 SQL 탭(활성)에 답의 SQL 을 넣고 바인드 값을 그 탭의 「바인드 변수」 목록에 넣는다(SQL 의 바인드 변수는 그대로 둔다).
    /// 값은 답이 준 것, 없으면 원래 탭(프롬프트에 SQL 을 실은 편집기 탭 → 직전 위키 탭)의 지금 값을 이어받는다(설계 결정 15, <see cref="WikiTabBinds"/>).
    /// 실행은 조회 한 문장·실행을 바란 질문·접속이 있을 때만, 사용자가 「문장 실행」 을 누른 것과 같은 길로 한다(바인드 확인·운영 안전장치를 건너뛰지 않는다).
    /// </summary>
    private async Task OpenWikiSqlAsync(WikiAnswerResult result, WikiTurn turn, string question, CancellationToken ct)
    {
        var title = WikiTabTitle(question);
        var (binds, carried) = WikiTabBinds(result, turn);
        if (wikiTabs is not { } tabs || tabs.Open(title, result.Sql!, turn.ConnectionId, binds, question) is not { } tabId)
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
            AddWikiBindNotes(result, binds, carried);
            return;
        }

        var asks = WikiRunIntent.AsksToRun(question);
        if (!asks || turn.ConnectionId is null || !turn.Connected)
        {
            // 접속 없는 탭·접속하지 않은 접속의 탭은 스스로 실행하지 않는다(접속 고르기·비밀번호 창이 저절로 뜨지 않게)
            chat.AddAssistantText(!asks ? WikiOpenedText : turn.ConnectionId is null ? WikiNoConnectionText : WikiNotConnectedText);
            AddWikiBindNotes(result, binds, carried);
            chat.AddCard(RunCard(tabs, tabId, title));
            return;
        }

        var ran = await tabs.RunAsync(tabId, ct).ConfigureAwait(true);
        chat.AddAssistantText(ran ? WikiRanText : WikiRunStoppedText);
        AddWikiBindNotes(result, binds, carried);
        chat.AddCard(RunCard(tabs, tabId, title)); // 멈췄으면 값을 넣거나 접속한 뒤 한 번에 다시 실행하게, 실행했어도 다시 실행·위키 등록(2c 작업 6)
    }

    /// <summary>
    /// 「실행」 카드: 누를 때 탭이 아직 있으면 실행한다(닫혔으면 null). 「위키에 등록」 은 그 탭을 활성으로 만들어 등록을 연다.
    /// 탭이 닫히면(이미 닫혔으면 바로) 「위키에 등록」 을 끈다.
    /// </summary>
    internal static WikiSqlRunCard RunCard(IWikiSqlTabs tabs, Guid tabId, string title)
    {
        var card = new WikiSqlRunCard(
            title,
            async token => await tabs.RunAsync(tabId, token).ConfigureAwait(true) ? true : tabs.IsOpen(tabId) ? false : null,
            token => tabs.RegisterAsync(tabId, token));
        if (!tabs.IsOpen(tabId))
        {
            card.MarkTabClosed();
            return card;
        }

        EventHandler<Guid>? closed = null;
        closed = (_, id) =>
        {
            if (id == tabId)
            {
                tabs.TabClosed -= closed;
                card.MarkTabClosed();
            }
        };
        tabs.TabClosed += closed;
        return card;
    }

    /// <summary>
    /// 새 탭에 넣을 바인드 값(설계 결정 15, 사용자 제보 2026-12-11: 컬럼 별칭만 고친 SQL 이 빈 바인드로 열렸다).
    /// 새 SQL 에 나오는 이름마다(대소문자 무시, 앞 <c>:</c> 뗌) 답의 바인드 블록 값 → 프롬프트에 SQL 을 실은 편집기 탭(보낼 때 잡아 둔 탭)의 지금 값
    /// → 직전 위키 탭의 지금 값 차례로 고른다. 닫힌 탭·다른 접속에 묶인 탭은 건너뛴다. 바인드 값은 이 PC 안에서만 옮기므로(위키로 보내지 않는다) 가리는 대화에서도 그대로 옮긴다.
    /// 넣을 값 전체와 원래 탭마다 이어받은 값을 돌려준다.
    /// </summary>
    private (IReadOnlyDictionary<string, string> Binds, IReadOnlyList<WikiCarriedBinds> Carried) WikiTabBinds(WikiAnswerResult result, WikiTurn turn)
    {
        var binds = new Dictionary<string, string>(result.Binds, StringComparer.OrdinalIgnoreCase);
        var carried = new List<WikiCarriedBinds>();
        if (wikiTabs is not { } tabs || result.BindNames.Count == 0)
        {
            return (binds, carried);
        }

        var sources = new List<Guid>();
        if (turn.SourceTabId is { } source)
        {
            sources.Add(source);
        }

        if (turn.LastTab is { } last && !sources.Contains(last.TabId))
        {
            sources.Add(last.TabId);
        }

        foreach (var id in sources)
        {
            if (tabs.Snapshot(id) is not { } snapshot || (snapshot.ConnectionProfileId is { } connection && connection != turn.ConnectionId))
            {
                continue; // 닫혔거나 다른 접속으로 바뀐 탭
            }

            var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in snapshot.Binds)
            {
                values[name.TrimStart(':')] = value;
            }

            var taken = new List<KeyValuePair<string, string>>();
            foreach (var name in result.BindNames.Select(n => n.TrimStart(':')))
            {
                if (!binds.ContainsKey(name) && values.TryGetValue(name, out var value))
                {
                    binds[name] = value;
                    taken.Add(new KeyValuePair<string, string>(name, value));
                }
            }

            if (taken.Count > 0)
            {
                carried.Add(new WikiCarriedBinds(snapshot.Title, taken));
            }
        }

        return (binds, carried);
    }

    /// <summary>
    /// 답이 준 바인드 값, 원래 탭에서 이어받은 값(탭마다 한 줄), 그래도 값이 없는 바인드 이름을 한 줄씩 남긴다(없으면 남기지 않는다).
    /// </summary>
    private void AddWikiBindNotes(WikiAnswerResult result, IReadOnlyDictionary<string, string> binds, IReadOnlyList<WikiCarriedBinds> carried)
    {
        if (result.Binds.Count > 0)
        {
            var used = result.BindNames.Where(result.Binds.ContainsKey).Select(n => n + "=" + result.Binds[n]);
            chat.AddAssistantText(WikiChatText.F(WikiChatText.BindsUsed, string.Join(", ", used)));
        }

        foreach (var from in carried)
        {
            var pairs = string.Join(", ", from.Binds.Select(b => b.Key + "=" + (b.Value.Length == 0 ? "NULL" : b.Value)));
            chat.AddAssistantText(WikiChatText.F(WikiBindsCarriedText, pairs, from.Title));
        }

        var missing = result.BindNames.Select(n => n.TrimStart(':')).Where(n => !binds.ContainsKey(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
        {
            chat.AddAssistantText(WikiChatText.F(WikiChatText.BindsMissing, string.Join(", ", missing)));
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
