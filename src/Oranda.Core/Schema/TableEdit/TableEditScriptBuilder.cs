using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.Journal;
using Oranda.Core.Metadata;
using Oranda.Core.Text;

namespace Oranda.Core.Schema.TableEdit;

/// <summary>
/// 차이 → 문장(설계 8.2 문장 꼴, 8.3 순서, TE-11 한 열 MODIFY 하나). 이름은 늘 소유자를 붙이고, 따옴표는 대문자 규칙을 벗어나거나 예약어일 때만
/// (<c>SqlIdentifier.Quote</c> + <see cref="ITableEditDialect.IsReservedWord"/>). 문장은 모두 <see cref="StatementKind.Ddl"/> 이고 분류기와 같은
/// <see cref="SqlStatement.Verb"/>·<see cref="SqlStatement.ChangeTarget"/>·<see cref="SqlStatement.DangerousTarget"/> 를 단다(변경 일지·정책 관문이 그대로 쓴다).
/// </summary>
public static partial class TableEditScriptBuilder
{
    /// <summary>원본과 편집의 문장. 바뀐 것이 없으면 <see cref="TableEditScript.Empty"/>. 새 테이블(<see cref="TableDraft.IsNewTable"/>)은 이름이 비면 빈 목록.</summary>
    /// <param name="server">접속한 서버(식별자 바이트 한도 — 규칙 이름 따라 바꾸기). 모르면 null(작은 한도, <see cref="ITableEditDialect.MaxIdentifierBytes"/>).
    /// 검사 계획(<see cref="TableEditCheckOptions.Server"/>)과 같은 값을 준다.</param>
    public static TableEditScript Build(TableDraft original, TableDraft edited, ITableEditDialect dialect, ServerInfo? server = null)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(edited);
        ArgumentNullException.ThrowIfNull(dialect);

        var b = new Builder(original, edited, dialect, server, dialect.MaxIdentifierBytes(server));
        if (edited.IsNewTable)
        {
            b.Create();
        }
        else
        {
            b.Alter(TableDraftDiff.Compute(original, edited, dialect));
        }

        return b.Statements.Count == 0 ? TableEditScript.Empty : new TableEditScript(b.Statements);
    }

    private sealed partial class Builder(TableDraft original, TableDraft edited, ITableEditDialect dialect, ServerInfo? server, int maxIdentifierBytes)
    {
        public List<TableEditStatement> Statements { get; } = [];

        private Dictionary<string, string> _renames = new(StringComparer.Ordinal);

        private string Owner => edited.IsNewTable ? edited.Owner : original.Owner;

        private string TableName => edited.IsNewTable ? edited.Name : original.Name;

        private string Table => Q(Owner) + "." + Q(TableName);

        private string Q(string name) => SqlIdentifier.Quote(name, dialect.IsReservedWord);

        // ---------- 새 테이블(설계 7.5) ----------

        public void Create()
        {
            var columns = edited.Columns.Where(c => !c.IsDropped).ToList();
            if (string.IsNullOrWhiteSpace(edited.Name) || columns.Count == 0)
            {
                return;
            }

            var constraints = edited.Constraints.Where(c => !c.IsDropped).ToList();
            var parts = columns.Select(c => ColumnDefinition(c, null)).ToList();
            parts.AddRange(constraints.Where(c => c.Kind != ConstraintKind.ForeignKey).OrderBy(c => KindOrder(c.Kind)).Select(ConstraintDefinition));
            var tablespace = string.IsNullOrWhiteSpace(edited.Tablespace) ? string.Empty : " TABLESPACE " + Space(edited.Tablespace);
            var storage = tablespace + NewTableStorage(columns);
            var create = edited.Kind switch
            {
                // GTT 는 임시 테이블스페이스를 쓰므로 TABLESPACE·저장 절을 쓰지 않는다(설계 18.10, 검사가 ⚠).
                TableKind.Temporary => $"CREATE GLOBAL TEMPORARY TABLE {Table} ({string.Join(", ", parts)})"
                                       + (edited.OnCommitPreserveRows ? " ON COMMIT PRESERVE ROWS" : " ON COMMIT DELETE ROWS"),
                TableKind.Iot => $"CREATE TABLE {Table} ({string.Join(", ", parts)}) ORGANIZATION INDEX" + storage,
                _ => $"CREATE TABLE {Table} ({string.Join(", ", parts)})" + storage,
            };
            Add(Ddl(create, "CREATE"), TableDraft.TableRowKey, TableEditPage.Columns, effect: new TableEditEffect(TableEditEffectKind.CreateTable));

            foreach (var fk in constraints.Where(c => c.Kind == ConstraintKind.ForeignKey))
            {
                Add(AlterTable("ADD " + ConstraintDefinition(fk)), fk.RowKey, TableEditPage.Constraints, effect: Created(fk.Name));
            }

            if (!string.IsNullOrEmpty(edited.Comment))
            {
                AddTableComment();
            }

            foreach (var c in columns.Where(c => !string.IsNullOrEmpty(c.Comment)))
            {
                AddColumnComment(c);
            }

            foreach (var index in edited.Indexes.Where(i => !i.IsDropped && i.ConstraintName is null))
            {
                AddCreateIndex(index, TableEditMarks.None);
            }
        }

        // ---------- 기존 테이블(설계 8.2·8.3) ----------

        public void Alter(TableDraftChanges changes)
        {
            if (changes.IsEmpty)
            {
                return;
            }

            // 1. 지울·바꿀 FK → 지울·바꿀 제약 → 지울·바꿀 인덱스
            var droppedConstraints = changes.Constraints.Where(d => d.State == DraftRowState.Dropped || d.Changes.HasFlag(ConstraintChange.Definition)).ToList();
            foreach (var d in droppedConstraints.Where(d => d.Original!.Kind == ConstraintKind.ForeignKey)
                         .Concat(droppedConstraints.Where(d => d.Original!.Kind != ConstraintKind.ForeignKey)))
            {
                var marks = (d.State == DraftRowState.Dropped ? TableEditMarks.Irreversible : TableEditMarks.Recreate) | ServerMark(d.Original!.Name);
                Add(AlterTable("DROP CONSTRAINT " + Q(d.Original.Name)), d.RowKey, TableEditPage.Constraints, marks, Dropped);
            }

            foreach (var d in changes.Indexes.Where(d => d.State == DraftRowState.Dropped || d.Changes.HasFlag(IndexChange.Definition)))
            {
                var target = Q(Owner) + "." + Q(d.Original!.Name);
                var statement = Ddl("DROP INDEX " + target, "DROP") with
                {
                    DangerousTarget = target,
                    ChangeTarget = new ChangeTarget(Owner, d.Original.Name, "INDEX", ChangeOperation.Drop),
                };
                Add(statement, d.RowKey, TableEditPage.Indexes, d.State == DraftRowState.Dropped ? TableEditMarks.Irreversible : TableEditMarks.Recreate, Dropped);
            }

            // 지울 열의 이름을 새 열·이름 바꾼 열이 쓰면 그 열은 이름 바꾸기 앞에 지운다(설계 8.3 예외).
            var droppedColumns = changes.Columns.Where(d => d.State == DraftRowState.Dropped).ToList();
            var claimedNames = changes.Columns
                .Where(d => d.State == DraftRowState.Added || d.Changes.HasFlag(ColumnChange.Name))
                .Select(d => d.Edited!.Name)
                .ToHashSet(StringComparer.Ordinal);
            var earlyDrops = droppedColumns.Where(d => claimedNames.Contains(d.Original!.Name)).ToList();
            foreach (var d in earlyDrops)
            {
                AddDropColumn(d.Original!, d.RowKey, TableEditMarks.Irreversible);
            }

            // 다시 만드는 제약·인덱스의 식(서버 표기 그대로 둔 것)은 이름 바꾼 열을 새 이름으로 고쳐 쓴다.
            _renames = changes.Columns.Where(d => d.State == DraftRowState.Modified && d.Changes.HasFlag(ColumnChange.Name))
                .ToDictionary(d => d.Original!.Name, d => d.Edited!.Name, StringComparer.Ordinal);

            // 2. 열 이름
            AddRenames(changes.Columns.Where(d => d.State == DraftRowState.Modified && d.Changes.HasFlag(ColumnChange.Name)).ToList());

            // 3. 열 MODIFY(한 열 한 문장, TE-11)
            var recreated = new List<ColumnDiff>();
            foreach (var d in changes.Columns.Where(d => d.State == DraftRowState.Modified))
            {
                var (o, e) = (d.Original!, d.Edited!);
                if (TableDraftDiff.IsRecreated(d, dialect))
                {
                    recreated.Add(d);
                    continue;
                }

                // 신원·도메인·숨김은 문법이 달라 따로(설계 18.5). 신원을 없애며 기본값·NULL 을 바꾸면 DROP IDENTITY 가 먼저다(신원 열에는 기본값·NULL 을 못 준다).
                var dropsIdentity = d.Changes.HasFlag(ColumnChange.Identity) && !e.IsIdentityColumn;
                if (dropsIdentity)
                {
                    Add(AlterTable($"MODIFY ({Q(e.Name)} DROP IDENTITY)"), d.RowKey, TableEditPage.Columns);
                }

                if (Modify(d) is { } modify)
                {
                    Add(AlterTable($"MODIFY ({modify})"), d.RowKey, TableEditPage.Columns);
                }

                if (d.Changes.HasFlag(ColumnChange.Identity) && !dropsIdentity && e.Identity is { } identity)
                {
                    Add(AlterTable($"MODIFY ({Q(e.Name)} {IdentityChange(o.Identity, identity)})"), d.RowKey, TableEditPage.Columns);
                }

                if (d.Changes.HasFlag(ColumnChange.Domain))
                {
                    var clause = string.IsNullOrWhiteSpace(e.Domain) ? "DROP DOMAIN" : "DOMAIN " + e.Domain.Trim();
                    Add(AlterTable($"MODIFY ({Q(e.Name)} {clause})"), d.RowKey, TableEditPage.Columns);
                }

                if (d.Changes.HasFlag(ColumnChange.Invisible))
                {
                    Add(AlterTable($"MODIFY ({Q(e.Name)} {(e.IsInvisible ? "INVISIBLE" : "VISIBLE")})"), d.RowKey, TableEditPage.Columns);
                }
            }

            // 4. 열 추가: 일반 열 → 가상 열(지우고 다시 만드는 열 포함)
            var added = changes.Columns.Where(d => d.State == DraftRowState.Added).ToList();
            foreach (var d in added.Where(d => !d.Edited!.IsVirtual))
            {
                // GTT 는 LOB 저장 절을 쓰지 않는다(검사가 ⚠). LOB 형식이 아닌 열의 칸은 쓰지 않는다(검사가 ✖).
                var lob = original.Kind != TableKind.Temporary && TableEditDefaults.IsLobType(d.Edited!.DataType) && d.Edited.Lob is { } l
                          && LobClause(d.Edited.Name, l, null) is { } clause
                    ? " " + clause
                    : string.Empty;
                Add(AlterTable($"ADD ({ColumnDefinition(d.Edited!, null)})" + lob), d.RowKey, TableEditPage.Columns, effect: Created(d.Edited!.Name));
            }

            foreach (var d in added.Where(d => d.Edited!.IsVirtual).Concat(recreated).OrderBy(d => edited.Columns.ToList().FindIndex(c => c.RowKey == d.RowKey)))
            {
                if (d.State == DraftRowState.Modified)
                {
                    var marks = TableEditMarks.Recreate | (d.Original!.IsVirtual ? TableEditMarks.None : TableEditMarks.Irreversible);
                    AddDropColumn(d.Original with { Name = d.Edited!.Name }, d.RowKey, marks);
                    Add(AlterTable($"ADD ({ColumnDefinition(d.Edited, d.Original)})"), d.RowKey, TableEditPage.Columns, TableEditMarks.Recreate, Created(d.Edited.Name));
                }
                else
                {
                    Add(AlterTable($"ADD ({ColumnDefinition(d.Edited!, null)})"), d.RowKey, TableEditPage.Columns, effect: Created(d.Edited!.Name));
                }
            }

            // 5. 열 지우기
            foreach (var d in droppedColumns.Except(earlyDrops))
            {
                AddDropColumn(d.Original!, d.RowKey, TableEditMarks.Irreversible);
            }

            // 5b. 저장(설계 18.2): MOVE 없는 속성 한 문장 → MOVE 한 문장(제약·인덱스를 만들기 전 — 새로 만드는 인덱스는 다시 만들 일이 없다)
            AddStorage(changes);

            // 6. 제약: 이름 바꾸기 → 추가(PK·UK → CHECK → FK) → ENABLE/DISABLE
            foreach (var d in changes.Constraints.Where(d => d.State == DraftRowState.Modified && d.Changes == (d.Changes & (ConstraintChange.Name | ConstraintChange.Enabled))
                                                            && d.Changes.HasFlag(ConstraintChange.Name)))
            {
                Add(AlterTable($"RENAME CONSTRAINT {Q(d.Original!.Name)} TO {Q(d.Edited!.Name)}"), d.RowKey, TableEditPage.Constraints, ServerMark(d.Original.Name),
                    Renamed(d.Edited.Name));
            }

            var addedConstraints = changes.Constraints
                .Where(d => d.State == DraftRowState.Added || (d.State == DraftRowState.Modified && d.Changes.HasFlag(ConstraintChange.Definition)))
                .OrderBy(d => KindOrder(d.Edited!.Kind))
                .ToList();
            foreach (var d in addedConstraints)
            {
                var c = d.Edited!;
                if (d.State == DraftRowState.Modified && c.Condition is { } condition
                    && dialect.NormalizeCondition(condition) == dialect.NormalizeCondition(d.Original!.Condition))
                {
                    c = c with { Condition = TableEditExpression.RenameNames(condition, _renames, dialect.IsReservedWord) };
                }

                Add(AlterTable("ADD " + ConstraintDefinition(c)), d.RowKey, TableEditPage.Constraints,
                    d.State == DraftRowState.Modified ? TableEditMarks.Recreate : TableEditMarks.None, Created(d.Edited!.Name));
            }

            foreach (var d in changes.Constraints.Where(d => d.State == DraftRowState.Modified && !d.Changes.HasFlag(ConstraintChange.Definition)
                                                            && d.Changes.HasFlag(ConstraintChange.Enabled)))
            {
                var verb = d.Edited!.IsEnabled ? "ENABLE" : "DISABLE";
                var name = d.Changes.HasFlag(ConstraintChange.Name) ? d.Edited.Name : d.Original!.Name;
                Add(AlterTable($"{verb} CONSTRAINT {Q(name)}"), d.RowKey, TableEditPage.Constraints, ServerMark(name));
            }

            // 7. 인덱스: 이름 바꾸기 → 만들기
            foreach (var d in changes.Indexes.Where(d => d.State == DraftRowState.Modified && d.Changes == IndexChange.Name))
            {
                var statement = Ddl($"ALTER INDEX {Q(Owner)}.{Q(d.Original!.Name)} RENAME TO {Q(d.Edited!.Name)}", "ALTER") with
                {
                    ChangeTarget = new ChangeTarget(Owner, d.Original.Name, "INDEX", ChangeOperation.Alter),
                };
                Add(statement, d.RowKey, TableEditPage.Indexes, effect: Renamed(d.Edited.Name));
            }

            foreach (var d in changes.Indexes.Where(d => d.State == DraftRowState.Added || d.Changes.HasFlag(IndexChange.Definition)))
            {
                var index = d.Edited!;
                if (d.State == DraftRowState.Modified)
                {
                    var serverForms = d.Original!.Columns.Select(c => dialect.NormalizeExpression(c.Expression)).OfType<string>().ToHashSet(StringComparer.Ordinal);
                    index = index with
                    {
                        Columns = [.. index.Columns.Select(c => c.Expression is { } x && dialect.NormalizeExpression(x) is { } n && serverForms.Contains(n)
                            ? c with { Expression = TableEditExpression.RenameNames(x, _renames, dialect.IsReservedWord) }
                            : c)],
                    };
                }

                AddCreateIndex(index, d.State == DraftRowState.Modified ? TableEditMarks.Recreate : TableEditMarks.None);
            }

            // 8. 주석(다시 만든 열은 주석이 사라지므로 다시 단다)
            if (changes.CommentChanged)
            {
                AddTableComment();
            }

            foreach (var d in changes.Columns.Where(d =>
                         (d.State == DraftRowState.Modified && (d.Changes.HasFlag(ColumnChange.Comment) || (recreated.Contains(d) && !string.IsNullOrEmpty(d.Edited!.Comment))))
                         || (d.State == DraftRowState.Added && !string.IsNullOrEmpty(d.Edited!.Comment))))
            {
                AddColumnComment(d.Edited!);
            }

            // 9. 테이블 이름(맨 끝 — 앞 문장이 옛 이름을 쓴다, 설계 18.1). 규칙 이름 따라 바꾸기는 켤 때만(TE-38).
            if (changes.Renamed)
            {
                // 규칙 이름은 RENAME TO 앞(옛 이름의 객체를 다룬다). 끄면 없음(TE-38).
                foreach (var r in TableEditRuleNames.Plan(original, edited, changes, maxIdentifierBytes))
                {
                    if (r.Page == TableEditPage.Constraints)
                    {
                        Add(AlterTable($"RENAME CONSTRAINT {Q(r.OldName)} TO {Q(r.NewName)}"), r.RowKey, TableEditPage.Constraints, effect: Renamed(r.NewName));
                    }
                    else
                    {
                        var statement = Ddl($"ALTER INDEX {Q(Owner)}.{Q(r.OldName)} RENAME TO {Q(r.NewName)}", "ALTER") with
                        {
                            ChangeTarget = new ChangeTarget(Owner, r.OldName, "INDEX", ChangeOperation.Alter),
                        };
                        Add(statement, r.RowKey, TableEditPage.Indexes, effect: Renamed(r.NewName));
                    }
                }

                Add(AlterTable("RENAME TO " + Q(edited.Name)), TableDraft.TableRowKey, TableEditPage.Description);
            }
        }
    }
}
