using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>인덱스 후보: 검토한 CREATE 문안을 새 탭에 글로만 넣는다(실행하지 않는다).</summary>
public sealed partial class AiTuningFlow
{
    /// <summary>대화 한 줄에 쓸 개수 글: 기존 인덱스 변형을 먼저, 새 인덱스를 뒤에(예 「2개(변형 1 · 새 인덱스 1)」).</summary>
    private static string CountText(IReadOnlyList<ReviewedIndex> kept)
    {
        var modify = kept.Count(r => r.Suggestion.IsModify);
        var created = kept.Count - modify;
        var parts = new List<string>();
        if (modify > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"변형 {modify}"));
        }

        if (created > 0)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"새 인덱스 {created}"));
        }

        return string.Create(CultureInfo.InvariantCulture, $"{kept.Count}개({string.Join(" · ", parts)})");
    }

    private const string IndexTabTitle = "AI 인덱스 후보";

    /// <summary>
    /// 인덱스 후보 글을 탭에 넣는다. 대화 하나에 탭 하나만 쓴다: 열려 있으면 그 탭의 글만 바꾸고(활성 탭은 그대로),
    /// 글이 같으면 건드리지 않으며, 사용자가 닫았으면 새로 연다. 실행은 하지 않는다.
    /// </summary>
    private void ShowIndexCandidates(string text, string count)
    {
        if (tabs is null)
        {
            openTab(IndexTabTitle, text, null);
            chat.AddAssistantText($"인덱스 후보 {count}를 새 탭에 넣었습니다. 실행은 하지 않았습니다.");
            return;
        }

        if (_indexTabId is { } existing && tabs.GetText(existing) is { } current)
        {
            if (current == text)
            {
                chat.AddAssistantText("인덱스 후보가 앞서 넣은 탭과 같아 그대로 두었습니다.");
                return;
            }

            if (tabs.ReplaceText(existing, text))
            {
                chat.AddAssistantText($"인덱스 후보 {count}로 「{IndexTabTitle}」 탭의 내용을 바꾸었습니다. 실행은 하지 않았습니다.");
                return;
            }
        }

        _indexTabId = tabs.OpenText(IndexTabTitle, text);
        chat.AddAssistantText($"인덱스 후보 {count}를 새 탭에 넣었습니다. 실행은 하지 않았습니다.");
    }

    /// <summary>
    /// 인덱스 후보 탭 글. 기존 인덱스를 바꾸는 안(modify)을 먼저, 새 인덱스(create)를 뒤에 둔다.
    /// 후보마다 받은 뒤 확인(<see cref="AiIndexReview"/>)의 줄이 붙고, 기존 인덱스가 이미 덮어 뺀 후보는 머리에 한 줄씩 남긴다.
    /// </summary>
    internal static string BuildIndexText(IReadOnlyList<ReviewedIndex> suggestions, IReadOnlyList<string> dropped, bool masked)
    {
        var text = new StringBuilder();
        text.AppendLine("-- AI 가 제안한 인덱스 후보입니다. Oranda 는 실행하지 않았습니다. 검토한 뒤 직접 실행하세요.");
        if (masked)
        {
            text.AppendLine("-- 설명 줄의 :v1 같은 표시는 가려서 보낸 리터럴 값의 자리표시입니다. CREATE 문의 값은 원래대로 되돌렸습니다.");
        }

        foreach (var line in dropped)
        {
            text.AppendLine("-- " + OneLine(line));
        }

        foreach (var reviewed in suggestions.OrderBy(r => r.Suggestion.IsModify ? 0 : 1))
        {
            var s = reviewed.Suggestion;
            text.AppendLine();
            text.AppendLine(s.IsModify && s.ExistingIndex is { Length: > 0 } existing
                ? $"-- 기존 {existing} ({string.Join(", ", s.ExistingColumns ?? [])}) → ({string.Join(", ", s.Columns)}) 로 변형"
                : s.IsModify
                    ? $"-- 변형(기존 인덱스 이름 없음 — DROP 대상을 확인하세요): {s.Table} ({string.Join(", ", s.Columns)})"
                    : $"-- 새 인덱스: {s.Table} ({string.Join(", ", s.Columns)})");
            text.AppendLine("-- " + OneLine(s.Rationale));
            if (!string.IsNullOrWhiteSpace(s.Risk))
            {
                text.AppendLine("-- 위험: " + OneLine(s.Risk));
            }

            foreach (var note in reviewed.Notes)
            {
                text.AppendLine("-- 확인: " + OneLine(note));
            }

            text.AppendLine(s.Ddl.Trim());
        }

        return text.ToString();
    }
}
