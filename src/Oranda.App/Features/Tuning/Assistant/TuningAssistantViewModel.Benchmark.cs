using Oranda.Core.Monitoring.Providers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.App.Features.MyBatisWorkspace.Save;
using Oranda.App.Shell;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Plans;
using CorePlan = Oranda.Core.Plans.ExecutionPlan;
using Oranda.Core.Sessions;
using Oranda.Core.Shell;
using Oranda.Core.Tuning;
using Oranda.Language.Tuning;

namespace Oranda.App.Features.Tuning.Assistant;

public sealed partial class TuningAssistantViewModel
{
    // ---- 벤치마크 ----

    /// <summary>벤치마크를 못 하는 이유(단추 툴팁). 할 수 있으면 null.</summary>
    public string? BenchmarkBlockedReason
    {
        get
        {
            if (!HasStatement)
            {
                return L("문장이 없습니다", "No statement");
            }

            if (!HasSession)
            {
                return L("접속이 없습니다", "No connection");
            }

            if (ResolveTuning() is null)
            {
                return L("튜닝 조회 서비스를 쓸 수 없습니다", "The tuning service is not available");
            }

            return BenchmarkRules.RejectReason(StatementText, LiteralTranslator.IsEnglish);
        }
    }

    public bool CanRunBenchmark => !IsBenchmarking && !IsAnalyzing && BenchmarkBlockedReason is null;

    public string BenchmarkTip => BenchmarkBlockedReason
        ?? L("원문과 체크한 변형을 SELECT 로만 실행해 잽니다(DB 에 쓰지 않습니다). 운영 접속이면 실행 전에 묻습니다.",
            "Runs the original and checked variants as SELECT only (nothing is written). Asks first on a production connection.");

    public string BenchmarkCaption =>
        F("{0} 회 평균 · SELECT 만 · v$mystat 전후 차이", "average of {0} runs · SELECT only · v$mystat before/after", Iterations);

    public bool BenchmarkEmpty => BenchmarkRows.Count == 0;

    public static string BenchmarkEmptyText => L("벤치마크할 변형을 위 목록에서 체크하고 「벤치마크 실행」 을 누르세요. 원문은 늘 첫 줄입니다.",
        "Check the variants to benchmark above and press Run benchmark. The original is always the first row.");

    partial void OnIterationsChanged(int value)
    {
        var clamped = Math.Clamp(value, BenchmarkRules.MinIterations, BenchmarkRules.MaxIterations);
        if (clamped != value)
        {
            Iterations = clamped;
            return;
        }

        OnPropertyChanged(nameof(BenchmarkCaption));
    }

    partial void OnIsBenchmarkingChanged(bool value) => OnPropertyChanged(nameof(CanRunBenchmark));

    // ---- 벤치마크 ----

    /// <summary>원문 + 체크한 재작성·힌트 변형(번호 순).</summary>
    public IReadOnlyList<BenchmarkRowItem> BuildCases()
    {
        var list = new List<BenchmarkRowItem>();
        if (StatementText is not { } original)
        {
            return list;
        }

        var baseSql = BenchmarkRules.Trim(original);
        list.Add(new BenchmarkRowItem(1, L("원문", "Original"), baseSql, BenchmarkSource.Original));
        foreach (var r in RewriteItems.Where(r => r.IsChecked && r.CanCheck))
        {
            var label = r.Advice.ShortLabel.Length > 0 ? r.Advice.ShortLabel : r.Title;
            list.Add(new BenchmarkRowItem(list.Count + 1, label, BenchmarkRules.Trim(r.Advice.Candidate.Sql), BenchmarkSource.Rewrite));
        }

        foreach (var h in HintItems.Where(h => h.IsChecked && h.CanCheck))
        {
            if (HintAdvisor.Apply(baseSql, h.Advice.Hint) is { } hinted)
            {
                list.Add(new BenchmarkRowItem(list.Count + 1, h.Advice.Hint, hinted, BenchmarkSource.Hint));
            }
        }

        return list;
    }

    /// <summary>
    /// 벤치마크: 원문 + 체크한 변형을 <see cref="Iterations"/> 번씩(한 번에 1 회씩 불러 최소·최대·진행을 안다). SELECT 가 아니면 거부, 운영 접속이면 먼저 묻는다.
    /// 결과 행 수가 원문과 다르면 그 변형이 끝나는 즉시 경고하고 「가장 나음」 에서 뺀다.
    /// </summary>
    public async Task RunBenchmarkAsync(CancellationToken ct = default)
    {
        if (IsBenchmarking)
        {
            return;
        }

        if (BenchmarkBlockedReason is { } blocked)
        {
            StatusText = L("벤치마크하지 않습니다: ", "Benchmark refused: ") + blocked;
            return;
        }

        var session = _input!.Session!;
        var tuning = ResolveTuning()!;
        var cases = BuildCases();
        if (session.Profile.Environment == ConnectionEnvironment.Production)
        {
            var question = F("운영 접속({0})에서 SELECT {1}개를 {2}회씩 실행합니다. DB 에 쓰지 않지만 서버 자원을 씁니다. 계속할까요?",
                    "This runs {1} SELECT statements {2} times each on the production connection {0}. Nothing is written, but it uses server resources. Continue?",
                session.Profile.Name, cases.Count, Iterations);
            if (Confirm is null || !await Confirm(question, ct).ConfigureAwait(true))
            {
                StatusText = L("운영 접속 벤치마크를 취소했습니다.", "Benchmark on production cancelled.");
                return;
            }
        }

        BenchmarkRows.Clear();
        foreach (var c in cases)
        {
            BenchmarkRows.Add(c);
        }

        var n = Iterations;
        _benchmarkCts?.Dispose();
        _benchmarkCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = _benchmarkCts.Token;
        IsBenchmarking = true;
        BenchmarkFinishedText = string.Empty;
        Raise();
        var clock = Stopwatch.StartNew();
        var stopped = false;
        try
        {
            for (var i = 0; i < cases.Count && !stopped; i++)
            {
                var row = cases[i];
                if (BenchmarkRules.RejectReason(row.Sql, LiteralTranslator.IsEnglish) is { } reason)
                {
                    row.State = BenchmarkRowState.Rejected;
                    row.VerdictText = reason;
                    continue;
                }

                row.State = BenchmarkRowState.Running;
                var physical = 0L;
                var logical = 0L;
                for (var it = 1; it <= n; it++)
                {
                    BenchmarkProgress = F("변형 {0}/{1} · 반복 {2}/{3}", "variant {0}/{1} · run {2}/{3}", i + 1, cases.Count, it, n);
                    row.VerdictText = F("반복 {0}/{1}", "run {0}/{1}", it, n);
                    try
                    {
                        var r = await tuning.RunBenchmarkAsync(session, new BenchmarkCase(row.Label, row.Sql), 1, token).ConfigureAwait(true);
                        row.ElapsedSamples.Add(r.Elapsed.TotalMilliseconds);
                        logical += r.LogicalReads;
                        physical += r.PhysicalReads;
                        row.Rows = r.Rows;
                        row.PlanHash = r.PlanHashValue ?? row.PlanHash;
                        row.LogicalReads = logical / it;
                        row.PhysicalReads = physical / it;
                        row.ShowMeasures();
                    }
                    catch (OperationCanceledException)
                    {
                        row.State = BenchmarkRowState.Cancelled;
                        row.VerdictText = L("취소됨", "Cancelled");
                        stopped = true;
                        break;
                    }
                    catch (NotSupportedException)
                    {
                        row.State = BenchmarkRowState.Failed;
                        row.VerdictText = L("이 접속에서는 벤치마크를 지원하지 않습니다", "Benchmark is not supported on this connection");
                        stopped = true;
                        break;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        row.State = BenchmarkRowState.Failed;
                        row.VerdictText = L("실패: ", "Failed: ") + MonitorRows.FirstLine(ex.Message);
                        break;
                    }
                }

                if (row.State == BenchmarkRowState.Running)
                {
                    row.Elapsed = TimeSpan.FromMilliseconds(row.ElapsedSamples.Average());
                    row.ShowMeasures();
                    row.State = BenchmarkRowState.Done;
                    row.VerdictText = row.IsBaseline ? L("기준", "Baseline") : string.Empty;
                    // 원문과 행 수가 다르면 끝나는 즉시 경고
                    if (!row.IsBaseline && cases[0].State == BenchmarkRowState.Done && row.Rows != cases[0].Rows)
                    {
                        row.IsRowsMismatch = true;
                        row.VerdictText = RowDeltaText(row.Rows - cases[0].Rows);
                    }

                    UpdateBars(cases);
                }
            }

            foreach (var rest in cases.Where(c => c.State == BenchmarkRowState.Pending))
            {
                rest.State = BenchmarkRowState.Cancelled;
                rest.VerdictText = L("취소됨", "Cancelled");
            }

            ApplyVerdicts(cases);
            clock.Stop();
            BenchmarkFinishedText = F("{0:HH:mm:ss} 끝 · {1:0.0} s", "finished {0:HH:mm:ss} · {1:0.0} s", DateTime.Now, clock.Elapsed.TotalSeconds);
            StatusText = BenchmarkSummary(cases, n, stopped);
        }
        finally
        {
            BenchmarkProgress = string.Empty;
            IsBenchmarking = false;
            Raise();
        }
    }

    /// <summary>실행 중인 벤치마크를 멈춘다(지금 실행은 서비스가 취소한다).</summary>
    public void CancelBenchmark()
    {
        if (_benchmarkCts is { IsCancellationRequested: false } cts)
        {
            cts.Cancel();
        }
    }

    private static void UpdateBars(IReadOnlyList<BenchmarkRowItem> rows)
    {
        var max = rows.Where(r => r.Elapsed is not null).Select(r => r.Elapsed!.Value.TotalMilliseconds).DefaultIfEmpty(0).Max();
        foreach (var r in rows)
        {
            r.BarWidth = max > 0 && r.Elapsed is { } e ? Math.Max(2, BenchmarkRowItem.BarMax * e.TotalMilliseconds / max) : 0;
        }
    }

    private static void ApplyVerdicts(IReadOnlyList<BenchmarkRowItem> rows)
    {
        var verdicts = BenchmarkRules.Judge(rows.Select(r => new BenchmarkMeasure(r.State == BenchmarkRowState.Done ? r.Elapsed : null, r.LogicalReads, r.Rows)).ToList());
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            var v = verdicts[i];
            r.Verdict = v.Kind;
            if (r.State != BenchmarkRowState.Done)
            {
                continue; // 실패·거부·취소 글은 그대로
            }

            r.IsRowsMismatch = v.Kind == BenchmarkVerdictKind.RowMismatch;
            r.VerdictText = v.Kind switch
            {
                BenchmarkVerdictKind.Baseline => L("기준", "Baseline"),
                BenchmarkVerdictKind.Best => F("가장 나음 · {0:0.0} 배", "Best · {0:0.0}×", v.Ratio),
                BenchmarkVerdictKind.Faster => F("{0:0.0} 배", "{0:0.0}×", v.Ratio),
                BenchmarkVerdictKind.Slower => F("느림 · {0:0.0} 배", "Slower · {0:0.0}×", v.Ratio),
                BenchmarkVerdictKind.RowMismatch => RowDeltaText(v.RowDelta),
                _ => L("원문을 재지 못해 판정 안 함", "Not judged — the original was not measured"),
            };
        }
    }

    private static string RowDeltaText(long? delta) =>
        F("행 수 다름 ({0})", "Row count differs ({0})",
            delta is { } d ? (d > 0 ? "+" : "−") + Math.Abs(d).ToString("N0", CultureInfo.InvariantCulture) : "?");

    private string BenchmarkSummary(IReadOnlyList<BenchmarkRowItem> rows, int n, bool stopped)
    {
        var total = IndexItems.Count + RewriteItems.Count + HintItems.Count;
        var text = F("후보 {0} · 벤치마크 {1} 변형 × {2} 회", "{0} candidates · benchmark {1} variants × {2} runs", total, rows.Count, n);
        var best = rows.FirstOrDefault(r => r.IsBest);
        text += best is not null
            ? F(" · 가장 나음 = 변형 {0}", " · best = variant {0}", best.Number)
            : L(" · 원문보다 나은 변형이 없습니다", " · no variant beats the original");
        var mismatch = rows.Where(r => r.IsRowsMismatch).Select(r => r.Number.ToString(CultureInfo.InvariantCulture)).ToList();
        if (mismatch.Count > 0)
        {
            text += F(" (행 수가 다른 변형 {0} 은 판정에서 뺌)", " (variants {0} differ in row count and are excluded)", string.Join(", ", mismatch));
        }

        if (stopped)
        {
            text += L(" · 중간에 멈춤", " · stopped early");
        }

        return text;
    }
}
