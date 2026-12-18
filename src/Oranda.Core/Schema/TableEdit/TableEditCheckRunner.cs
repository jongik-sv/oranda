using Oranda.Core.Metadata;
using Oranda.Core.Sessions;

namespace Oranda.Core.Schema.TableEdit;

/// <summary>
/// 검사 계획을 <see cref="ITableEditChecks"/> 로 돌려 판정 목록을 만든다(검사마다 시간 제한, 넘거나 읽기 실패 = ⚠ 「확인 못 함」).
/// 걸리지 않은 검사는 같은 <see cref="CheckCode"/> 의 <see cref="CheckSeverity.Ok"/> 줄(건수 0)로 남긴다(설계 10장 ✔ 항목별 한 줄).
/// </summary>
public static class TableEditCheckRunner
{
    /// <summary>판정 목록(✖ → ⚠ → ✔ 순서, 같은 판정 안은 계획 순서). 사용자 취소(<paramref name="ct"/>)는 그대로 던진다.</summary>
    /// <param name="table">검사할 테이블(지금 이름). 새 테이블은 만들 이름(소유자로 이름 겹침을 묻는다)</param>
    public static async Task<IReadOnlyList<CheckFinding>> RunAsync(
        TableEditCheckPlan plan, DbObjectRef table, ITableEditChecks checks, ISession session, TableEditCheckOptions options, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(checks);
        ArgumentNullException.ThrowIfNull(options);

        var results = new List<CheckFinding>(plan.Findings);
        foreach (var check in plan.Checks)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(options.Timeout);
            try
            {
                if (await RunOneAsync(check, table, checks, session, options, timeout.Token).ConfigureAwait(false) is { } finding)
                {
                    results.Add(finding);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                results.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.NotChecked, check.RowKey) { Subject = check.Subject, Detail = "timeout" });
            }
#pragma warning disable CA1031 // 검사 읽기는 어떤 이유로 실패해도 ⚠ 「확인 못 함」으로 남기고 다음 검사를 한다(설계 4장: 검사가 실행을 막지 않음).
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                results.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.NotChecked, check.RowKey) { Subject = check.Subject, Detail = ex.Message });
            }
        }

        return [.. results.OrderBy(f => f.Severity switch { CheckSeverity.Block => 0, CheckSeverity.Warning => 1, _ => 2 })];
    }

    private static async Task<CheckFinding?> RunOneAsync(
        TableEditCheck check, DbObjectRef table, ITableEditChecks checks, ISession s, TableEditCheckOptions options, CancellationToken ct)
    {
        switch (check.Kind)
        {
            case TableEditCheckKind.Overflow:
                return Counted(check, await checks.OverflowCountAsync(s, table, check.Column!, check.Target!, ct).ConfigureAwait(false),
                    TableEditCheckSql.OverflowWhere(check.Column!, check.Target!), table);
            case TableEditCheckKind.NonNull:
                return Counted(check, await checks.NonNullCountAsync(s, table, check.Column!, ct).ConfigureAwait(false),
                    TableEditCheckSql.NonNullWhere(check.Column!), table);
            case TableEditCheckKind.Nulls:
                return Counted(check, await checks.NullCountAsync(s, table, check.Column!, ct).ConfigureAwait(false),
                    TableEditCheckSql.NullWhere(check.Column!), table);
            case TableEditCheckKind.Rows:
                return Counted(check, await checks.CountRowsAsync(s, table, ct).ConfigureAwait(false), null, table);
            case TableEditCheckKind.DuplicateKeys:
                return Counted(check, await checks.DuplicateKeyCountAsync(s, table, check.Columns, ct).ConfigureAwait(false),
                    TableEditCheckSql.DuplicateWhere(table, check.Columns), table);
            case TableEditCheckKind.Orphans:
                return Counted(check,
                    await checks.OrphanCountAsync(s, table, check.Columns, check.ReferencedTable!, check.ReferencedColumns, ct).ConfigureAwait(false),
                    TableEditCheckSql.OrphanWhere(check.Columns, check.ReferencedTable!, check.ReferencedColumns), table);
            case TableEditCheckKind.CheckViolations:
                return Counted(check, await checks.CheckViolationCountAsync(s, table, check.Condition!, ct).ConfigureAwait(false),
                    TableEditCheckSql.CheckViolationWhere(check.Condition!), table);
            case TableEditCheckKind.Expression:
                {
                    var preview = await checks.PreviewExpressionAsync(s, table, check.Expression!, check.Columns, options.PreviewRows, ct).ConfigureAwait(false);
                    return Judged(check, preview.Error);
                }

            case TableEditCheckKind.ExpressionSyntax:
                return Judged(check, await checks.ValidateExpressionAsync(s, table.Owner, check.ColumnDrafts, check.Expression!, ct).ConfigureAwait(false));
            case TableEditCheckKind.NameExists:
                {
                    var exists = await checks.NameExistsAsync(s, table.Owner, check.Name!, check.NameKind, table, ct).ConfigureAwait(false);
                    return new CheckFinding(exists ? CheckSeverity.Block : CheckSeverity.Ok, check.Code, check.RowKey) { Subject = check.Subject };
                }

            case TableEditCheckKind.Dependents:
                {
                    var dependents = await checks.DependentsAsync(s, table, ct).ConfigureAwait(false);
                    return dependents.Count == 0
                        ? null
                        : new CheckFinding(CheckSeverity.Warning, check.Code, check.RowKey) { Subject = check.Subject, Dependents = dependents };
                }

            case TableEditCheckKind.TableRewrite:
                {
                    var rows = await checks.NumRowsAsync(s, table, ct).ConfigureAwait(false);
                    return new CheckFinding(CheckSeverity.Warning, check.Code, check.RowKey)
                    {
                        Subject = check.Subject, Count = rows, Detail = rows is null ? "unknown" : null,
                    };
                }

            case TableEditCheckKind.LargeTable:
                {
                    var rows = await checks.NumRowsAsync(s, table, ct).ConfigureAwait(false);
                    var large = rows is null || rows >= options.LargeTableRows; // 통계가 없으면 크기를 모름 → ⚠
                    return new CheckFinding(large ? CheckSeverity.Warning : CheckSeverity.Ok, check.Code, check.RowKey)
                    {
                        Subject = check.Subject, Count = rows, Detail = rows is null ? "unknown" : null,
                    };
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(check), check.Kind, null);
        }
    }

    private static CheckFinding Counted(TableEditCheck check, long count, string? where, DbObjectRef table) =>
        new(count > 0 ? CheckSeverity.Block : CheckSeverity.Ok, check.Code, check.RowKey)
        {
            Subject = check.Subject,
            Count = count,
            ViewRowsSql = count > 0 && where is not null ? TableEditCheckSql.RowsSql(table, where) : null,
        };

    private static CheckFinding Judged(TableEditCheck check, string? error) =>
        new(error is null ? CheckSeverity.Ok : CheckSeverity.Block, check.Code, check.RowKey) { Subject = check.Subject, Detail = error };
}
