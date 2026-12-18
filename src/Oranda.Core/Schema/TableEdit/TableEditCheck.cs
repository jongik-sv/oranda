using Oranda.Core.Connection;
using Oranda.Core.Metadata;

namespace Oranda.Core.Schema.TableEdit;

/// <summary>서버에 물어야 하는 검사 하나의 종류(<see cref="ITableEditChecks"/> 멤버와 짝). 값을 더할 때는 끝에 덧붙인다.</summary>
public enum TableEditCheckKind
{
    /// <summary>줄이는 길이에 넘치는 값(<see cref="ITableEditChecks.OverflowCountAsync"/>).</summary>
    Overflow,

    /// <summary>NULL 아닌 값이 있나 — 데이터가 있으면 안 되는 형식 변경(<see cref="ITableEditChecks.NonNullCountAsync"/>).</summary>
    NonNull,

    /// <summary>NULL 행(<see cref="ITableEditChecks.NullCountAsync"/>).</summary>
    Nulls,

    DuplicateKeys,
    Orphans,
    CheckViolations,

    /// <summary>가상 식 5줄 계산(<see cref="ITableEditChecks.PreviewExpressionAsync"/>).</summary>
    Expression,

    NameExists,

    /// <summary>테이블을 쓰는 객체(DROP COLUMN ⚠ 에 붙임).</summary>
    Dependents,

    /// <summary>행이 있나(기본값 없는 NOT NULL 새 열, <see cref="ITableEditChecks.CountRowsAsync"/>).</summary>
    Rows,

    /// <summary>새 테이블 식 문법(<see cref="ITableEditChecks.ValidateExpressionAsync"/>).</summary>
    ExpressionSyntax,

    /// <summary>운영 큰 테이블(<see cref="ITableEditChecks.NumRowsAsync"/> ≥ 기준).</summary>
    LargeTable,

    /// <summary>MOVE 로 다시 쓸 행 수(<see cref="ITableEditChecks.NumRowsAsync"/>, 늘 ⚠, 설계 18.2).</summary>
    TableRewrite,
}

/// <summary>
/// 서버에 물을 검사 하나. 쓰는 칸은 종류마다 다르다: Overflow(<see cref="Column"/>·<see cref="Target"/>), NonNull·Nulls(<see cref="Column"/>),
/// DuplicateKeys(<see cref="Columns"/>), Orphans(<see cref="Columns"/>·<see cref="ReferencedTable"/>·<see cref="ReferencedColumns"/>),
/// CheckViolations(<see cref="Condition"/>), Expression(<see cref="Expression"/>·<see cref="Columns"/>), ExpressionSyntax(<see cref="Expression"/>·<see cref="ColumnDrafts"/>),
/// NameExists(<see cref="Name"/>·<see cref="NameKind"/>), Dependents·Rows·LargeTable(없음). 이름은 지금 서버에 있는 이름(이름 바꾸기 전, 사전 표기)이다.
/// </summary>
/// <param name="Code">걸렸을 때의 판정 종류</param>
/// <param name="RowKey">편집 줄</param>
/// <param name="Subject">대상 이름(문구용)</param>
public sealed record TableEditCheck(TableEditCheckKind Kind, CheckCode Code, string RowKey, string? Subject)
{
    public string? Column { get; init; }

    public IReadOnlyList<string> Columns { get; init; } = [];

    public ColumnDraft? Target { get; init; }

    public DbObjectRef? ReferencedTable { get; init; }

    public IReadOnlyList<string> ReferencedColumns { get; init; } = [];

    public string? Condition { get; init; }

    public string? Expression { get; init; }

    public string? Name { get; init; }

    public TableEditNameKind NameKind { get; init; }

    /// <summary>새 테이블 식 문법 확인에 쓰는 열 정의.</summary>
    public IReadOnlyList<ColumnDraft> ColumnDrafts { get; init; } = [];
}

/// <summary>검사 계획: 서버 없이 정해지는 판정(<see cref="Findings"/>: ⚠ 서버 이름·되돌릴 수 없음 등)과 서버에 물을 검사(<see cref="Checks"/>).</summary>
public sealed record TableEditCheckPlan(IReadOnlyList<CheckFinding> Findings, IReadOnlyList<TableEditCheck> Checks)
{
    public static TableEditCheckPlan Empty { get; } = new([], []);
}

/// <summary>검사 조건(설계 10장).</summary>
public sealed record TableEditCheckOptions
{
    /// <summary>접속 환경. 운영이면 큰 테이블 ⚠(LongLock)을 본다.</summary>
    public ConnectionEnvironment Environment { get; init; }

    /// <summary>큰 테이블 기준 행 수(기본 100만, 설계 10장).</summary>
    public long LargeTableRows { get; init; } = 1_000_000;

    /// <summary>검사 질의 하나의 시간 제한(기본 10초). 넘으면 ⚠ 「확인 못 함」.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>가상 식 미리보기 줄 수(설계 7.6).</summary>
    public int PreviewRows { get; init; } = 5;

    /// <summary>접속한 서버(방언 기능 판정). 모르면 null.</summary>
    public ServerInfo? Server { get; init; }
}
