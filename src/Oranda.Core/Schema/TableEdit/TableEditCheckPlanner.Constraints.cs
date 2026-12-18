using Oranda.Core.Metadata;

namespace Oranda.Core.Schema.TableEdit;

public static partial class TableEditCheckPlanner
{
    // 검사 계획 세우기 중 제약·인덱스 판정: 기존 데이터 검사, 기능 지원, 이름 겹침, 열 이름 중복.
    private sealed partial class Planner
    {
        /// <summary>제약을 만들거나 켤 때의 데이터 검사(지금 있는 열만).</summary>
        private void ConstraintData(string rowKey, ConstraintDraft c, HashSet<string> addedOrRenamed)
        {
            if (c.Kind == ConstraintKind.Check)
            {
                if (UsesDroppedColumn(rowKey, c.Name, c.Condition))
                {
                    return;
                }

                // CHECK 은 조건 글에 새 열·바꾼 이름이 나오면 지금 서버에서 셀 수 없다.
                var pending = edited.Columns.Where(col => addedOrRenamed.Contains(col.RowKey)).Select(col => col.Name).ToHashSet(StringComparer.Ordinal);
                if (TableEditExpression.Names(c.Condition).Any(pending.Contains))
                {
                    Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.NotChecked, rowKey) { Subject = c.Name, Detail = "afterRun" });
                    return;
                }
            }
            else if (c.ColumnKeys.Any(k => original.Column(k) is null || addedOrRenamed.Contains(k)))
            {
                // 새 열(아직 값 없음)·이름 바꾼 열이 낀 키는 실행 뒤에야 안다.
                return;
            }

            var columns = c.ColumnKeys.Select(k => original.Column(k)).OfType<ColumnDraft>().ToList();
            var names = columns.Select(col => col.Name).ToList();
            switch (c.Kind)
            {
                case ConstraintKind.PrimaryKey or ConstraintKind.Unique:
                    Checks.Add(new TableEditCheck(TableEditCheckKind.DuplicateKeys, CheckCode.DuplicateKeys, rowKey, c.Name) { Columns = names });
                    if (c.Kind == ConstraintKind.PrimaryKey)
                    {
                        foreach (var col in columns.Where(col => col.IsNullable))
                        {
                            Checks.Add(new TableEditCheck(TableEditCheckKind.Nulls, CheckCode.NullRows, rowKey, c.Name) { Column = col.Name });
                        }
                    }

                    break;
                case ConstraintKind.ForeignKey when c.ReferencedTable is not null && c.ReferencedColumns.Count == names.Count:
                    Checks.Add(new TableEditCheck(TableEditCheckKind.Orphans, CheckCode.OrphanRows, rowKey, c.Name)
                    {
                        Columns = names, ReferencedTable = c.ReferencedTable, ReferencedColumns = c.ReferencedColumns,
                    });
                    break;
                case ConstraintKind.Check when !string.IsNullOrWhiteSpace(c.Condition):
                    Checks.Add(new TableEditCheck(TableEditCheckKind.CheckViolations, CheckCode.CheckViolations, rowKey, c.Name) { Condition = c.Condition });
                    break;
            }
        }

        private void ConstraintFeatures(ConstraintDraft c, bool isNew)
        {
            if (c.Kind == ConstraintKind.ForeignKey && c.DeleteRule == DeleteRule.SetNull)
            {
                Unsupported(TableEditFeature.ForeignKeyOnDeleteSetNull, c.RowKey, c.Name);
            }

            if (isNew && !c.IsEnabled)
            {
                Unsupported(TableEditFeature.ConstraintEnableDisable, c.RowKey, c.Name);
            }
        }

        private void IndexFeatures(IndexDraft i)
        {
            if (i.Columns.Any(c => c.Descending))
            {
                Unsupported(TableEditFeature.DescendingIndex, i.RowKey, i.Name);
            }

            if (i.Kind == IndexKind.FunctionBased || i.Columns.Any(c => c.Expression is not null))
            {
                Unsupported(TableEditFeature.FunctionBasedIndex, i.RowKey, i.Name);
            }

            if (i.Kind == IndexKind.Bitmap)
            {
                Unsupported(TableEditFeature.BitmapIndex, i.RowKey, i.Name);
                if (i.IsUnique)
                {
                    Invalid(i.RowKey, i.Name, "uniqueBitmap");
                }
            }
        }

        /// <summary>새·바꾼 제약 이름: 편집 안에서 겹치면 ✖, 같은 편집에서 비운 이름이면 넘어가고, 아니면 서버에 묻는다. PK·UK 는 같은 이름 인덱스도.</summary>
        private void NamedConstraint(
            ConstraintDraft c, IReadOnlyList<ConstraintDraft> live, IEnumerable<IndexDraft> liveIndexes, HashSet<string> freed, HashSet<string> freedIndexes)
        {
            if (string.IsNullOrWhiteSpace(c.Name))
            {
                return;
            }

            if (live.Any(o => o.RowKey != c.RowKey && string.Equals(o.Name, c.Name, StringComparison.Ordinal)))
            {
                Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.NameExists, c.RowKey) { Subject = c.Name });
                return;
            }

            if (!freed.Contains(c.Name))
            {
                Checks.Add(Name(c.RowKey, c.Name, TableEditNameKind.Constraint));
            }

            if (c.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique && !freedIndexes.Contains(c.Name)
                && !liveIndexes.Any(i => string.Equals(i.Name, c.Name, StringComparison.Ordinal) && i.ConstraintName is not null))
            {
                Checks.Add(Name(c.RowKey, c.Name, TableEditNameKind.Index));
            }
        }

        private void NamedIndex(IndexDraft i, IReadOnlyList<IndexDraft> live, IEnumerable<ConstraintDraft> constraints, HashSet<string> freed)
        {
            if (string.IsNullOrWhiteSpace(i.Name))
            {
                return;
            }

            var clash = live.Any(o => o.RowKey != i.RowKey && string.Equals(o.Name, i.Name, StringComparison.Ordinal))
                        || constraints.Any(c => c.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique && string.Equals(c.Name, i.Name, StringComparison.Ordinal));
            if (clash)
            {
                Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.NameExists, i.RowKey) { Subject = i.Name });
            }
            else if (!freed.Contains(i.Name))
            {
                Checks.Add(Name(i.RowKey, i.Name, TableEditNameKind.Index));
            }
        }

        /// <summary>열 이름 겹침(열은 이 테이블 안 이름이라 서버에 묻지 않는다). 겹친 줄 가운데 <paramref name="blame"/> 인 줄에 ✖.</summary>
        private void DuplicateColumnNames(IReadOnlyList<ColumnDraft> live, Func<ColumnDraft, bool> blame)
        {
            foreach (var group in live.GroupBy(c => c.Name, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                foreach (var c in group.Where(blame))
                {
                    Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.NameExists, c.RowKey) { Subject = c.Name });
                }
            }
        }
    }
}
