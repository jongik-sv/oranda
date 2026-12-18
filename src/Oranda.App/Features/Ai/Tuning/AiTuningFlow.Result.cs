using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.App.Features.Ai.Report;
using Oranda.App.Features.Ai.Tuning.Commands;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Execution;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>끝의 구조 결과 반영: 빠진 칸 채우기, 가린 값 되돌리기, 재작성·인덱스 후보로 나눠 보이기.</summary>
public sealed partial class AiTuningFlow
{
    /// <summary>
    /// 구조 결과에서 AI 가 빠뜨린 칸(역직렬화가 null 로 두는 문자열·목록·항목)을 빈 값으로 채운다. 스키마가 필수로 요구해도 모델이 칸을 빼면
    /// 뒤의 반영·카드·레포트 코드가 <see cref="NullReferenceException"/> 으로 죽지 않게, 읽는 자리 한 곳에서 막는다.
    /// SQL 이 비어 있는 재작성 후보와 DDL 이 비어 있는 인덱스 후보는 쓸 수 없으므로 뺀다.
    /// </summary>
    internal static TuningResult Sanitize(TuningResult result) => Sanitize(result, out _, out _, out _);

    internal static TuningResult Sanitize(TuningResult result, out int skippedRewrites, out int skippedIndexes) => Sanitize(result, out skippedRewrites, out skippedIndexes, out _);

    /// <summary>
    /// <see cref="Sanitize(TuningResult)"/> 에 쓸 수 없어 건너뛴 재작성·인덱스 후보 수와, 기존 인덱스 이름 없이 DROP 이 든 채 변형으로 남긴 후보 수를 함께 돌려준다.
    /// </summary>
    internal static TuningResult Sanitize(TuningResult result, out int skippedRewrites, out int skippedIndexes, out int modifyWithoutName)
    {
        ArgumentNullException.ThrowIfNull(result);
        var rewriteSource = (result.Rewrites ?? []).ToList();
        var indexSource = (result.IndexSuggestions ?? []).ToList();
        var rewrites = rewriteSource
            .Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Sql))
            .Select(r => r with { Label = string.IsNullOrWhiteSpace(r.Label) ? "(이름 없음)" : r.Label, Rationale = r.Rationale ?? string.Empty })
            .ToList();
        skippedRewrites = rewriteSource.Count - rewrites.Count;
        var indexes = indexSource
            .Where(i => i is not null && !string.IsNullOrWhiteSpace(i.Ddl))
            .Select(i => i with
            {
                Table = i.Table ?? string.Empty,
                Columns = i.Columns ?? [],
                Rationale = i.Rationale ?? string.Empty,
                Action = i.Action ?? TuningIndexSuggestion.ActionCreate,
            })
            // 변형(modify)인데 바꿀 기존 인덱스 이름이 없으면 대화·탭 모두 「새 인덱스」 로 같게 다룬다(대화는 「변형 1」, 탭은 「새 인덱스」 로 어긋나지 않게).
            .Select(i => i.IsModify && string.IsNullOrWhiteSpace(i.ExistingIndex) && !DropsIndex(i.Ddl) ? i with { Action = TuningIndexSuggestion.ActionCreate } : i)
            .ToList();
        skippedIndexes = indexSource.Count - indexes.Count;
        modifyWithoutName = indexes.Count(i => i.IsModify && string.IsNullOrWhiteSpace(i.ExistingIndex));
        var evidence = (result.Evidence ?? []).Where(e => e is not null).ToList();
        return new TuningResult(result.Summary ?? string.Empty, rewrites, indexes, evidence);
    }

    /// <summary>DDL 에 DROP INDEX 가 있다(기존 인덱스를 지우는 변형).</summary>
    private static bool DropsIndex(string ddl) => DropIndex().IsMatch(ddl);

    [GeneratedRegex(@"\bDROP\s+INDEX\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DropIndex();

    /// <summary>카드 없는 재작성 후보 한 줄: 「- `이름` · 근거 · 측정」.</summary>
    private static string RewriteLine(TuningRewrite rewrite) =>
        $"- `{OneLine(rewrite.Label)}` · {OneLine(rewrite.Rationale)}" + (string.IsNullOrWhiteSpace(rewrite.Benchmark) ? string.Empty : " · " + OneLine(rewrite.Benchmark));

    /// <summary>
    /// 벤치마크 글의 첫 「원문 → 제안」 경과(ms·s·초)에서 변화율(예 「−37%」). 벤치마크가 없거나 읽을 수 없으면 null(카드에 안 보인다).
    /// </summary>
    internal static string? ChangeText(string? benchmark)
    {
        if (string.IsNullOrWhiteSpace(benchmark) || ElapsedPair().Match(benchmark) is not { Success: true } m
            || !double.TryParse(m.Groups[1].Value.Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var before)
            || !double.TryParse(m.Groups[3].Value.Replace(",", string.Empty, StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var after))
        {
            return null;
        }

        before *= m.Groups[2].Value == "ms" ? 1 : 1000;
        after *= m.Groups[4].Value == "ms" ? 1 : 1000;
        if (before <= 0)
        {
            return null;
        }

        var percent = (int)Math.Round((after - before) / before * 100, MidpointRounding.AwayFromZero);
        return percent switch
        {
            < 0 => string.Create(CultureInfo.InvariantCulture, $"−{-percent}%"),
            > 0 => string.Create(CultureInfo.InvariantCulture, $"+{percent}%"),
            _ => "0%",
        };
    }

    [GeneratedRegex(@"(\d[\d,]*(?:\.\d+)?)\s*(ms|s|초)\s*(?:→|->)\s*(?:[^\d\s→]{1,8}\s*)?(\d[\d,]*(?:\.\d+)?)\s*(ms|s|초)", RegexOptions.CultureInvariant)]
    private static partial Regex ElapsedPair();

    private async Task ApplyResultAsync(JsonElement structured, TuningStartChoice choice, LiteralVault? vault, SqlStatement target, Guid? startTab, int conversation, AiCommandSpec? command, CancellationToken ct)
    {
        if (conversation != chat.ConversationGeneration)
        {
            return; // 결과를 기다리는 사이 대화가 바뀌었다: 옛 결과의 줄·제안·레포트 재료를 새 대화에 넣지 않는다
        }

        TuningResult result;
        int skippedRewrites, skippedIndexes, modifyWithoutName;
        try
        {
            result = Sanitize(TuningResult.Parse(structured), out skippedRewrites, out skippedIndexes, out modifyWithoutName);
        }
        catch (JsonException ex)
        {
            chat.AddAssistantText((command is null ? "튜닝" : command.WorkName) + " 결과의 모양을 읽지 못했습니다: " + ex.Message);
            return;
        }

        _lastResult = result;

        // 레포트 재료: 결과 그대로(가린 대화의 자리표시도 그대로). 인덱스 후보는 시작 창에서 고른 때만 싣고, 확인에서 빠진 것은 확인 뒤에 걸러 다시 넘긴다.
        var generation = _generation;
        var turn = chat.Entries.OfType<ChatUserEntry>().Count() - 1; // 0 = 처음 튜닝, N = N 번째 이어 말하기
        void ReportTurn(IReadOnlyList<TuningIndexSuggestion> indexes, IReadOnlyList<string> dropped)
        {
            if (command is { ProducesReport: false })
            {
                return; // 레포트는 튜닝(과 레포트를 만든다고 밝힌 명령)만 만든다: 저장 단추는 비활성으로 남는다
            }

            if (generation != _generation || conversation != chat.ConversationGeneration)
            {
                return; // 그 사이 새 대화가 시작됐다
            }

            _reportTurns.RemoveAll(t => t.Index == turn);
            _reportTurns.Add(new AiTuningReportTurn(turn, result with { IndexSuggestions = indexes }, dropped));
            chat.SetReportSource(new AiTuningReportSource(
                _startedAt, _context?.Environment, choice.ModelId == "default" ? null : choice.ModelId, vault is not null, _promptStatement, [.. _reportTurns]));
        }

        if (!choice.IndexDdl || result.IndexSuggestions.Count == 0)
        {
            ReportTurn([], []); // 인덱스 확인이 남았으면 확인 뒤에 한 번에 넘긴다(후보 없는 레포트가 먼저 저장되지 않게)
        }
        if (!string.IsNullOrWhiteSpace(result.Summary))
        {
            chat.AddAssistantText(result.Summary); // 요약이 비면 빈 말풍선을 만들지 않는다
        }

        // 쓸 수 없는 후보(SQL·DDL 이 빠진 것, 빈 항목)는 건너뛰고 나머지는 그대로 보인다. 인덱스를 고르지 않은 대화에는 인덱스 건너뜀을 말하지 않는다.
        var skippedShown = skippedRewrites + (choice.IndexDdl ? skippedIndexes : 0);
        if (skippedShown > 0)
        {
            chat.AddAssistantText(choice.IndexDdl
                ? string.Create(CultureInfo.InvariantCulture, $"AI 가 보낸 후보 중 내용이 빠져 쓸 수 없는 것을 건너뛰었습니다(재작성 {skippedRewrites}개 · 인덱스 {skippedIndexes}개).")
                : string.Create(CultureInfo.InvariantCulture, $"AI 가 보낸 후보 중 내용이 빠져 쓸 수 없는 것을 건너뛰었습니다(재작성 {skippedRewrites}개)."));
        }

        if (modifyWithoutName > 0 && choice.IndexDdl)
        {
            chat.AddAssistantText(string.Create(CultureInfo.InvariantCulture, $"인덱스 변형 후보 {modifyWithoutName}개에 바꿀 기존 인덱스 이름이 없습니다. DDL 의 DROP 대상을 직접 확인하세요."));
        }

        // 편집기·탭으로 가는 글은 자리표시를 원래 값으로 되돌린 뒤에만 넣는다. 되돌리지 못하면(모르는 자리표시) 넣지 않고 알린다.
        var carded = false;
        if (result.Rewrites.Count > 0 && TryRestore(result.Rewrites[0].Sql, $"재작성 후보 「{result.Rewrites[0].Label}」", vault, out var restoredSql))
        {
            // 비교 창을 열었으면 닫은 뒤에도 대화 창 카드에서 같은 제안을 다시 열 수 있게 남긴다(c6). 카드 글은 AI 가 보낸 라벨·근거 그대로다.
            var rewrite = result.Rewrites[0];
            var proposal = rewrite with { Sql = restoredSql };

            // AI 가 원래 주석(가린 대화면 주석 자리표시)을 빠뜨렸으면 제안은 그대로 두고 몇 개 빠졌는지만 알린다.
            if (MissingComments(target.Text, restoredSql) is var missing and > 0)
            {
                chat.AddAssistantText($"주석 {missing}개 빠짐: 재작성 후보 「{rewrite.Label}」 에 원래 문장의 주석 {missing}개가 없습니다. 제안은 그대로 두었으니 비교 창에서 확인하세요.");
            }

            // 받아들인 뒤 그 자리의 글(비교 창에서 고친 것까지)을 기억해 두고 「비교 보기」 로 원본과 견준다.
            string? applied = null;
            async Task<bool?> Propose(CancellationToken token)
            {
                var (answer, finalText) = await ProposeRewriteAsync(proposal, target, startTab, command, token).ConfigureAwait(true);
                if (answer == true)
                {
                    applied = finalText;
                }

                return answer;
            }

            Func<Task>? view = showComparison is null ? null
                : () => showComparison((command?.ProposalLabel ?? ProposalLabelTune) + rewrite.Label + " (적용함)", target.Text, applied ?? MatchTerminator(target.Text, proposal.Sql));
            if (await Propose(ct).ConfigureAwait(true) is { } accepted)
            {
                chat.AddProposal(rewrite.Label, OneLine(rewrite.Rationale), accepted, () => Propose(CancellationToken.None), ChangeText(rewrite.Benchmark), view,
                    startTab is { } origin ? tabs?.ProposalNote(origin) : null); // 시작 탭이 정한 기준 한 줄(MyBatis 펼친 SQL)
                carded = true;
            }
        }

        // 카드가 없는 후보는 블릿 한 줄씩(「[이름] 긴 글 (수치)」 꼬리표 대신).
        var rest = result.Rewrites.Skip(carded ? 1 : 0).ToList();
        if (rest.Count > 0)
        {
            chat.AddAssistantText((carded ? "## 다른 후보" : "## 재작성 후보") + "\n\n" + string.Join('\n', rest.Select(RewriteLine)));
        }

        if (choice.IndexDdl && result.IndexSuggestions.Count > 0)
        {
            List<TuningIndexSuggestion> restored = [];
            Dictionary<TuningIndexSuggestion, TuningIndexSuggestion> originals = new(ReferenceEqualityComparer.Instance); // 되돌린 후보 → AI 가 보낸 후보(레포트는 자리표시 그대로)
            var notRestored = 0;
            foreach (var suggestion in result.IndexSuggestions)
            {
                if (TryRestore(suggestion.Ddl, $"인덱스 후보 {suggestion.Table}", vault, out var ddl))
                {
                    var candidate = suggestion with { Ddl = ddl };
                    restored.Add(candidate);
                    originals[candidate] = suggestion;
                }
                else
                {
                    notRestored++;
                }
            }

            var review = await AiIndexReview.ReviewAsync(restored, readIndexes, ct).ConfigureAwait(true);
            List<string> reportDropped = [.. review.Dropped];
            if (notRestored > 0)
            {
                reportDropped.Add($"자리표시를 되돌리지 못해 뺀 후보 {notRestored}개");
            }

            ReportTurn([.. review.Kept.Select(k => originals[k.Suggestion])], reportDropped);
            if (conversation != chat.ConversationGeneration)
            {
                return; // 기존 인덱스를 읽는 사이 대화가 바뀌었다: 옛 결과의 후보 탭·줄을 새 대화에 넣지 않는다(레포트 재료는 ReportTurn 이 같은 대조로 막았다)
            }

            if (review.Dropped.Count > 0)
            {
                chat.AddAssistantText(string.Join('\n', review.Dropped));
            }

            if (review.Kept.Count > 0)
            {
                ShowIndexCandidates(BuildIndexText(review.Kept, review.Dropped, vault is not null), CountText(review.Kept));
            }
        }
    }

    /// <summary>
    /// 가린 대화라면 <paramref name="sql"/> 의 자리표시를 되돌린다. 사전이 없으면(가리지 않은 대화) 그대로 통과한다.
    /// 모르는 자리표시(<c>literal_unknown</c>)이거나 되돌리는 중 실패하면 false 이고 대화 창에 알린다.
    /// </summary>
    private bool TryRestore(string sql, string what, LiteralVault? vault, out string restored)
    {
        restored = sql;
        if (vault is null)
        {
            return true;
        }

        try
        {
            var result = masker?.Restore(sql, vault);
            if (result is { Succeeded: true })
            {
                restored = result.Text;
                return true;
            }

            var unknown = result?.UnknownPlaceholder;
            chat.AddAssistantText(unknown is null
                ? $"{what} 의 자리표시를 되돌리지 못해 넣지 않았습니다."
                : $"{what} 에 모르는 자리표시 {unknown} 이 있어 되돌리지 못하고 넣지 않았습니다(literal_unknown).");
        }
#pragma warning disable CA1031 // 되돌림이 어떤 이유로 실패해도 가린 글을 편집기에 넣지 않고 알리기만 한다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            chat.AddAssistantText($"{what} 의 자리표시를 되돌리지 못해 넣지 않았습니다.");
        }

        return false;
    }

    /// <summary>
    /// 원래 문장의 주석 중 <paramref name="proposal"/>(되돌린 제안)에 없는 수. 버리는 사전 하나로 두 글을 가려 같은 주석이 같은 자리표시가 되게 한 뒤
    /// 자리표시 수를 비교한다(가린 대화·안 가린 대화 공통, 이 사전은 어디로도 보내지 않는다). 셀 수 없으면 0 이다(알리지 않는다).
    /// </summary>
    private int MissingComments(string original, string proposal)
    {
        if (masker is null)
        {
            return 0;
        }

        try
        {
            var scratch = masker.CreateVault(original, maskComments: true); // 주석을 자리표시로 세야 한다(이 사전은 어디로도 보내지 않는다)
            var before = masker.Mask(original, scratch);
            var after = masker.Mask(proposal, scratch);
            if (!before.Succeeded || !after.Succeeded)
            {
                return 0;
            }

            var kept = LiteralVault.FindCommentPlaceholders(after.Text).CountBy(p => p).ToDictionary();
            return LiteralVault.FindCommentPlaceholders(before.Text).CountBy(p => p)
                .Sum(pair => Math.Max(0, pair.Value - kept.GetValueOrDefault(pair.Key)));
        }
#pragma warning disable CA1031 // 주석 셈은 알림용이다: 어떤 실패든 제안 반영을 막지 않는다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return 0;
        }
    }
}
