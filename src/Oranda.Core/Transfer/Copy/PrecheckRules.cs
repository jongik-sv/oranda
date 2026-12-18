using System.Globalization;
using Oranda.Core.Connection;
using Oranda.Core.Metadata;
using Oranda.Core.Transfer.Copy.CrossDbms;

namespace Oranda.Core.Transfer.Copy;

/// <summary>
/// 사전 점검의 순수 판정(DB 를 부르지 않는다). 열 목록·키 열·필요 권한을 고르는 함수는 실행기(T9)도 같이 쓴다:
/// 점검이 본 열과 실행기가 넣는 열이 달라지지 않게 한곳에서 정한다.
/// 형식 지원 여부는 DBMS 의 <see cref="IBulkValueCodec.IsSupported"/>(실행기의 바인드 형식 목록과 같음, 설계 8.3)로 본다.
/// </summary>
public static partial class PrecheckRules
{
    // ---- 열 목록(점검과 실행기가 공유) ----

    /// <summary>
    /// 복사할 열(<see cref="CopyTablePlan.Columns"/>). 원본 열 순서, 숨김 열 포함.
    /// 가상 열(양쪽)·대상에 없는 열·<see cref="TableRule.SkipColumns"/>·지원하지 않는 형식 열(<paramref name="codec"/>)은 뺀다(메모 D10).
    /// 원본·대상이 같은 DBMS 일 때 쓴다(코덱 하나로 양쪽 형식을 본다).
    /// </summary>
    public static IReadOnlyList<string> SelectColumns(IBulkValueCodec codec, TableInfo source, TableInfo target, TableRule rule)
        => SelectColumns(codec, codec, source, target, rule);

    /// <summary>
    /// <see cref="SelectColumns(IBulkValueCodec, TableInfo, TableInfo, TableRule)"/> 와 같되 원본 열 형식은 <paramref name="sourceCodec"/>,
    /// 대상 열 형식은 <paramref name="targetCodec"/> 으로 본다(xdb-copy XC2, 원본·대상 부품 분리).
    /// </summary>
    public static IReadOnlyList<string> SelectColumns(IBulkValueCodec sourceCodec, IBulkValueCodec targetCodec, TableInfo source, TableInfo target, TableRule rule)
        => SelectColumnsCore(sourceCodec, targetCodec, source, target, rule, null);

    /// <summary>
    /// 교차 복사(원본·대상 DBMS 가 다름)의 복사할 열. 원본 열은 읽을 수 있는 형식(<see cref="IBulkValueCodec.IsReadable"/>)이고 <see cref="CrossTypeMap"/> 이
    /// 옮길 형식이 있다고 본 열만 남긴다 — 실행기(<c>CopyRunner</c>)가 SELECT·DML 에 넣는 열과 같다. 옮길 형식이 없는 열은 <see cref="CompareColumns(IBulkValueCodec, IBulkValueCodec, TableInfo, TableInfo, TableRule, string?, Dbms, Dbms, bool)"/>
    /// 가 <see cref="CopyCheckCodes.ColumnDropped"/> 로 알린다. 값은 원본 형식을 대상 DBMS 로 옮긴 형식(<see cref="CrossColumnMapping.BindType"/>, D3)으로 묶으므로
    /// 대상 코덱이 그 형식을 쓸 수 있는지만 본다(대상 열 형식과의 차이는 서버가 바꾼다). <paramref name="targetFromSource"/> 는 호출부 호환을 위해 남겼고 판정에 쓰지 않는다.
    /// </summary>
    public static IReadOnlyList<string> SelectColumns(IBulkValueCodec sourceCodec, IBulkValueCodec targetCodec, TableInfo source, TableInfo target, TableRule rule,
                                                      Dbms sourceDbms, Dbms targetDbms, bool targetFromSource = false)
        => SelectColumnsCore(sourceCodec, targetCodec, source, target, rule, sourceDbms == targetDbms ? null : (sourceDbms, targetDbms));

    private static List<string> SelectColumnsCore(IBulkValueCodec sourceCodec, IBulkValueCodec targetCodec, TableInfo source, TableInfo target, TableRule rule,
                                                (Dbms Source, Dbms Target)? cross)
    {
        ArgumentNullException.ThrowIfNull(sourceCodec);
        ArgumentNullException.ThrowIfNull(targetCodec);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(rule);
        var targetColumns = target.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var skip = rule.SkipColumns.ToHashSet(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var column in source.Columns)
        {
            if (column.IsVirtual || skip.Contains(column.Name) || !targetColumns.TryGetValue(column.Name, out var t) || t.IsVirtual)
            {
                continue;
            }

            if (cross is { } pair)
            {
                var map = CrossTypeMap.Map(pair.Source, pair.Target, column);
                // 값은 원본 형식을 대상 DBMS 로 옮긴 형식(BindType)으로 묶는다(D3): 대상 코덱이 그 형식을 쓸 수 있어야 한다. 대상 열 형식과의 차이는 서버가 바꾼다.
                if (!CrossTableMap.IsDropped(map, column, sourceCodec) && targetCodec.IsCrossWritable(map.BindType!))
                {
                    result.Add(column.Name);
                }

                continue;
            }

            if (sourceCodec.IsSupported(column.DataType) && targetCodec.IsSupported(t.DataType))
            {
                result.Add(column.Name);
            }
        }

        return result;
    }

    /// <summary>
    /// 교차 복사(<paramref name="sourceDbms"/> ≠ <paramref name="targetDbms"/>)에서 대상으로 옮길 형식이 없거나 읽을 수 없어 복사에서 빠지는 열 이름.
    /// <see cref="CompareColumns(IBulkValueCodec, IBulkValueCodec, TableInfo, TableInfo, TableRule, string?, Dbms, Dbms, bool)"/> 의
    /// <see cref="CopyCheckCodes.ColumnDropped"/> 판정과 같다(가상·건너뜀·대상에 없는 열은 뺀 열이 아니다). 같은 DBMS 면 빈 집합.
    /// </summary>
    public static HashSet<string> CrossDroppedColumns(IBulkValueCodec sourceCodec, TableInfo source, TableInfo target, TableRule rule, Dbms sourceDbms, Dbms targetDbms)
    {
        ArgumentNullException.ThrowIfNull(sourceCodec);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(rule);
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (sourceDbms == targetDbms)
        {
            return result;
        }

        var targetColumns = target.Columns.ToDictionary(c => c.Name, StringComparer.Ordinal);
        var skip = rule.SkipColumns.ToHashSet(StringComparer.Ordinal);
        foreach (var column in source.Columns)
        {
            if (column.IsVirtual || skip.Contains(column.Name) || !targetColumns.TryGetValue(column.Name, out var t) || t.IsVirtual)
            {
                continue;
            }

            if (CrossTableMap.IsDropped(CrossTypeMap.Map(sourceDbms, targetDbms, column), column, sourceCodec))
            {
                result.Add(column.Name);
            }
        }

        return result;
    }

    /// <summary>
    /// Oracle 카탈로그(<c>*_TAB_COLS.VIRTUAL_COLUMN</c>)는 XMLTYPE 열을 가상 열로 표시한다(실제 저장은 숨은 SYS_NC…$ LOB 열). 그대로 두면 복사가 이 열을 「값을 넣지 않는 가상 열」로
    /// 조용히 건너뛰어 사전 점검에 아무 항목도 나지 않는다(xdb-copy XC8c). 교차 복사에서만 가상 열 표시를 지워 형식 판정이 그 열을 보게 한다(<c>ColumnDropped</c> 확인).
    /// 같은 DBMS 는 예전처럼 빼고 복사하되 <see cref="SameDbmsXmlTypeNotes"/> 가 확인 항목으로 알린다(같은 DBMS 동작 불변). XMLTYPE 가상 열이 없으면 <paramref name="table"/> 그대로.
    /// </summary>
    public static TableInfo ClearXmlTypeVirtual(TableInfo table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table.Columns.Any(IsXmlTypeVirtual)
            ? table with { Columns = [.. table.Columns.Select(c => IsXmlTypeVirtual(c) ? c with { IsVirtual = false } : c)] }
            : table;
    }

    /// <summary>
    /// 같은 DBMS 복사: 가상 열로 표시된 XMLTYPE 열은 예전처럼 빼고 복사한다. 막지 않고 열마다 <see cref="CopyCheckCodes.ColumnDropped"/> 확인 항목으로 알린다
    /// (사용자 원칙 「안 되면 그 열을 빼고 알림」). 규칙에서 건너뛰기로 고른 열은 알리지 않는다. 교차 복사는 형식 지도가 판정하므로 빈 목록.
    /// </summary>
    public static IReadOnlyList<CheckItem> SameDbmsXmlTypeNotes(TableInfo source, TableRule rule, string table, Dbms sourceDbms, Dbms targetDbms)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(rule);
        if (sourceDbms != targetDbms)
        {
            return [];
        }

        var skip = rule.SkipColumns.ToHashSet(StringComparer.Ordinal);
        return [.. source.Columns.Where(c => IsXmlTypeVirtual(c) && !skip.Contains(c.Name))
            .Select(c => new CheckItem(table, CopyCheckCodes.ColumnDropped, CheckLevel.Confirm,
                $"{table}.{c.Name}: XMLTYPE 열은 복사하지 않습니다(이 열을 빼고 복사합니다).") { Column = c.Name })];
    }

    private static bool IsXmlTypeVirtual(ColumnInfo c)
        => c.IsVirtual && CrossTypeMap.Normalize(c.DataType) is "XMLTYPE" or "SYS.XMLTYPE";

    /// <summary>
    /// 「테이블 다시 만들기」 뒤의 대상 구조: 원본 구조를 대상 소유자 이름으로 둔다. IDENTITY 는 <see cref="CreateTableDdl"/> 이
    /// <c>BY DEFAULT</c> 로 만들므로 값을 넣을 수 있다(<see cref="ColumnInfo.IsIdentity"/> = 거짓, 메모 D12 와 같은 표기).
    /// 점검·실행기는 이 구조로 열·키·문장을 정한다(<see cref="CopyTablePlan.Target"/>).
    /// </summary>
    public static TableInfo AsRecreated(TableInfo source, string targetOwner) =>
        source with
        {
            Table = new DbObjectRef(targetOwner, source.Table.Name, "TABLE"),
            Columns = [.. source.Columns.Select(c => c.IsIdentity ? c with { IsIdentity = false } : c)],
        };

    /// <summary>대상 PK 열. PK 가 없거나 일부가 복사 열에 없으면 빈 목록이다(메모 D11).</summary>
    public static IReadOnlyList<string> KeyColumns(TableInfo target, IReadOnlyList<string> columns)
    {
        var pk = target.Constraints.FirstOrDefault(c => c.Kind == ConstraintKind.PrimaryKey);
        if (pk is null || pk.Columns.Count == 0)
        {
            return [];
        }

        return pk.Columns.All(c => columns.Contains(c, StringComparer.Ordinal)) ? pk.Columns : [];
    }

    /// <summary>
    /// 적재를 MERGE 문장으로 하는가: PK 가 있는 표의 「같은 범위 지우고 넣기」·「PK 기준 MERGE」(규칙 「전체」의 기본)는 MERGE 로 넣는다(설계 8.2, 범위 밖에 남은 옛 행이 PK 충돌을 내지 않게). 「비우고 넣기」는 모든 행을 지운 뒤라 INSERT 로 충분하고 UPDATE 권한이 필요 없다.
    /// 실행기(<c>CopyRunner.DmlFor</c>)의 판정과 같아야 하므로 점검의 필요 권한(UPDATE)도 이 판정으로 정한다.
    /// </summary>
    public static bool UsesMerge(TableRule rule, IReadOnlyList<string> keyColumns)
        => keyColumns.Count > 0 && rule.Action is TargetAction.DeleteRangeInsert or TargetAction.MergeByPk;

    /// <summary>대상 표에 필요한 객체 권한(SELECT 는 건수 비교용). 실제로 보낼 문장을 따른다.</summary>
    public static IReadOnlyList<string> RequiredTargetPrivileges(TableRule rule, IReadOnlyList<string> keyColumns)
    {
        var needed = new List<string> { "SELECT", "INSERT" };
        if (rule.Action is TargetAction.DeleteAllInsert or TargetAction.DeleteRangeInsert)
        {
            needed.Add("DELETE");
        }

        if (UsesMerge(rule, keyColumns))
        {
            needed.Add("UPDATE");
        }

        return needed;
    }

    // ---- 기간 ----

    /// <summary>
    /// 기간 규칙이 있는데 계산한 범위(시작 포함·끝 제외)가 비었으면 오류 항목 하나(<see cref="CopyCheckCodes.EmptyPeriod"/>), 아니면 null.
    /// 예: 직접 지정 2026-11-01 ~ 2026-11-01 「미만」.
    /// </summary>
    public static CheckItem? EmptyPeriod(CopyJob job, ResolvedPeriod period)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(period);
        if (period is not { From: { } from, To: { } to } || from < to
            || !job.Tables.Any(r => r.Kind == RuleKind.Period))
        {
            return null;
        }

        var hint = job.Period is { Kind: PeriodKind.Custom, EndInclusive: false } && from == to
            ? " 끝 날짜를 하루 늦추거나 「끝 날짜 포함」을 고르세요."
            : " 끝 날짜를 시작보다 늦게 고르세요.";
        return new CheckItem(null, CopyCheckCodes.EmptyPeriod, CheckLevel.Error,
            string.Create(CultureInfo.InvariantCulture,
                $"기간 {from:yyyy-MM-dd} 이상 {to:yyyy-MM-dd} 미만에 드는 날이 없어 기간 규칙 테이블은 한 행도 복사하지 않습니다.{hint}"));
    }

    // ---- 계정(묶음 B) ----

    /// <summary>
    /// 대상 접속 계정(<paramref name="sessionUser"/>)이 아닌 계정의 표에 쓰는 규칙이 있으면 확인 항목 하나(<see cref="CopyCheckCodes.OtherOwnerTargets"/>), 없으면 null.
    /// 계정·표 수와 그중 지우는 표 수를 적는다(실행 확인 대화상자와 같은 셈).
    /// </summary>
    public static CheckItem? OtherOwnerTargets(CopyJob job, string sessionUser)
    {
        ArgumentNullException.ThrowIfNull(job);
        var owners = CopyOwners.OtherTargetOwners(job, sessionUser);
        if (owners.Count == 0)
        {
            return null;
        }

        var rules = job.Tables.Where(r => r.Kind != RuleKind.Exclude
                                          && owners.Contains(CopyOwners.Target(job, r), CopyOwners.OwnerComparer)).ToList();
        var deleting = rules.Count(r => r.Action is TargetAction.DeleteAllInsert or TargetAction.DeleteRangeInsert or TargetAction.Recreate);
        var n = rules.Count.ToString(CultureInfo.InvariantCulture);
        var what = deleting == rules.Count
            ? $"테이블 {n}개를 지우고 넣습니다"
            : $"테이블 {n}개에 씁니다(그중 {deleting.ToString(CultureInfo.InvariantCulture)}개는 지우고 넣습니다)";
        return new CheckItem(null, CopyCheckCodes.OtherOwnerTargets, CheckLevel.Confirm,
            $"대상 접속 계정({sessionUser})이 아닌 계정 {string.Join(", ", owners)} 의 {what}: {string.Join(", ", rules.Select(r => CopyOwners.TargetName(job, r)))}.");
    }
}
