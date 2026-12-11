using System;
using System.Collections.Generic;
using System.Linq;
using Oranda.Core.Grid;
using Oranda.Language.Editing;

namespace Oranda.App.Features.DataTransfer;

/// <summary>
/// INSERT 내보내기의 결과 출처 확인(2026-12-11): 집계·GROUP BY·DISTINCT·조인·인라인 뷰·WITH·집합 연산·계산식 열 결과는 대상 표를 짐작하지 않고 사람(또는 에이전트)이 정하게 한다.
/// 막지는 않는다 — 합계를 다른 표에 넣거나 조인 결과로 새 표를 채우는 일도 있다. 판정은 원래 문장 글(<see cref="ResultOriginAnalyzer"/>)과 그리드 열의 기준 표로 한다.
/// 서버에 보낼 글(<see cref="ExportSource.QueryInColumnOrder"/>)은 인라인 뷰로 감쌀 수 있으므로 판정에 쓰지 않는다.
/// </summary>
internal static class ExportOrigin
{
    /// <summary>문장 글과 그리드 열로 출처를 가린다. 글이 없으면 확인 필요(<see cref="ResultOriginReasons.Unknown"/>).</summary>
    public static ResultOrigin Of(string? statement, IReadOnlyList<ResultColumn>? columns)
    {
        var origin = ResultOriginAnalyzer.Analyze(statement);

        // 글로는 표 하나인데 드라이버가 알려 준 기준 표가 둘 이상이면(뷰 등) 여러 테이블 결과로 본다.
        if (!origin.IsDerived && columns is not null
            && columns.Select(c => c.BaseTable).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
        {
            origin = origin with { Reasons = ResultOriginReasons.Join, Table = null };
        }

        return origin;
    }

    /// <summary>모든 결과 내보내기의 결과 하나: 정해 둔 출처, 없으면 그 결과의 문장(주석용 글 → 다시 읽을 질의)과 그리드 열로.</summary>
    public static ResultOrigin Of(ExportResultItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Origin ?? Of(item.StatementText ?? item.Source?.Query.Text, item.Grid.Columns);
    }

    /// <summary>이유 글(「집계(SUM)·GROUP BY·여러 테이블(조인)」). 이유가 없으면 빈 글.</summary>
    public static string Reasons(ResultOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var parts = new List<string>();
        if (origin.Has(ResultOriginReasons.Aggregate))
        {
            parts.Add(ExportText.ReasonAggregate(Names(origin)));
        }

        if (origin.Has(ResultOriginReasons.GroupBy))
        {
            parts.Add("GROUP BY");
        }

        if (origin.Has(ResultOriginReasons.Distinct))
        {
            parts.Add("DISTINCT");
        }

        if (origin.Has(ResultOriginReasons.Join))
        {
            parts.Add(ExportText.ReasonJoin);
        }

        if (origin.Has(ResultOriginReasons.Subquery))
        {
            parts.Add(ExportText.ReasonSubquery);
        }

        if (origin.Has(ResultOriginReasons.With))
        {
            parts.Add(ExportText.ReasonWith);
        }

        if (origin.Has(ResultOriginReasons.SetOperation))
        {
            parts.Add(ExportText.ReasonSetOperation(origin.SetOperator ?? "UNION"));
        }

        if (origin.Has(ResultOriginReasons.Computed))
        {
            parts.Add(ExportText.ReasonComputed);
        }

        if (origin.Has(ResultOriginReasons.Unknown))
        {
            parts.Add(ExportText.ReasonUnknown);
        }

        return string.Join(ExportText.ReasonSeparator, parts);
    }

    /// <summary>
    /// INSERT 파일의 주석 글(<c>-- </c> 는 쓰기기가 붙인다): 「원본: 합계·여러 테이블 결과(SUM, GROUP BY, 조인) — 대상 테이블은 사용자가 지정함」.
    /// 표 하나의 결과면 null.
    /// </summary>
    public static string? Comment(ResultOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        if (!origin.IsDerived)
        {
            return null;
        }

        var kinds = new List<string>();
        var codes = new List<string>();
        void Kind(string kind)
        {
            if (!kinds.Contains(kind, StringComparer.Ordinal))
            {
                kinds.Add(kind);
            }
        }

        if (origin.Has(ResultOriginReasons.Aggregate) || origin.Has(ResultOriginReasons.GroupBy))
        {
            Kind(ExportText.KindSummary);
            codes.AddRange(origin.Aggregates);
            if (origin.Has(ResultOriginReasons.GroupBy))
            {
                codes.Add("GROUP BY");
            }
        }

        if (origin.Has(ResultOriginReasons.Distinct))
        {
            Kind(ExportText.KindDistinct);
            codes.Add("DISTINCT");
        }

        if (origin.Has(ResultOriginReasons.Join) || origin.Has(ResultOriginReasons.Subquery) || origin.Has(ResultOriginReasons.With))
        {
            Kind(ExportText.KindTables);
            if (origin.Has(ResultOriginReasons.Join))
            {
                codes.Add(ExportText.CodeJoin);
            }

            if (origin.Has(ResultOriginReasons.Subquery))
            {
                codes.Add(ExportText.ReasonSubquery);
            }

            if (origin.Has(ResultOriginReasons.With))
            {
                codes.Add("WITH");
            }
        }

        if (origin.Has(ResultOriginReasons.SetOperation))
        {
            Kind(ExportText.KindSetOperation);
            codes.Add(origin.SetOperator ?? "UNION");
        }

        if (origin.Has(ResultOriginReasons.Computed))
        {
            Kind(ExportText.KindComputed);
            codes.Add(ExportText.ReasonComputed);
        }

        if (origin.Has(ResultOriginReasons.Unknown))
        {
            Kind(ExportText.KindUnknown);
        }

        return ExportText.DerivedComment(string.Join("·", kinds), string.Join(", ", codes));
    }

    /// <summary>
    /// 열 목록 한 줄씩: 「결과 열 ← 원본 식」(예 <c>TOTAL_QTY ← SUM(D.CSM_QTY)</c>). 결과 열 이름은 SELECT 항목 수와 그리드 열 수가 같고 <c>*</c> 가 없으면 그리드 열 이름,
    /// 아니면 별칭·열 이름. 열 그대로이고 이름이 같으면 이름만 적는다.
    /// </summary>
    public static IReadOnlyList<string> ColumnLines(ResultOrigin origin, IReadOnlyList<ResultColumn>? columns)
    {
        ArgumentNullException.ThrowIfNull(origin);
        var items = origin.Items;
        var mapped = columns is not null && items.Count == columns.Count && !items.Any(i => i.IsStar);
        var lines = new List<string>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var label = mapped ? columns![i].Name : item.Label;
            if (item.IsStar || label is null)
            {
                lines.Add(item.Source);
                continue;
            }

            var bare = item.Source.Contains('.', StringComparison.Ordinal) ? item.Source[(item.Source.LastIndexOf('.') + 1)..] : item.Source;
            lines.Add(item.IsPlainColumn && string.Equals(bare.Trim('"'), label, StringComparison.OrdinalIgnoreCase) && bare == item.Source
                ? label
                : label + " ← " + item.Source);
        }

        return lines;
    }

    private static string Names(ResultOrigin origin) => string.Join(", ", origin.Aggregates);
}
