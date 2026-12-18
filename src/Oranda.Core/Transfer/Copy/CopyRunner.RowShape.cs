using System.Globalization;
using Oranda.Core.Execution;
using Oranda.Core.Metadata;
using Oranda.Core.Transfer.Copy.CrossDbms;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 복사 실행기의 표 하나의 열 배치(<see cref="RowShape"/>): 복사 열·바인드 열, 마스킹, 키 열 위치, 교차 복사 값 변환.
/// </summary>
public partial class CopyRunner
{
    /// <summary>
    /// 표 하나의 열 배치: 복사 열·바인드 열, 마스킹, 키 열 위치. 값 해석(마스킹·실패 행 키)은 원본 값을 보므로 원본 벌의 코덱이다.
    /// 교차 복사면 열을 <see cref="CrossTypeMap"/> 으로 옮기고(옮길 형식이 없는 열은 뺀다) 마스킹한 원본 값을 대상 DBMS 값으로 바꾼다(<see cref="TryToTarget"/>).
    /// </summary>
    private sealed class RowShape
    {
        private readonly IBulkValueCodec _codec;
        private readonly (int Index, MaskRule Rule, int MaxLength, object? Fixed, bool Text)[] _masks;
        private readonly int[] _keyIndexes;
        private readonly string[] _keyTypes;
        private readonly string _salt;

        // 교차 복사만: 대상 값 코덱, 복사 열마다의 원본 형식(이식 값으로 읽을 형식). 같은 DBMS 면 null.
        private readonly IBulkValueCodec? _targetCodec;
        private readonly string[] _sourceTypes;

        private RowShape(IBulkValueCodec codec, IReadOnlyList<string> copyColumns, IReadOnlyList<BulkColumn> columns,
                         (int, MaskRule, int, object?, bool)[] masks, int[] keyIndexes, string[] keyTypes, IReadOnlyList<string> keyNames, string salt,
                         IBulkValueCodec? targetCodec, string[] sourceTypes, IReadOnlyList<DroppedColumn> dropped)
        {
            _codec = codec;
            CopyColumns = copyColumns;
            Columns = columns;
            _masks = masks;
            _keyIndexes = keyIndexes;
            _keyTypes = keyTypes;
            KeyNames = keyNames;
            _salt = salt;
            _targetCodec = targetCodec;
            _sourceTypes = sourceTypes;
            Dropped = dropped;
        }

        /// <summary>읽고 넣는 열(원본 SELECT·대상 DML 의 열 순서). 같은 DBMS 면 <see cref="CopyTablePlan.Columns"/> 그대로, 교차면 옮길 형식이 없는 열을 뺀 것.</summary>
        public IReadOnlyList<string> CopyColumns { get; }

        /// <summary>대상 DML 바인드 열. 같은 DBMS = 원본 열 형식, 교차 = 원본 형식을 대상 DBMS 로 옮긴 형식(<see cref="CrossColumnMapping.BindType"/>, D3).</summary>
        public IReadOnlyList<BulkColumn> Columns { get; }

        public IReadOnlyList<string> KeyNames { get; }

        /// <summary>교차 복사에서 옮길 형식이 없어 뺀 열(원본 열 순서). 같은 DBMS 면 비었다.</summary>
        public IReadOnlyList<DroppedColumn> Dropped { get; }

        /// <summary>값을 대상 DBMS 값으로 바꿔야 한다(교차 복사).</summary>
        public bool Converts => _targetCodec is not null;

        public static RowShape Create(IBulkValueCodec codec, CopyJob job, CopyTablePlan plan, CrossSides? cross = null)
        {
            var source = plan.Source.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
            var target = plan.Target.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
            ColumnInfo SourceColumn(string name) => source.TryGetValue(name, out var c)
                ? c
                : throw new InvalidOperationException($"{plan.Rule.Table}: 원본에 열 {name} 이(가) 없습니다.");

            // 같은 DBMS: 바인드 형식은 원본 열 형식이다. 값이 원본 형식의 DBMS 고유 값이고, 형식이 달라도 변환은 서버가 맡는다.
            // 교차: 열마다 CrossTypeMap 으로 옮긴다. 옮길 형식이 없는 열은 빼고, 바인드 형식은 원본 형식을 대상 DBMS 로 옮긴 형식이다(대상 열 형식이 아님, D3).
            IReadOnlyList<string> copyColumns = plan.Columns;
            string[] sourceTypes = [];
            IReadOnlyList<DroppedColumn> dropped = [];
            List<BulkColumn> columns;
            if (cross is null)
            {
                var bindNames = CopyCommonStatements.BindNames(plan.Columns.Count);
                columns = plan.Columns.Select((c, i) => new BulkColumn(bindNames[i], SourceColumn(c).DataType)).ToList();
            }
            else
            {
                var kept = plan.Columns.Select(SourceColumn)
                    .Select(c => (Column: c, Map: CrossTypeMap.Map(cross.Source, cross.Target, c)))
                    .Where(x => !x.Map.IsDropped)
                    .ToList();
                dropped = DroppedColumns(cross, plan, target);
                if (plan.KeyColumns.FirstOrDefault(k => dropped.Any(d => string.Equals(d.Name, k, StringComparison.Ordinal))) is { } lostKey)
                {
                    throw new InvalidOperationException($"{plan.Rule.Table}.{lostKey}: 키 열을 대상 DBMS 로 옮길 형식이 없어 이 테이블을 복사할 수 없습니다.");
                }

                copyColumns = [.. kept.Select(x => x.Column.Name)];
                sourceTypes = [.. kept.Select(x => x.Column.DataType)];
                var bindNames = CopyCommonStatements.BindNames(kept.Count);
                columns = kept.Select((x, i) => new BulkColumn(bindNames[i], x.Map.BindType!)).ToList();
            }

            var masks = new List<(int, MaskRule, int, object?, bool)>();
            foreach (var rule in plan.Rule.Masks)
            {
                var index = IndexOf(copyColumns, rule.Column);
                if (index < 0)
                {
                    continue; // 복사하지 않는 열이다.
                }

                if (plan.KeyColumns.Contains(rule.Column, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException($"{plan.Rule.Table}.{rule.Column}: 키 열에는 마스킹을 걸 수 없습니다.");
                }

                var col = SourceColumn(rule.Column);
                var kind = codec.KindOf(col.DataType);
                var text = kind == BulkKind.Text;
                if (!text && rule.Kind is not (MaskKind.Fixed or MaskKind.Null))
                {
                    throw new InvalidOperationException($"{plan.Rule.Table}.{rule.Column}: 문자 열이 아니면 고정값·NULL 마스킹만 쓸 수 있습니다.");
                }

                var maxLength = (target.TryGetValue(rule.Column, out var t) ? t.Length : null) ?? col.Length ?? 64;
                object? fixedValue = null;
                if (!text && rule.Kind == MaskKind.Fixed && rule.Value is { } v)
                {
                    try
                    {
                        fixedValue = kind switch
                        {
                            BulkKind.Clob => v,
                            BulkKind.Blob => Convert.FromHexString(v),
                            _ => codec.FromKeyText(v, col.DataType),
                        };
                    }
                    catch (Exception ex) when (ex is FormatException or NotSupportedException or OverflowException)
                    {
                        throw new InvalidOperationException($"{plan.Rule.Table}.{rule.Column}: 마스킹 고정값을 열 형식으로 바꾸지 못했습니다({ex.Message}).", ex);
                    }
                }

                masks.Add((index, rule, maxLength, fixedValue, text));
            }

            var keyIndexes = plan.KeyColumns.Select(k => IndexOf(copyColumns, k)).ToArray();
            if (keyIndexes.Any(i => i < 0))
            {
                throw new InvalidOperationException($"{plan.Rule.Table}: 키 열이 복사 열에 없습니다.");
            }

            var keyTypes = plan.KeyColumns.Select(k => SourceColumn(k).DataType).ToArray();
            return new RowShape(codec, copyColumns, columns, [.. masks], keyIndexes, keyTypes, plan.KeyColumns, job.MaskSalt,
                                cross?.TargetCodec, sourceTypes, dropped);
        }

        /// <summary>
        /// 교차 복사에서 형식 때문에 빠지는 열: 형식만 아니면 복사했을 열(가상 열 아님·건너뛸 열 아님·대상에도 있음) 가운데 <see cref="CrossTypeMap"/> 이 Dropped 로 본 것.
        /// 점검이 미리 뺐든(<see cref="CopyTablePlan.Columns"/> 에 없음) 아니든 같은 목록이다 — 실행 로그에 남길 목록.
        /// </summary>
        private static List<DroppedColumn> DroppedColumns(CrossSides cross, CopyTablePlan plan, Dictionary<string, ColumnInfo> target)
        {
            var skip = plan.Rule.SkipColumns.ToHashSet(StringComparer.Ordinal);
            return [.. plan.Source.Columns
                .Where(c => !c.IsVirtual && !skip.Contains(c.Name) && target.TryGetValue(c.Name, out var t) && !t.IsVirtual)
                .Select(c => (Column: c, Map: CrossTypeMap.Map(cross.Source, cross.Target, c)))
                .Where(x => x.Map.IsDropped)
                .Select(x => new DroppedColumn(x.Column.Name, x.Column.DataType, x.Map.DropReason))];
        }

        /// <summary>
        /// 외부 도구 적재(조정 결정 88): 마스킹한 원본 행 → 이식 값 행(원본 코덱 <c>ToPortable</c>, 같은 DBMS·교차 모두). 데이터 파일은 이 값을 대상 형식의 글자로 쓴다.
        /// 못 바꾸면 false 와 고정 글 사유(<see cref="TryToTarget"/> 와 같은 규칙: 값은 넣지 않는다).
        /// </summary>
        public bool TryToPortable(object?[] row, out object?[] values, out string? error)
        {
            var portable = new object?[row.Length];
            for (var i = 0; i < row.Length; i++)
            {
                var sourceType = _targetCodec is null ? Columns[i].ServerType : _sourceTypes[i];
                try
                {
                    portable[i] = row[i] is null ? null : _codec.ToPortable(row[i], sourceType);
                }
                catch (Exception ex) when (ex is PortableConversionException or InvalidCastException or FormatException or OverflowException)
                {
                    values = [];
                    error = $"열 {CopyColumns[i]} 의 값(원본 형식 {sourceType})을 외부 도구용 값으로 바꾸지 못했습니다.";
                    return false;
                }
            }

            values = portable;
            error = null;
            return true;
        }

        /// <summary>
        /// 교차 복사: 마스킹한 원본 행 → 새 배열의 대상 DBMS 값(원본 코덱 <c>ToPortable</c> → 대상 코덱 <c>FromPortable</c>, 바인드 형식 = <see cref="Columns"/>).
        /// 값 하나라도 못 바꾸면(<see cref="PortableConversionException"/>·<see cref="InvalidCastException"/>·<see cref="FormatException"/>·<see cref="OverflowException"/>)
        /// false 와 그 행의 실패 사유(열 이름·형식 이름만의 고정 글, 예외 글·값은 넣지 않는다, D5). <see cref="NotSupportedException"/> 은 잡지 않는다(표가 실패). 원본 행은 바꾸지 않는다(실패 행 키를 원본 값으로 남긴다).
        /// </summary>
        public bool TryToTarget(object?[] row, out object?[] values, out string? error)
        {
            var target = _targetCodec ?? throw new InvalidOperationException("같은 DBMS 복사는 값을 바꾸지 않습니다.");
            var converted = new object?[row.Length];
            for (var i = 0; i < row.Length; i++)
            {
                try
                {
                    converted[i] = row[i] is null ? null : target.FromPortable(_codec.ToPortable(row[i], _sourceTypes[i]), Columns[i].ServerType);
                }
                catch (Exception ex) when (ex is PortableConversionException or InvalidCastException or FormatException or OverflowException)
                {
                    // 코덱 예외 글에는 행 값(숫자·날짜 등)이 들어 있을 수 있어 사유에 넣지 않는다: 열 이름·형식 이름만으로 만든 고정 글.
                    values = [];
                    error = $"열 {CopyColumns[i]} 의 값(원본 형식 {_sourceTypes[i]})을 대상 형식({Columns[i].ServerType})으로 바꾸지 못했습니다.";
                    return false;
                }
            }

            values = converted;
            error = null;
            return true;
        }

        /// <summary>원본 행에 마스킹을 건 새 행. 원본 값은 어디에도 남기지 않는다.</summary>
        public object?[] Apply(object?[] row)
        {
            foreach (var (index, rule, maxLength, fixedValue, text) in _masks)
            {
                row[index] = text
                    ? MaskFunctions.Apply(rule, row[index] as string, _salt, maxLength)
                    : rule.Kind == MaskKind.Fixed ? fixedValue : null;
            }

            return row;
        }

        /// <summary>실패 행 기록용 키 글자. 키 열이 없으면 빈 사전(다시 넣기 불가).</summary>
        public Dictionary<string, string?> KeyOf(object?[] row)
        {
            var key = new Dictionary<string, string?>(StringComparer.Ordinal);
            for (var i = 0; i < _keyIndexes.Length; i++)
            {
                key[KeyNames[i]] = _codec.ToKeyText(row[_keyIndexes[i]], _keyTypes[i]);
            }

            return key;
        }

        /// <summary>실패 행 키 글자 → 다시 읽기 바인드(<c>K1</c>…<c>Kn</c>).</summary>
        public Dictionary<string, BindValue> KeyBinds(FailedRow row)
        {
            var binds = new Dictionary<string, BindValue>(StringComparer.Ordinal);
            for (var i = 0; i < KeyNames.Count; i++)
            {
                if (!row.Key.TryGetValue(KeyNames[i], out var text))
                {
                    throw new InvalidOperationException($"{row.Table}: 실패 행 기록에 키 열 {KeyNames[i]} 이(가) 없습니다.");
                }

                binds["K" + (i + 1).ToString(CultureInfo.InvariantCulture)] =
                    new BindValue(_codec.BindTypeOf(_keyTypes[i]), _codec.FromKeyText(text, _keyTypes[i]));
            }

            return binds;
        }

        private static int IndexOf(IReadOnlyList<string> columns, string name)
        {
            for (var i = 0; i < columns.Count; i++)
            {
                if (string.Equals(columns[i], name, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }
    }
}
