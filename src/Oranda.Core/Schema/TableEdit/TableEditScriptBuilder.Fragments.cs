using System.Text;
using Oranda.Core.Execution;
using Oranda.Core.Journal;
using Oranda.Core.Metadata;
using Oranda.Core.Text;

namespace Oranda.Core.Schema.TableEdit;

public static partial class TableEditScriptBuilder
{
    // 문장 만들기 중 문장 조각: 열·제약·참조 정의, MODIFY, 이름 바꾸기, 주석, IDENTITY 절, 문장 더하기.
    private sealed partial class Builder
    {
        // ---------- 문장 조각 ----------

        /// <summary>MODIFY 괄호 안(바뀐 속성만: 형식 → DEFAULT → NULL). 바뀐 것이 없으면 null(주석·신원 등은 다른 문장).</summary>
        private string? Modify(ColumnDiff d)
        {
            var (o, e) = (d.Original!, d.Edited!);
            var sb = new StringBuilder(Q(e.Name));
            var any = false;
            if (d.Changes.HasFlag(ColumnChange.Type) && ColumnTypeText.Statement(e with { CharSemantics = e.CharSemantics ?? o.CharSemantics }) is { Length: > 0 } type)
            {
                sb.Append(' ').Append(type);
                any = true;
            }

            if (d.Changes.HasFlag(ColumnChange.VirtualExpression))
            {
                sb.Append(" AS (").Append(e.VirtualExpression!.Trim()).Append(')');
                any = true;
            }

            if (d.Changes.HasFlag(ColumnChange.Default))
            {
                sb.Append(" DEFAULT ").Append(dialect.NormalizeDefault(e.DefaultValue) is null ? "NULL" : e.DefaultValue!.Trim());
                any = true;
            }

            if (d.Changes.HasFlag(ColumnChange.Nullable))
            {
                sb.Append(e.IsNullable ? " NULL" : " NOT NULL");
                any = true;
            }

            return any ? sb.ToString() : null;
        }

        /// <summary>열 정의(ADD·CREATE TABLE). <paramref name="original"/> 이 있으면(다시 만들기) 길이 기준을 원래대로.</summary>
        private string ColumnDefinition(ColumnDraft c, ColumnDraft? original)
        {
            var sb = new StringBuilder(Q(c.Name));
            var type = ColumnTypeText.Statement(c with { CharSemantics = c.CharSemantics ?? original?.CharSemantics });
            if (type.Length > 0)
            {
                sb.Append(' ').Append(type);
            }

            // 문법: 열 [형식] [DOMAIN d] [INVISIBLE] { AS (식) VIRTUAL | GENERATED … AS IDENTITY | DEFAULT … } [NOT NULL]
            if (!string.IsNullOrWhiteSpace(c.Domain))
            {
                sb.Append(" DOMAIN ").Append(c.Domain.Trim());
            }

            if (c.IsInvisible)
            {
                sb.Append(" INVISIBLE");
            }

            if (c.IsVirtual)
            {
                sb.Append(" AS (").Append(c.VirtualExpression!.Trim()).Append(") VIRTUAL");
            }
            else if (c.Identity is { } identity)
            {
                sb.Append(' ').Append(IdentityClause(identity));
            }
            else if (dialect.NormalizeDefault(c.DefaultValue) is not null)
            {
                sb.Append(" DEFAULT ").Append(c.DefaultValue!.Trim());
            }

            if (!c.IsNullable)
            {
                sb.Append(" NOT NULL");
            }

            return sb.ToString();
        }

        private string ConstraintDefinition(ConstraintDraft c)
        {
            var body = c.Kind switch
            {
                ConstraintKind.PrimaryKey => $"PRIMARY KEY ({Columns(c.ColumnKeys)})",
                ConstraintKind.Unique => $"UNIQUE ({Columns(c.ColumnKeys)})",
                ConstraintKind.Check => $"CHECK ({c.Condition?.Trim()})",
                _ => $"FOREIGN KEY ({Columns(c.ColumnKeys)}) REFERENCES {Reference(c)}" + c.DeleteRule switch
                {
                    DeleteRule.Cascade => " ON DELETE CASCADE",
                    DeleteRule.SetNull => " ON DELETE SET NULL",
                    _ => string.Empty,
                },
            };
            var name = string.IsNullOrWhiteSpace(c.Name) ? string.Empty : "CONSTRAINT " + Q(c.Name) + " ";
            return name + body + (c.IsEnabled ? string.Empty : " DISABLE");
        }

        private string Reference(ConstraintDraft fk)
        {
            var parent = fk.ReferencedTable is { } t ? Q(t.Owner) + "." + Q(t.Name) : string.Empty;
            return fk.ReferencedColumns.Count == 0 ? parent : $"{parent} ({string.Join(", ", fk.ReferencedColumns.Select(Q))})";
        }

        private void AddCreateIndex(IndexDraft index, TableEditMarks marks)
        {
            var kind = index.Kind == IndexKind.Bitmap ? "BITMAP " : index.IsUnique ? "UNIQUE " : string.Empty;
            var columns = string.Join(", ", index.Columns.Select(c =>
                (c.Expression is { } expression ? expression.Trim() : ColumnName(c.ColumnKey!)) + (c.Descending ? " DESC" : string.Empty)));
            var text = $"CREATE {kind}INDEX {Q(Owner)}.{Q(index.Name)} ON {Table} ({columns})"
                       + (string.IsNullOrWhiteSpace(index.Tablespace) ? string.Empty : " TABLESPACE " + Q(index.Tablespace.Trim()));
            Add(Ddl(text, "CREATE"), index.RowKey, TableEditPage.Indexes, marks, Created(index.Name));
        }

        private void AddDropColumn(ColumnDraft column, string rowKey, TableEditMarks marks)
        {
            var statement = AlterTable("DROP COLUMN " + Q(column.Name));
            Add(statement with
            {
                ChangeTarget = statement.ChangeTarget! with { DataLoss = DataLossKind.DropColumns, DroppedColumns = [column.Name] },
            }, rowKey, TableEditPage.Columns, marks, Dropped);
        }

        /// <summary>열 이름 바꾸기: 다른 열이 아직 쥔 이름으로 바꾸는 것은 그 열이 먼저 바꾼 뒤에, 서로 맞바꾸는 고리는 임시 이름으로 끊는다.</summary>
        private void AddRenames(List<ColumnDiff> renames)
        {
            var pending = renames.Select(d => (d.RowKey, From: d.Original!.Name, To: d.Edited!.Name)).ToList();
            var used = edited.Columns.Select(c => c.Name).Concat(original.Columns.Select(c => c.Name)).ToHashSet(StringComparer.Ordinal);
            while (pending.Count > 0)
            {
                var next = pending.FindIndex(p => !pending.Any(q => q.RowKey != p.RowKey && string.Equals(q.From, p.To, StringComparison.Ordinal)));
                if (next >= 0)
                {
                    var p = pending[next];
                    Add(AlterTable($"RENAME COLUMN {Q(p.From)} TO {Q(p.To)}"), p.RowKey, TableEditPage.Columns, effect: Renamed(p.To));
                    pending.RemoveAt(next);
                    continue;
                }

                var first = pending[0];
                var temp = TemporaryName(first.From, used);
                used.Add(temp);
                Add(AlterTable($"RENAME COLUMN {Q(first.From)} TO {Q(temp)}"), first.RowKey, TableEditPage.Columns, effect: Renamed(temp));
                pending[0] = first with { From = temp };
            }
        }

        private string TemporaryName(string name, HashSet<string> used)
        {
            var max = maxIdentifierBytes;
            for (var n = 1; ; n++)
            {
                var suffix = "$" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var stem = name;
                while (stem.Length > 1 && Encoding.UTF8.GetByteCount(stem + suffix) > max)
                {
                    stem = stem[..^1];
                }

                if (!used.Contains(stem + suffix))
                {
                    return stem + suffix;
                }
            }
        }

        private void AddTableComment() =>
            Add(Ddl($"COMMENT ON TABLE {Table} IS {SqlLiteral.Quote(edited.Comment ?? string.Empty)}", "COMMENT"), TableDraft.TableRowKey, TableEditPage.Description);

        private void AddColumnComment(ColumnDraft c) =>
            Add(Ddl($"COMMENT ON COLUMN {Table}.{Q(c.Name)} IS {SqlLiteral.Quote(c.Comment ?? string.Empty)}", "COMMENT"), c.RowKey, TableEditPage.Columns);

        /// <summary>열 줄 키 → 편집 이름(이름 바꾸기 뒤). 모르는 키는 머리를 뗀 이름.</summary>
        private string ColumnName(string key) =>
            Q(edited.Column(key)?.Name ?? original.Column(key)?.Name
              ?? (key.StartsWith(TableDraftFactory.UnknownColumnKeyPrefix, StringComparison.Ordinal) ? key[TableDraftFactory.UnknownColumnKeyPrefix.Length..] : key));

        private string Columns(IEnumerable<string> keys) => string.Join(", ", keys.Select(ColumnName));

        private TableEditMarks ServerMark(string name) => dialect.IsServerName(name) ? TableEditMarks.ServerName : TableEditMarks.None;

        private static int KindOrder(ConstraintKind kind) => kind switch
        {
            ConstraintKind.PrimaryKey => 0,
            ConstraintKind.Unique => 1,
            ConstraintKind.Check => 2,
            _ => 3,
        };

        private SqlStatement AlterTable(string clause) =>
            Ddl($"ALTER TABLE {Table} {clause}", "ALTER") with { ChangeTarget = new ChangeTarget(Owner, TableName, "TABLE", ChangeOperation.Alter) };

        private static SqlStatement Ddl(string text, string verb) => new(text, default, StatementKind.Ddl) { Verb = verb };

        private static readonly TableEditEffect Dropped = new(TableEditEffectKind.Drop);

        private static TableEditEffect Created(string name) => new(TableEditEffectKind.Create, name);

        private static TableEditEffect Renamed(string name) => new(TableEditEffectKind.Rename, name);

        private void Add(SqlStatement statement, string rowKey, TableEditPage page, TableEditMarks marks = TableEditMarks.None, TableEditEffect? effect = null) =>
            Statements.Add(new TableEditStatement(statement, rowKey, page, marks) { Effect = effect ?? TableEditEffect.None });

        private static string Num(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>새 열·새 테이블의 신원 절(옵션은 값이 있는 것 모두).</summary>
        private static string IdentityClause(IdentityInfo identity) => IdentityText(identity.Generation, identity.StartWith, identity.IncrementBy);

        /// <summary>
        /// 기존 신원 열의 바꾸기 절: 생성 방식은 늘 쓰고(문법), 옵션은 원본과 달라진 것만 쓴다 — <c>START WITH</c> 를 다시 쓰면 시퀀스가 그 값부터 다시 시작해
        /// 이미 있는 키와 겹친다. 원본 속성을 모르면(<paramref name="from"/> null) 옵션을 모두 쓴다(검사가 ✖ 로 막는다).
        /// </summary>
        private static string IdentityChange(IdentityInfo? from, IdentityInfo to) => IdentityText(
            to.Generation,
            from is null || to.StartWith != from.StartWith ? to.StartWith : null,
            from is null || to.IncrementBy != from.IncrementBy ? to.IncrementBy : null);

        private static string IdentityText(IdentityGeneration generation, long? startWith, long? incrementBy)
        {
            var text = generation switch
            {
                IdentityGeneration.ByDefault => "BY DEFAULT",
                IdentityGeneration.ByDefaultOnNull => "BY DEFAULT ON NULL",
                _ => "ALWAYS",
            };
            var options = new List<string>();
            if (startWith is { } start)
            {
                options.Add("START WITH " + start.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            if (incrementBy is { } increment)
            {
                options.Add("INCREMENT BY " + increment.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return $"GENERATED {text} AS IDENTITY" + (options.Count == 0 ? string.Empty : $" ({string.Join(" ", options)})");
        }
    }
}
