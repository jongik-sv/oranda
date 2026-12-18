using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Tuning.Commands;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Execution;
using Oranda.Core.Extensibility;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>재작성 후보: 차이 미리보기로 받아들일 때만 「원래 탭명 (튜닝)」 새 탭에 넣는다.</summary>
public sealed partial class AiTuningFlow
{
    private const string TuneSuffix = " (튜닝)";

    private const string ProposalLabelTune = "AI 튜닝 — ";

    /// <summary>반영하기 전에 대상 문장이 바뀌었을 때의 안내(튜닝은 옛 글 그대로, 명령은 <see cref="AiCommandSpec.WorkName"/>).</summary>
    private static string StatementChangedText(AiCommandSpec? command) =>
        command is null
            ? "튜닝하는 사이 문장이 바뀌어 제안을 새 탭에 넣지 않았습니다."
            : $"{command.WorkName} 중에 문장이 바뀌어 제안을 새 탭에 넣지 않았습니다.";

    /// <summary>원래 탭 제목 뒤에 「 (튜닝)」 을 붙인다(이미 그렇게 끝나면 그대로).</summary>
    internal static string TuneTitle(string? original) => SuffixedTitle(original, TuneSuffix);

    /// <summary>원래 탭 제목 뒤에 <paramref name="suffix"/>(앞 공백 포함, 예 「 (수정)」)를 붙인다(이미 그렇게 끝나면 그대로).</summary>
    internal static string SuffixedTitle(string? original, string suffix)
    {
        var title = string.IsNullOrWhiteSpace(original) ? "SQL" : original.Trim();
        return title.EndsWith(suffix.Trim(), StringComparison.Ordinal) ? title : title + suffix;
    }

    /// <summary>
    /// 재작성 제안을 비교 창으로 보인다. 받아들이면 원래 탭은 그대로 두고 「원래 탭명 (튜닝)」 새 탭에 (원래 글에서 그 문장 자리만 바꾼 글을) 넣고 true,
    /// 거절하면 false, 열지 못했으면(탭이 닫힘·문장이 바뀜·비교 창 없음) null. 같은 대화에서 다시 받아들이면 열려 있는 그 탭의 글을 바꾼다.
    /// </summary>
    private async Task<(bool? Answer, string? Applied)> ProposeRewriteAsync(TuningRewrite rewrite, SqlStatement target, Guid? startTab, AiCommandSpec? command, CancellationToken ct)
    {
        string? fullText;
        string? originTitle;
        Guid? profile = null;
        if (tabs is not null && startTab is { } tabId)
        {
            // 시작한 탭의 글로 비교한다(인덱스 후보 탭이 열려 활성 탭이 바뀌어도 문장은 그대로다).
            fullText = tabs.GetText(tabId);
            if (fullText is null)
            {
                chat.AddAssistantText(command is null ? "튜닝을 시작한 탭이 닫혀 제안을 새 탭에 넣지 않았습니다." : $"{command.WorkName} 시작 탭이 닫혀 제안을 새 탭에 넣지 않았습니다.");
                return (null, null);
            }

            // 옛 범위의 글만 같은지 보면 문장 뒤에 이어 친 글(WHERE …)을 놓친다: 그 자리의 문장이 글과 범위까지 같아야 한다.
            var current = tabs.GetStatementAt(tabId, target.Range.Start);
            if (current is null || current.Text != target.Text || current.Range != target.Range)
            {
                chat.AddAssistantText(StatementChangedText(command));
                return (null, null);
            }

            originTitle = tabs.GetTitle(tabId);
        }
        else
        {
            var current = editor.GetCurrentStatement();

            // 튜닝하는 동안 사용자가 문장을 고쳤으면 옛 범위에 덮어쓰지 않는다.
            if (current is null || current.Text != target.Text || current.Range != target.Range)
            {
                chat.AddAssistantText(StatementChangedText(command));
                return (null, null);
            }

            var snapshot = editor.GetActiveDocument();
            fullText = snapshot?.Text;
            originTitle = snapshot?.Title;
            profile = snapshot?.ConnectionProfileId;
        }

        if (previewEdit is null)
        {
            chat.AddAssistantText("비교 창을 쓸 수 없어 제안을 새 탭에 넣지 않았습니다.");
            return (null, null);
        }

        var edit = new TextEdit(target.Range, MatchTerminator(target.Text, rewrite.Sql)) { Description = (command?.ProposalLabel ?? ProposalLabelTune) + rewrite.Label };
        var finalText = await previewEdit(edit, target.Text, ct).ConfigureAwait(true);
        if (finalText is null)
        {
            chat.AddAssistantText("제안을 받아들이지 않았습니다.");
            return (false, null);
        }

        var title = command is null ? TuneTitle(originTitle) : SuffixedTitle(originTitle, command.TabSuffix);
        var text = ApplyToFullText(fullText, target, finalText);
        if (tabs is not null)
        {
            if (_tuneTabId is { } existing && tabs.ReplaceText(existing, text) && tabs.Activate(existing))
            {
                // 같은 대화에서 다시 받아들인 제안: 열려 있는 (튜닝) 탭의 글만 바꾸고 그 탭을 보인다.
            }
            else
            {
                _tuneTabId = tabs.OpenText(title, text, startTab);
            }

            // 원래 탭의 바인드 값을 (튜닝) 탭에 옮긴다(탭을 다시 쓴 경우도 같다). 시작 탭이 닫혔으면 복사하지 않는다.
            if (startTab is { } from && _tuneTabId is { } tuned)
            {
                tabs.CopyBinds(from, tuned);
            }
        }
        else
        {
            openTab(title, text, profile);
        }

        chat.AddAssistantText($"제안을 새 탭 「{title}」 에 넣었습니다. 원래 탭은 그대로입니다.");
        return (true, finalText);
    }

    /// <summary>원래 탭 글에서 <paramref name="target"/> 자리만 <paramref name="replacement"/> 로 바꾼 글. 원래 글을 모르거나 자리가 맞지 않으면 바꾼 문장만.</summary>
    private static string ApplyToFullText(string? fullText, SqlStatement target, string replacement)
    {
        var range = target.Range;
        return fullText is not null && range.End <= fullText.Length && string.CompareOrdinal(fullText, range.Start, target.Text, 0, target.Text.Length) == 0
            ? string.Concat(fullText.AsSpan(0, range.Start), replacement, fullText.AsSpan(range.End))
            : replacement;
    }

    /// <summary>끝의 <c>;</c> 를 원문과 같게 맞춘다(원문 범위가 <c>;</c> 를 포함하지 않으면 뺀다).</summary>
    private static string MatchTerminator(string original, string replacement)
    {
        var text = replacement.Trim();
        var originalHasSemicolon = original.TrimEnd().EndsWith(';');
        var replacementHasSemicolon = text.EndsWith(';');
        return originalHasSemicolon == replacementHasSemicolon ? text
            : originalHasSemicolon ? text + ";"
            : text.TrimEnd(';').TrimEnd();
    }
}
