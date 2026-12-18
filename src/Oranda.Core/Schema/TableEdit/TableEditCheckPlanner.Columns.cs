using System.Globalization;
using Oranda.Core.Metadata;

namespace Oranda.Core.Schema.TableEdit;

public static partial class TableEditCheckPlanner
{
    // 검사 계획 세우기 중 열 판정: 새 열의 기능 지원, 바뀐 열의 형식 변경·넘침·NULL 검사, 식이 쓰는 열.
    private sealed partial class Planner
    {
        /// <summary>새 열의 신원·숨김·도메인 지원(설계 18.5·18.8).</summary>
        private void ColumnFeatures(ColumnDraft c)
        {
            if (c.Identity is not null)
            {
                Unsupported(TableEditFeature.IdentityColumn, c.RowKey, c.Name);
                if (dialect.NormalizeDefault(c.DefaultValue) is not null)
                {
                    // 신원 열에는 기본값을 못 준다(ORA-30665). 문장에서 소리 없이 빼지 않고 막는다.
                    Invalid(c.RowKey, c.Name, "identityDefault");
                }
            }

            if (c.IsInvisible)
            {
                Unsupported(TableEditFeature.InvisibleColumn, c.RowKey, c.Name);
            }

            if (!string.IsNullOrWhiteSpace(c.Domain))
            {
                Unsupported(TableEditFeature.DomainColumn, c.RowKey, c.Name);
            }
        }

        private void ModifiedColumn(ColumnDiff d, List<ColumnDraft> liveColumns, HashSet<string> addedOrRenamed)
        {
            var (o, e) = (d.Original!, d.Edited!);
            if (d.Changes.HasFlag(ColumnChange.Name))
            {
                Unsupported(TableEditFeature.RenameColumn, d.RowKey, e.Name);
            }

            if (d.Changes.HasFlag(ColumnChange.Identity))
            {
                Unsupported(TableEditFeature.IdentityColumn, d.RowKey, e.Name);
                if (!o.IsIdentityColumn && e.IsIdentityColumn)
                {
                    // 일반 열 → 신원 열은 빈 테이블에서도 ORA-30673(설계 12.1).
                    Invalid(d.RowKey, o.Name, "identityFromPlain");
                }
                else if (o.IsIdentityUnknown && e.Identity is not null)
                {
                    // 원본 속성을 몰라 바뀐 옵션만 쓸 수 없다(START WITH 를 다시 쓰면 키가 겹친다). 신원 없애기만 된다.
                    Invalid(d.RowKey, o.Name, "identityUnknown");
                }
            }

            if (o.IsIdentityColumn && e.IsIdentityColumn && (d.Changes & (ColumnChange.Nullable | ColumnChange.Default)) != 0)
            {
                // 신원 열은 늘 NOT NULL 이고 기본값을 못 준다(ORA-30665·ORA-30673). 신원을 없애면서 바꾸는 것은 된다(DROP IDENTITY 가 먼저).
                Invalid(d.RowKey, o.Name, "identityNullDefault");
            }

            if (d.Changes.HasFlag(ColumnChange.Invisible))
            {
                Unsupported(TableEditFeature.InvisibleColumn, d.RowKey, e.Name);
                Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.ColumnOrderChanges, d.RowKey) { Subject = o.Name });
            }

            if (d.Changes.HasFlag(ColumnChange.Domain))
            {
                Unsupported(TableEditFeature.DomainColumn, d.RowKey, e.Name);
            }

            if (d.Changes.HasFlag(ColumnChange.VirtualExpression))
            {
                if (e.IsVirtual)
                {
                    if (!o.IsVirtual)
                    {
                        Unsupported(TableEditFeature.VirtualColumn, d.RowKey, e.Name);
                    }

                    Expression(d.RowKey, e, liveColumns, addedOrRenamed);
                }

                if (o.IsVirtual != e.IsVirtual || !dialect.SupportsVirtualColumnModify)
                {
                    Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.VirtualRecreated, d.RowKey) { Subject = o.Name });
                    if (!o.IsVirtual)
                    {
                        Irreversible(d.RowKey, o.Name);
                    }
                }
            }

            if (o.IsVirtual && !e.IsVirtual && !e.IsNullable && dialect.NormalizeDefault(e.DefaultValue) is null)
            {
                // 가상 → 일반은 DROP + ADD: 기본값 없는 NOT NULL 새 열과 같다.
                Checks.Add(new TableEditCheck(TableEditCheckKind.Rows, CheckCode.NullRows, d.RowKey, e.Name));
            }

            if (d.Changes.HasFlag(ColumnChange.Type) && !o.IsVirtual && !e.IsVirtual)
            {
                var target = e with { CharSemantics = e.CharSemantics ?? o.CharSemantics };
                switch (TypeChange(o, target))
                {
                    case TypeChangeKind.Shrink:
                        Checks.Add(new TableEditCheck(TableEditCheckKind.Overflow, CheckCode.Overflow, d.RowKey, o.Name) { Column = o.Name, Target = target });
                        break;
                    case TypeChangeKind.NeedsEmpty:
                        Checks.Add(new TableEditCheck(TableEditCheckKind.NonNull, CheckCode.IncompatibleTypeChange, d.RowKey, o.Name) { Column = o.Name, Target = target });
                        break;
                }
            }

            if (d.Changes.HasFlag(ColumnChange.Nullable) && !e.IsNullable)
            {
                Checks.Add(new TableEditCheck(TableEditCheckKind.Nulls, CheckCode.NullRows, d.RowKey, o.Name) { Column = o.Name });
            }
        }

        private enum TypeChangeKind
        {
            Safe,
            Shrink,
            NeedsEmpty,
        }

        private static TypeChangeKind TypeChange(ColumnDraft o, ColumnDraft e)
        {
            var (from, to) = (ColumnTypeText.Family(o.DataType), ColumnTypeText.Family(e.DataType));
            if (!SameFamily(from, to))
            {
                // DATE → TIMESTAMP(·LTZ) 는 데이터가 있어도 된다(Oracle). 나머지 계열 바꾸기는 빈 열만.
                return from == "DATE" && to is "TIMESTAMP" or "TIMESTAMP LTZ" ? TypeChangeKind.Safe : TypeChangeKind.NeedsEmpty;
            }

            if (to.StartsWith("TIMESTAMP", StringComparison.Ordinal) || to.StartsWith("INTERVAL", StringComparison.Ordinal))
            {
                // 소수 초·선행 정밀도를 줄이면 데이터가 있으면 안 된다(ORA-30082).
                var before = Numbers().Matches(ColumnTypeText.Canonical(o)).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
                var after = Numbers().Matches(ColumnTypeText.Canonical(e)).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
                return before.Count != after.Count || before.Zip(after).Any(p => p.Second < p.First) ? TypeChangeKind.NeedsEmpty : TypeChangeKind.Safe;
            }

            switch (to)
            {
                case "VARCHAR2" or "CHAR" or "NVARCHAR2" or "NCHAR" or "RAW":
                    {
                        var oldLength = o.Length ?? (from is "CHAR" or "NCHAR" ? 1 : int.MaxValue);
                        var newLength = e.Length ?? (to is "CHAR" or "NCHAR" ? 1 : int.MaxValue);
                        if (from != to && (newLength != oldLength || o.CharSemantics != e.CharSemantics))
                        {
                            // CHAR ↔ VARCHAR2 는 크기를 그대로 둘 때만 데이터가 있어도 된다.
                            return TypeChangeKind.NeedsEmpty;
                        }

                        var narrower = newLength < oldLength
                                       || (o.CharSemantics == CharSemantics.Characters && e.CharSemantics == CharSemantics.Bytes);
                        return narrower ? TypeChangeKind.Shrink : TypeChangeKind.Safe;
                    }

                case "NUMBER":
                    {
                        if (o.Precision is null && o.Scale is null)
                        {
                            return e.Precision is null && e.Scale is null ? TypeChangeKind.Safe : TypeChangeKind.NeedsEmpty;
                        }

                        var smaller = (e.Precision ?? 38) < (o.Precision ?? 38) || (e.Scale ?? 0) < (o.Scale ?? 0);
                        return smaller ? TypeChangeKind.NeedsEmpty : TypeChangeKind.Safe;
                    }

                case "FLOAT":
                    return (e.Precision ?? 126) < (o.Precision ?? 126) ? TypeChangeKind.NeedsEmpty : TypeChangeKind.Safe;
                default:
                    return TypeChangeKind.Safe;
            }
        }

        private static bool SameFamily(string a, string b) =>
            a == b || (a is "VARCHAR2" or "CHAR" && b is "VARCHAR2" or "CHAR") || (a is "NVARCHAR2" or "NCHAR" && b is "NVARCHAR2" or "NCHAR");

        /// <summary>같은 편집에서 지우는 열을 식이 쓰면 ✖(가상 열·CHECK 를 만든 뒤 열 지우기가 ORA-54031·ORA-12991 로 실패해 반쪽이 된다).</summary>
        private bool UsesDroppedColumn(string rowKey, string subject, string? expression)
        {
            var dropped = TableEditExpression.Names(expression).FirstOrDefault(_droppedNames.Contains);
            if (dropped is null)
            {
                return false;
            }

            Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.InvalidDefinition, rowKey) { Subject = subject, Detail = "droppedColumn:" + dropped });
            return true;
        }

        /// <summary>가상 식 계산(지금 있는 열만 쓰면 5줄 미리보기, 새 열·이름 바꾼 열을 쓰면 「실행 뒤에 확인」).</summary>
        private void Expression(string rowKey, ColumnDraft column, List<ColumnDraft> liveColumns, HashSet<string> addedOrRenamed)
        {
            if (UsesDroppedColumn(rowKey, column.Name, column.VirtualExpression))
            {
                return;
            }

            var used = TableEditExpression.Names(column.VirtualExpression)
                .Select(n => liveColumns.FirstOrDefault(c => c.RowKey != rowKey && string.Equals(c.Name, n, StringComparison.Ordinal)))
                .OfType<ColumnDraft>()
                .ToList();
            if (used.Any(c => addedOrRenamed.Contains(c.RowKey)))
            {
                Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.NotChecked, rowKey) { Subject = column.Name, Detail = "afterRun" });
                return;
            }

            Checks.Add(new TableEditCheck(TableEditCheckKind.Expression, CheckCode.ExpressionFails, rowKey, column.Name)
            {
                Expression = column.VirtualExpression, Columns = [.. used.Select(c => c.Name)],
            });
        }
    }
}
