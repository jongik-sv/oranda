using Oranda.Core.Execution;

namespace Oranda.Core.Schema.TableEdit;

/// <summary>문장에 붙는 표시(미리보기·묶음의 ⚠, 검사 계획 입력).</summary>
[Flags]
public enum TableEditMarks
{
    None = 0,

    /// <summary>서버 이름(SYS_C…) 제약을 그 이름으로 다룬다 — 다른 DB 에서 실패(TE-8).</summary>
    ServerName = 1,

    /// <summary>되돌릴 수 없는 DROP(열·제약·인덱스).</summary>
    Irreversible = 2,

    /// <summary>바꾸기를 위해 지우고 다시 만드는 짝의 한쪽(제약·인덱스 정의 변경, 가상 식 DROP + ADD).</summary>
    Recreate = 4,
}

/// <summary>문장이 서버의 줄 하나에 하는 일(중간 실패 뒤 다시 계산 <see cref="TableDraftRebase"/> 가 성공한 문장만 원본에 적용해 본다).</summary>
public enum TableEditEffectKind
{
    /// <summary>이름·있음에 영향 없음(MODIFY·주석·ENABLE/DISABLE).</summary>
    None,

    /// <summary>줄을 지운다.</summary>
    Drop,

    /// <summary>줄 이름을 <see cref="TableEditEffect.Name"/> 으로 바꾼다.</summary>
    Rename,

    /// <summary>줄을 <see cref="TableEditEffect.Name"/> 으로 만든다.</summary>
    Create,

    /// <summary>새 테이블 CREATE TABLE: 지우지 않은 열과 FK 가 아닌 제약을 모두 만든다.</summary>
    CreateTable,

    /// <summary>테이블 MOVE(설계 18.2): 인덱스가 UNUSABLE 이 될 수 있다(뒤 <see cref="Rebuild"/> 가 살림).</summary>
    Move,

    /// <summary>인덱스 <see cref="TableEditEffect.Name"/> 을 REBUILD(MOVE 뒤).</summary>
    Rebuild,
}

/// <summary>문장 효과.</summary>
public sealed record TableEditEffect(TableEditEffectKind Kind, string? Name = null)
{
    public static TableEditEffect None { get; } = new(TableEditEffectKind.None);
}

/// <summary>
/// 문장 하나와 그 출처. <see cref="Statement"/> 의 <see cref="SqlStatement.Text"/> 가 미리보기에 보이고 그대로 실행·저장된다(설계 4장).
/// </summary>
/// <param name="RowKey">나온 편집 줄(<see cref="TableDraft.TableRowKey"/> = 테이블)</param>
public sealed record TableEditStatement(SqlStatement Statement, string RowKey, TableEditPage Page, TableEditMarks Marks)
{
    /// <summary>이 문장이 <see cref="RowKey"/> 줄에 하는 일(페이지 = 열·제약·인덱스).</summary>
    public TableEditEffect Effect { get; init; } = TableEditEffect.None;
}

/// <summary>편집 하나의 문장 목록(실행 순서, 설계 8.3).</summary>
public sealed record TableEditScript(IReadOnlyList<TableEditStatement> Statements)
{
    public static TableEditScript Empty { get; } = new([]);

    public bool IsEmpty => Statements.Count == 0;

    /// <summary>실행 엔진에 보낼 문장(같은 객체).</summary>
    public IReadOnlyList<SqlStatement> SqlStatements => [.. Statements.Select(s => s.Statement)];

    /// <summary>미리보기 글: 문장마다 끝에 <c>;</c>, 문장 사이 <paramref name="newline"/>.</summary>
    public string PreviewText(string newline = "\n") =>
        string.Join(newline, Statements.Select(s => s.Statement.Text + ";"));
}
