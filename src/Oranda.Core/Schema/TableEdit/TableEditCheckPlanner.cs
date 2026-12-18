using System.Text.RegularExpressions;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;

namespace Oranda.Core.Schema.TableEdit;

/// <summary>
/// 편집 → 검사 계획(설계 10장 표의 ✖/⚠ 조건). 순수 판정이라 서버 없이 시험한다. 실제로 묻는 일은 <see cref="TableEditCheckRunner"/>.
/// 데이터 검사는 지금 서버에 있는 열만 쓴다(새 열·이름 바꾼 열이 낀 것은 실행 뒤에야 알 수 있어 건너뛴다).
/// 형식 변경 판정: 같은 계열(VARCHAR2·CHAR, NVARCHAR2·NCHAR, 같은 이름)에서 문자 길이를 줄이면 넘침 검사, 숫자 정밀도·소수를 줄이면
/// 데이터가 있으면 안 됨(Oracle ORA-01440·Tibero 7238 — 값이 맞아도 실패), 계열이 다르면 데이터가 있으면 안 됨.
/// </summary>
public static partial class TableEditCheckPlanner
{
    /// <summary>
    /// 기존 특수 테이블(GTT·IOT·외부·클러스터)에서 허용하지 않는 편집의 이유 키(설계 3장·18.10). GTT·IOT 는 주석·기본값·열 추가·지우기, 외부·클러스터는 주석·기본값만.
    /// </summary>
    public const string SpecialTableReasonKey = "tableEdit.unsupported.specialTable";

    [GeneratedRegex(@"\d+")]
    private static partial Regex Numbers();

    /// <summary>STORAGE 크기 글(<c>64K</c>, <c>1M</c>, 바이트 수).</summary>
    [GeneratedRegex(@"^\d+\s*[KMG]?$", RegexOptions.IgnoreCase)]
    private static partial Regex ExtentSize();

    public static TableEditCheckPlan Plan(TableDraft original, TableDraft edited, ITableEditDialect dialect, TableEditCheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(edited);
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(options);

        var p = new Planner(original, edited, dialect, options);
        if (edited.IsNewTable)
        {
            p.PlanNew();
        }
        else
        {
            var changes = TableDraftDiff.Compute(original, edited, dialect);
            if (changes.IsEmpty)
            {
                return TableEditCheckPlan.Empty;
            }

            p.PlanAlter(changes);
        }

        return p.Findings.Count == 0 && p.Checks.Count == 0 ? TableEditCheckPlan.Empty : new TableEditCheckPlan(p.Findings, p.Checks);
    }

    private sealed partial class Planner(TableDraft original, TableDraft edited, ITableEditDialect dialect, TableEditCheckOptions options)
    {
        public List<CheckFinding> Findings { get; } = [];

        public List<TableEditCheck> Checks { get; } = [];

        private HashSet<string> _droppedNames = new(StringComparer.Ordinal);

        public void PlanNew()
        {
            var columns = edited.Columns.Where(c => !c.IsDropped).ToList();
            var live = edited.Constraints.Where(c => !c.IsDropped).ToList();
            switch (edited.Kind)
            {
                case TableKind.Temporary:
                    Unsupported(TableEditFeature.TemporaryTable, TableDraft.TableRowKey, edited.Name);
                    foreach (var fk in live.Where(c => c.Kind == ConstraintKind.ForeignKey))
                    {
                        Invalid(fk.RowKey, fk.Name, "temporaryForeignKey");
                    }

                    if (!string.IsNullOrWhiteSpace(edited.Tablespace))
                    {
                        // GTT 는 임시 테이블스페이스를 쓰므로 문장에 넣지 않는다(설계 18.10) — 버린다고 알린다.
                        Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.SettingIgnored, TableDraft.TableRowKey)
                        {
                            Subject = edited.Tablespace.Trim(),
                            Detail = "temporaryTablespace",
                        });
                    }

                    break;
                case TableKind.Iot:
                    Unsupported(TableEditFeature.IndexOrganizedTable, TableDraft.TableRowKey, edited.Name);
                    if (!live.Any(c => c.Kind == ConstraintKind.PrimaryKey))
                    {
                        Invalid(TableDraft.TableRowKey, edited.Name, "iotWithoutPrimaryKey");
                    }

                    foreach (var bitmap in edited.Indexes.Where(i => !i.IsDropped && i.Kind == IndexKind.Bitmap))
                    {
                        // IOT 에 비트맵 인덱스는 매핑 테이블이 있어야 한다(ORA-28669) — 만들지 않는다.
                        Invalid(bitmap.RowKey, bitmap.Name, "iotBitmapIndex");
                    }

                    break;
                case TableKind.External or TableKind.Cluster or TableKind.ObjectTable:
                    Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.Unsupported, TableDraft.TableRowKey) { Subject = edited.Name, Detail = SpecialTableReasonKey });
                    break;
            }

            foreach (var c in columns)
            {
                ColumnFeatures(c);
            }

            NewStorage(columns);

            if (!string.IsNullOrWhiteSpace(edited.Name))
            {
                Checks.Add(Name(TableDraft.TableRowKey, edited.Name, TableEditNameKind.Table));
            }

            DuplicateColumnNames(columns, _ => true);
            foreach (var c in columns.Where(c => c.IsVirtual))
            {
                Unsupported(TableEditFeature.VirtualColumn, c.RowKey, c.Name);
                Checks.Add(new TableEditCheck(TableEditCheckKind.ExpressionSyntax, CheckCode.ExpressionFails, c.RowKey, c.Name)
                {
                    Expression = c.VirtualExpression, ColumnDrafts = columns,
                });
            }

            var constraints = edited.Constraints.Where(c => !c.IsDropped).ToList();
            foreach (var c in constraints)
            {
                ConstraintFeatures(c, isNew: true);
                if (!string.IsNullOrWhiteSpace(c.Name))
                {
                    NamedConstraint(c, constraints, edited.Indexes.Where(i => !i.IsDropped), [], []);
                }
            }

            var indexes = edited.Indexes.Where(i => !i.IsDropped && i.ConstraintName is null).ToList();
            foreach (var i in indexes)
            {
                IndexFeatures(i);
                NamedIndex(i, indexes, constraints, []);
            }
        }

        public void PlanAlter(TableDraftChanges changes)
        {
            var addedOrRenamed = changes.Columns.Where(d => d.State == DraftRowState.Added || d.Changes.HasFlag(ColumnChange.Name))
                .Select(d => d.RowKey).ToHashSet(StringComparer.Ordinal);
            // 테이블 이름 바꾸기의 의존 객체 검사가 열 지우기 것도 겸한다(같은 질의).
            var dependentsPlanned = changes.Renamed;
            var liveNames = edited.Columns.Where(c => !c.IsDropped && changes.StateOf(c.RowKey) != DraftRowState.Dropped).Select(c => c.Name)
                .ToHashSet(StringComparer.Ordinal);
            _droppedNames = changes.Columns.Where(d => d.State == DraftRowState.Dropped).Select(d => d.Original!.Name)
                .Where(n => !liveNames.Contains(n)).ToHashSet(StringComparer.Ordinal);

            SpecialTable(changes);
            if (changes.Renamed)
            {
                // 설계 18.1: 새 이름 겹침 ✖, 이 테이블을 쓰는 객체가 무효가 됨 ⚠.
                Unsupported(TableEditFeature.RenameTable, TableDraft.TableRowKey, edited.Name);
                Checks.Add(Name(TableDraft.TableRowKey, edited.Name, TableEditNameKind.Table));
                Checks.Add(new TableEditCheck(TableEditCheckKind.Dependents, CheckCode.DependentsInvalidated, TableDraft.TableRowKey, original.Name));
            }

            // 열
            var liveColumns = edited.Columns.Where(c => !c.IsDropped && changes.StateOf(c.RowKey) != DraftRowState.Dropped).ToList();
            DuplicateColumnNames(liveColumns, c => addedOrRenamed.Contains(c.RowKey));
            foreach (var d in changes.Columns)
            {
                switch (d.State)
                {
                    case DraftRowState.Added:
                        ColumnFeatures(d.Edited!);
                        AddedLob(d.Edited!);
                        if (d.Edited!.IsVirtual)
                        {
                            Unsupported(TableEditFeature.VirtualColumn, d.RowKey, d.Edited.Name);
                            Expression(d.RowKey, d.Edited, liveColumns, addedOrRenamed);
                        }
                        else if (!d.Edited.IsNullable && dialect.NormalizeDefault(d.Edited.DefaultValue) is null)
                        {
                            Checks.Add(new TableEditCheck(TableEditCheckKind.Rows, CheckCode.NullRows, d.RowKey, d.Edited.Name));
                        }

                        break;
                    case DraftRowState.Modified:
                        ModifiedColumn(d, liveColumns, addedOrRenamed);
                        break;
                    case DraftRowState.Dropped:
                        Irreversible(d.RowKey, d.Original!.Name);
                        if (!dependentsPlanned)
                        {
                            Checks.Add(new TableEditCheck(TableEditCheckKind.Dependents, CheckCode.Irreversible, TableDraft.TableRowKey, original.Name));
                            dependentsPlanned = true;
                        }

                        break;
                }
            }

            // Tibero 서버 결함: 가상 열이 있는 테이블에서 열을 지우면(가상 식 바꾸기의 DROP + ADD 포함) 지운 값이 나중에 더한 열에 보인다.
            if (dialect.Dbms == Dbms.Tibero
                && (original.Columns.Any(c => c.IsVirtual) || liveColumns.Any(c => c.IsVirtual))
                && (changes.Columns.Any(d => d.State == DraftRowState.Dropped) || Findings.Any(f => f.Code == CheckCode.VirtualRecreated)))
            {
                Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.TiberoDroppedColumnData, TableDraft.TableRowKey) { Subject = original.Name });
            }

            // 제약
            var liveConstraints = edited.Constraints.Where(c => !c.IsDropped && changes.StateOf(c.RowKey) != DraftRowState.Dropped).ToList();
            var freedConstraints = changes.Constraints.Where(d => d.State == DraftRowState.Dropped || d.Changes.HasFlag(ConstraintChange.Name))
                .Select(d => d.Original!.Name).ToHashSet(StringComparer.Ordinal);
            var freedIndexes = changes.Indexes.Where(d => d.State == DraftRowState.Dropped || d.Changes.HasFlag(IndexChange.Name))
                .Select(d => d.Original!.Name)
                .Concat(changes.Constraints.Where(d => d.State == DraftRowState.Dropped || d.Changes.HasFlag(ConstraintChange.Definition))
                    .Where(d => d.Original!.Kind is ConstraintKind.PrimaryKey or ConstraintKind.Unique).Select(d => d.Original!.Name))
                .ToHashSet(StringComparer.Ordinal);
            var liveIndexes = edited.Indexes.Where(i => !i.IsDropped && changes.StateOf(i.RowKey) != DraftRowState.Dropped).ToList();
            foreach (var d in changes.Constraints)
            {
                if (d.State == DraftRowState.Dropped)
                {
                    Irreversible(d.RowKey, d.Original!.Name);
                    ServerName(d.RowKey, d.Original.Name);
                    continue;
                }

                var e = d.Edited!;
                var added = d.State == DraftRowState.Added || d.Changes.HasFlag(ConstraintChange.Definition);
                if (added)
                {
                    ConstraintFeatures(e, isNew: d.State == DraftRowState.Added);
                }
                else if (d.Changes.HasFlag(ConstraintChange.Enabled))
                {
                    Unsupported(TableEditFeature.ConstraintEnableDisable, d.RowKey, e.Name);
                }

                if (d.State == DraftRowState.Modified)
                {
                    ServerName(d.RowKey, d.Original!.Name);
                }

                if (e.IsEnabled && (added || (d.Changes.HasFlag(ConstraintChange.Enabled) && !d.Original!.IsEnabled)))
                {
                    ConstraintData(d.RowKey, e, addedOrRenamed);
                }

                if (d.State == DraftRowState.Added || d.Changes.HasFlag(ConstraintChange.Name))
                {
                    NamedConstraint(e, liveConstraints, liveIndexes, freedConstraints, freedIndexes);
                }
            }

            // 인덱스
            foreach (var d in changes.Indexes)
            {
                if (d.State == DraftRowState.Dropped)
                {
                    Irreversible(d.RowKey, d.Original!.Name);
                    continue;
                }

                if (d.State == DraftRowState.Added || d.Changes.HasFlag(IndexChange.Definition))
                {
                    IndexFeatures(d.Edited!);
                }

                if (d.Changes.HasFlag(IndexChange.Name))
                {
                    Unsupported(TableEditFeature.RenameIndex, d.RowKey, d.Edited!.Name);
                }

                if (d.State == DraftRowState.Added || d.Changes.HasFlag(IndexChange.Name))
                {
                    NamedIndex(d.Edited!, liveIndexes, liveConstraints, freedIndexes);
                }
            }

            // 규칙 이름 따라 바꾸기(설계 18.1, TE-38): 새 이름이 편집 안에서 겹치면 ✖, 아니면 서버에 묻는다.
            var ruleRenames = TableEditRuleNames.Plan(original, edited, changes, dialect.MaxIdentifierBytes(options.Server));
            foreach (var r in ruleRenames)
            {
                var isConstraint = r.Page == TableEditPage.Constraints;
                var clash = (isConstraint
                                ? liveConstraints.Any(c => c.RowKey != r.RowKey && string.Equals(c.Name, r.NewName, StringComparison.Ordinal))
                                : liveIndexes.Any(i => i.RowKey != r.RowKey && string.Equals(i.Name, r.NewName, StringComparison.Ordinal)))
                            || ruleRenames.Any(x => x != r && x.Page == r.Page && string.Equals(x.NewName, r.NewName, StringComparison.Ordinal));
                if (clash)
                {
                    Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.NameExists, r.RowKey) { Subject = r.NewName });
                }
                else if (!(isConstraint ? freedConstraints : freedIndexes).Contains(r.NewName))
                {
                    Checks.Add(Name(r.RowKey, r.NewName, isConstraint ? TableEditNameKind.Constraint : TableEditNameKind.Index));
                }
            }

            var moves = AlterStorage(changes);

            // 운영 큰 테이블(설계 10장): MODIFY·NOT NULL·제약 추가·인덱스 만들기·MOVE
            var locks = moves || changes.Columns.Any(d => d.State == DraftRowState.Modified
                                                 && (d.Changes & (ColumnChange.Type | ColumnChange.Nullable | ColumnChange.Default | ColumnChange.VirtualExpression)) != 0)
                        || changes.Columns.Any(d => d.State == DraftRowState.Added && !d.Edited!.IsNullable)
                        || changes.Constraints.Any(d => d.State == DraftRowState.Added || d.Changes.HasFlag(ConstraintChange.Definition)
                                                        || (d.Changes.HasFlag(ConstraintChange.Enabled) && d.Edited!.IsEnabled))
                        || changes.Indexes.Any(d => d.State == DraftRowState.Added || d.Changes.HasFlag(IndexChange.Definition));
            if (locks && options.Environment == ConnectionEnvironment.Production)
            {
                Checks.Add(new TableEditCheck(TableEditCheckKind.LargeTable, CheckCode.LongLock, TableDraft.TableRowKey, original.Name));
            }
        }

        private void Irreversible(string rowKey, string name) =>
            Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.Irreversible, rowKey) { Subject = name, Detail = dialect.PurgesOnDrop ? "purge" : null });

        private void ServerName(string rowKey, string name)
        {
            if (dialect.IsServerName(name))
            {
                Findings.Add(new CheckFinding(CheckSeverity.Warning, CheckCode.ServerName, rowKey) { Subject = name });
            }
        }

        private void Unsupported(TableEditFeature feature, string rowKey, string subject)
        {
            if (ReasonKey(feature) is { } reason)
            {
                Findings.Add(new CheckFinding(CheckSeverity.Block, CheckCode.Unsupported, rowKey) { Subject = subject, Detail = reason });
            }
        }

        private static TableEditCheck Name(string rowKey, string name, TableEditNameKind kind) =>
            new(TableEditCheckKind.NameExists, CheckCode.NameExists, rowKey, name) { Name = name, NameKind = kind };
    }
}
