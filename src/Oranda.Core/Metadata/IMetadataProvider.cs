using Oranda.Core.Sessions;

namespace Oranda.Core.Metadata;

/// <summary>
/// 스키마·객체·열·제약·인덱스·주석·패키지 멤버·DDL 읽기(TRD 4.7, AI 확장 지점 4.10).
/// 뷰 계열(dba_/all_/user_)은 <c>ServerCapabilities</c> 로 고르고, 쿼리는 카탈로그 <c>meta.*</c> 에서 꺼낸다.
/// 구현: Oranda.Oracle <c>OracleMetadataProvider</c>(partial, 파일별 소유 Task 는 docs/design/design.md).
/// TRD 6장의 세 메서드 외 나머지는 TSK-02-03 이 덧붙였다.
/// </summary>
public interface IMetadataProvider
{
    /// <summary>스키마(사용자) 이름 목록. TSK-04-04.</summary>
    Task<IReadOnlyList<string>> ListSchemasAsync(ISession s, CancellationToken ct);

    /// <summary>객체 이름 목록(유형·이름 패턴·상태 필터). TSK-04-04.</summary>
    Task<IReadOnlyList<DbObjectRef>> ListObjectsAsync(ISession s, ObjectQuery q, CancellationToken ct);

    /// <summary>
    /// 이름이 <paramref name="namePrefix"/> 로 시작하는 모든 스키마의 객체를 찾는다(대소문자를 가린다, 이름순, 최대 <paramref name="limit"/>개).
    /// 키 입력마다 불리므로 전체 목록을 읽지 않고 찾는 구현을 둔다. 기본 구현은 목록을 받아 거른다.
    /// </summary>
    async Task<IReadOnlyList<DbObjectRef>> FindObjectsByPrefixAsync(ISession s, string namePrefix, int limit, CancellationToken ct)
    {
        var all = await ListObjectsAsync(s, new ObjectQuery(), ct).ConfigureAwait(false);
        return
        [
            .. all.Where(o => o.Name.StartsWith(namePrefix, StringComparison.Ordinal))
                .OrderBy(o => o.Name, StringComparer.Ordinal)
                .Take(limit),
        ];
    }

    /// <summary>테이블·뷰의 열·제약·인덱스·주석. TSK-04-04.</summary>
    Task<TableInfo> GetTableAsync(ISession s, DbObjectRef table, CancellationToken ct);

    /// <summary>
    /// 소유자 하나의 테이블·뷰 주석(이름 → 주석, 주석이 있는 것만). 스키마 브라우저 트리가 이름 옆에 흐리게 보인다.
    /// 기본 구현은 빈 사전(주석을 보이지 않는다).
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> ListTableCommentsAsync(ISession s, string owner, CancellationToken ct)
        => Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>(StringComparer.Ordinal));

    /// <summary>
    /// 소유자 하나의 테이블·뷰 컬럼 이름과 주석(<see cref="ColumnText"/>). 스키마 브라우저 필터가 「컬럼명」·「컬럼 comment」 로 테이블을 찾을 때 한 번 읽어 둔다.
    /// 기본 구현은 빈 목록(컬럼으로 찾지 않는다).
    /// </summary>
    Task<IReadOnlyList<ColumnText>> ListColumnTextsAsync(ISession s, string owner, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<ColumnText>>([]);

    /// <summary>
    /// 소유자 하나의 세부 종류·상태 표식(<see cref="ObjectMark"/>, 표식이 있는 객체만). 캐시에 있는 것으로 바로 답하고 서버를 기다리지 않는다:
    /// 캐시의 표식이 지금 목록보다 낡았으면 뒤에서 보조 질의(<c>meta.marks_*</c>)를 시작하고, 끝나면 <see cref="ObjectMarksRefreshed"/> 를 낸다.
    /// 보조 질의가 실패해도(권한·시간 초과) 목록·화면을 막지 않는다(그 표식만 빈다). 기본 구현은 빈 사전(표식 없음).
    /// </summary>
    Task<IReadOnlyDictionary<DbObjectRef, ObjectMark>> ListObjectMarksAsync(ISession s, string owner, CancellationToken ct)
        => Task.FromResult<IReadOnlyDictionary<DbObjectRef, ObjectMark>>(new Dictionary<DbObjectRef, ObjectMark>());

    /// <summary>
    /// 프로시저·함수·패키지의 멤버와 인자(all_arguments). 단독 프로시저면 원소 1개. TSK-04-04.
    /// </summary>
    Task<IReadOnlyList<ProcedureInfo>> GetProceduresAsync(ISession s, DbObjectRef obj, CancellationToken ct);

    /// <summary>DBMS_METADATA DDL. TSK-07-03.</summary>
    Task<string> GetDdlAsync(ISession s, DbObjectRef obj, DdlOptions o, CancellationToken ct);

    /// <summary>객체 상세 탭(파티션·권한·의존·통계·크기 등). TSK-07-03.</summary>
    Task<ObjectDetail> GetObjectDetailAsync(ISession s, DbObjectRef obj, CancellationToken ct);

    /// <summary>
    /// 상세 탭 목록(DL-1): 탭 머리를 곧바로 보이려고 질의 없이(표·뷰는 캐시된 <see cref="GetTableAsync"/> 한 번) 만든다. 표 구역은 이미 읽힌 채로 온다.
    /// 나머지 탭은 고를 때 <see cref="GetDetailPartAsync"/> 로 읽는다. 기본 구현은 상세 전체를 읽어 모든 탭을 읽힌 채로 준다.
    /// </summary>
    async Task<ObjectDetailOutline> GetDetailOutlineAsync(ISession s, DbObjectRef obj, CancellationToken ct)
        => ObjectDetailOutline.FromDetail(await GetObjectDetailAsync(s, obj, ct).ConfigureAwait(false));

    /// <summary>
    /// 상세 구역 하나만 읽는다(DL-1). 행이 없거나 덧붙이는 구역을 읽을 권한이 없으면 빈 목록. 기본 구현은 상세 전체를 읽어 모든 구역을 준다(부르는 쪽이 제목으로 고른다).
    /// </summary>
    async Task<IReadOnlyList<DetailSection>> GetDetailPartAsync(ISession s, DbObjectRef obj, DetailPart part, CancellationToken ct)
        => (await GetObjectDetailAsync(s, obj, ct).ConfigureAwait(false)).Sections;

    /// <summary>PL/SQL 소스(all_source). 명세/본문은 <see cref="DbObjectRef.ObjectType"/> 로 구분. TSK-08-01.</summary>
    Task<string> GetSourceAsync(ISession s, DbObjectRef obj, CancellationToken ct);

    /// <summary>서버 컴파일 오류·경고(all_errors). TSK-08-01.</summary>
    Task<IReadOnlyList<CompileError>> GetCompileErrorsAsync(ISession s, DbObjectRef obj, CancellationToken ct);

    /// <summary>
    /// 이름 풀이 한 단계: <c>owner.name</c> 이 그 스키마의 표·뷰인지, 시노님이면 가리키는 곳(<see cref="SynonymResolver"/> 가 따라간다).
    /// 사전에 없거나 읽지 못하면 null. 기본 구현은 늘 null(시노님을 풀지 않는다).
    /// </summary>
    Task<NameStep?> GetNameStepAsync(ISession s, string owner, string name, CancellationToken ct) => Task.FromResult<NameStep?>(null);

    /// <summary>
    /// Java 저장 객체(JAVA SOURCE·JAVA CLASS·JAVA RESOURCE) 목록. 객체 목록 캐시(<see cref="ListObjectsAsync"/>)와 따로, 스키마를 펼칠 때만 그 소유자로 묻는다
    /// (SYS 쪽 Java 클래스는 수만 개라 전체 목록·캐시에 넣지 않는다). 쓰는 조건: <see cref="ObjectQuery.Owner"/>(필수)·유형·이름 패턴·INVALID 만·<see cref="ObjectQuery.Limit"/>.
    /// 서버에 Java(JVM)가 없으면 빈 목록. 기본 구현은 늘 빈 목록(TSK-14-22).
    /// </summary>
    Task<IReadOnlyList<JavaObjectInfo>> ListJavaObjectsAsync(ISession s, ObjectQuery q, CancellationToken ct)
        => Task.FromResult<IReadOnlyList<JavaObjectInfo>>([]);

    /// <summary>서버에 Java(JVM, <c>SYS.DBMS_JAVA</c>)가 있나. 없으면 Java 객체를 컴파일하지 않는다(TSK-14-23). 기본 구현은 false(모른다 = 없다).</summary>
    Task<bool> IsJavaAvailableAsync(ISession s, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// 객체 목록 캐시의 기준 시각: 서버의 전체 목록을 마지막으로 받아 맞춘 때(UTC, <c>meta_source.refreshed_at</c>). 스키마 브라우저가 「목록 기준 시각」으로 보인다.
    /// 캐시가 없거나(무효화 포함) 캐시를 쓰지 않는 구현은 null. 기본 구현은 늘 null.
    /// </summary>
    Task<DateTimeOffset?> GetObjectListRefreshedAtAsync(ISession s, CancellationToken ct) => Task.FromResult<DateTimeOffset?>(null);

    /// <summary>
    /// 소유자 <paramref name="owner"/> 의 유형 <paramref name="objectType"/> 객체 목록만 서버에서 다시 받아 캐시의 그 유형 행을 바꾼다
    /// (새로 생긴 것은 넣고 사라진 것은 지운다. 스키마 브라우저의 범주 노드 새로 고침). 세션이 바쁘면 보통 명령처럼 차례를 기다린다.
    /// 기본 구현은 할 일이 없다(캐시가 없으면 목록 조회가 늘 서버를 읽는다): 바뀐 것 없음.
    /// </summary>
    Task<ObjectListChange> RefreshObjectTypeAsync(ISession s, string owner, string objectType, CancellationToken ct) => Task.FromResult(ObjectListChange.None);

    /// <summary>
    /// 이 접속(<see cref="ISession.DbKey"/>)의 객체 목록 캐시를 모두 비우고 서버의 전체 목록을 바로 다시 받는다(「메타데이터 캐시 초기화」).
    /// 세션이 바쁘면 보통 명령처럼 차례를 기다린다. 기본 구현은 할 일이 없다: 바뀐 것 없음.
    /// </summary>
    Task<ObjectListChange> ResetObjectListCacheAsync(ISession s, CancellationToken ct) => Task.FromResult(ObjectListChange.None);

    /// <summary>
    /// 객체들의 상세 캐시(테이블 정보 등)만 비운다. 목록·트리는 그대로(통계 수집 뒤: DDL 시각은 그대로인데 사전 값이 바뀌었다).
    /// 다음 상세 읽기는 서버를 다시 읽는다. 기본 구현은 캐시가 없어 할 일이 없다.
    /// </summary>
    Task ForgetObjectDetailsAsync(ISession s, IReadOnlyList<DbObjectRef> objects, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Java 저장 객체 하나. <see cref="Ref"/> 의 이름은 사전의 짧은 이름(object_name, 키), <see cref="LongName"/> 은 <c>DBMS_JAVA.LONGNAME</c> 으로 푼 긴 이름
/// (예 <c>com/example/Util</c>, 풀 수 없으면 짧은 이름 그대로). <see cref="Status"/> 는 VALID/INVALID.
/// </summary>
public sealed record JavaObjectInfo(DbObjectRef Ref, string LongName, string? Status);

/// <summary>
/// 객체 참조. <see cref="ObjectType"/> 은 Oracle OBJECT_TYPE 그대로(<c>TABLE</c>, <c>PACKAGE BODY</c>).
/// <see cref="SubName"/> 은 패키지 멤버·파티션 이름 등(없으면 null).
/// </summary>
public sealed record DbObjectRef(string Owner, string Name, string ObjectType, string? SubName = null);

/// <summary>테이블·뷰 컬럼 하나의 이름과 주석(<see cref="IMetadataProvider.ListColumnTextsAsync"/>). 주석이 없으면 null.</summary>
public sealed record ColumnText(string Table, string Column, string? Comment);

/// <summary>객체 목록 조건. 이름 패턴은 SQL LIKE 형식이며 서버 쿼리에 넣는다(TRD 4.7).</summary>
public sealed record ObjectQuery
{
    public string? Owner { get; init; }

    /// <summary>빈 목록 = 모든 유형.</summary>
    public IReadOnlyList<string> ObjectTypes { get; init; } = [];

    public string? NamePattern { get; init; }

    public bool InvalidOnly { get; init; }

    public DateTimeOffset? CreatedAfter { get; init; }

    public DateTimeOffset? ModifiedAfter { get; init; }

    /// <summary>null = 제한 없음.</summary>
    public int? Limit { get; init; }
}

public sealed record TableInfo(DbObjectRef Table, IReadOnlyList<ColumnInfo> Columns)
{
    public IReadOnlyList<ConstraintInfo> Constraints { get; init; } = [];

    public IReadOnlyList<IndexInfo> Indexes { get; init; } = [];

    public string? Comment { get; init; }

    /// <summary>테이블의 테이블스페이스(<c>TABLESPACE_NAME</c>). 파티션 테이블·임시 테이블처럼 사전에 없거나 모르면 null(TE-29).</summary>
    public string? Tablespace { get; init; }

    /// <summary>테이블 종류(TE-29). 모르면(예전 캐시·뷰) <see cref="TableKind.Heap"/>.</summary>
    public TableKind Kind { get; init; }

    /// <summary>파티션 테이블인가(<c>PARTITIONED = 'YES'</c>). 종류(<see cref="Kind"/>)와 따로 둔다 — IOT 도 파티션될 수 있다(TE-29).</summary>
    public bool IsPartitioned { get; init; }

    /// <summary>파티션 방식·키·파티션 목록(설계 18.4, T14). 파티션 테이블이 아니거나 읽지 못했으면 null.</summary>
    public PartitioningInfo? Partitioning { get; init; }

    /// <summary>저장 속성(설계 18.2). 읽지 않았으면(예전 캐시·뷰·공급자가 아직 안 읽음) null.</summary>
    public TableStorage? Storage { get; init; }

    /// <summary>LOB 열의 저장 절(<c>ALL_LOBS</c>, 설계 18.2). LOB 열이 없거나 읽지 않았으면 빔.</summary>
    public IReadOnlyList<LobInfo> Lobs { get; init; } = [];
}

/// <summary>
/// 테이블 종류(TE-29, 테이블 편집기 설계 3장). 일반 표가 아닌 것은 편집기가 주석·기본값만 고치게 한다.
/// JSON(메타데이터 캐시)에는 이름 문자열로 쓴다. 값을 더할 때는 끝에 덧붙인다.
/// </summary>
public enum TableKind
{
    /// <summary>일반(힙) 테이블. 모르면 이 값.</summary>
    Heap,

    /// <summary>전역 임시 테이블(GTT, <c>TEMPORARY = 'Y'</c>).</summary>
    Temporary,

    /// <summary>외부 테이블(<c>ALL_EXTERNAL_TABLES</c>).</summary>
    External,

    /// <summary>인덱스 구성 테이블(<c>IOT_TYPE = 'IOT'</c>).</summary>
    Iot,

    /// <summary>클러스터 테이블(<c>CLUSTER_NAME</c> 이 있음).</summary>
    Cluster,

    /// <summary>객체 테이블(<c>ALL_OBJECT_TABLES</c>, <c>CREATE TABLE t OF 타입</c>). 외부·클러스터처럼 편집기는 주석·기본값만 고친다. Tibero 는 판정하지 못한다(뷰 없음).</summary>
    ObjectTable,
}

/// <summary>문자 열 길이 기준(<c>CHAR_USED</c>: B = 바이트, C = 글자). TE-29. 문장 표기는 <c>n BYTE</c>·<c>n CHAR</c>.</summary>
public enum CharSemantics
{
    /// <summary>바이트 기준(<c>BYTE</c>).</summary>
    Bytes,

    /// <summary>글자 기준(<c>CHAR</c>).</summary>
    Characters,
}

/// <summary>외래키 삭제 규칙(<c>DELETE_RULE</c>). TE-29.</summary>
public enum DeleteRule
{
    /// <summary><c>NO ACTION</c>(규칙 없음). 기본값.</summary>
    NoAction,

    Cascade,

    SetNull,
}

/// <summary>신원 열 생성 방식(<c>ALL_TAB_IDENTITY_COLS.GENERATION_TYPE</c>, ON NULL 은 <c>DEFAULT_ON_NULL</c>). 설계 18.5.</summary>
public enum IdentityGeneration
{
    Always,
    ByDefault,
    ByDefaultOnNull,
}

/// <summary>신원 열 속성(설계 18.5). 시작 값·증가는 모르면 null.</summary>
public sealed record IdentityInfo(IdentityGeneration Generation)
{
    public long? StartWith { get; init; }

    public long? IncrementBy { get; init; }
}

/// <summary>열 1개. <see cref="DataType"/> 은 서버 타입 이름(<c>VARCHAR2</c>, <c>VECTOR</c> …).</summary>
public sealed record ColumnInfo(string Name, int Position, string DataType)
{
    public int? Length { get; init; }

    /// <summary>
    /// 문자 열(VARCHAR2·CHAR)의 바이트 길이(사전 <c>DATA_LENGTH</c>). <see cref="Length"/>(글자 수, <c>CHAR_LENGTH</c>)와 같으면 바이트 단위로 선언했거나
    /// 바이트 한도에 걸린 열이라 「n BYTE」 와 담을 수 있는 값이 같다. 다르면 글자 단위 열이다. 모르면 null(예전 캐시, 문자 열이 아님).
    /// </summary>
    public int? ByteLength { get; init; }

    public int? Precision { get; init; }

    public int? Scale { get; init; }

    public bool IsNullable { get; init; } = true;

    public string? DefaultValue { get; init; }

    public string? Comment { get; init; }

    public bool IsVirtual { get; init; }

    public bool IsIdentity { get; init; }

    public bool IsInvisible { get; init; }

    /// <summary>23ai 이상 Data Use Case Domain 이름.</summary>
    public string? Domain { get; init; }

    /// <summary>문자 열의 길이 기준(<c>CHAR_USED</c>). 문자 열이 아니거나 모르면 null(TE-29).</summary>
    public CharSemantics? CharSemantics { get; init; }

    /// <summary>신원 열 속성(설계 18.5). <see cref="IsIdentity"/> 인데 속성을 읽지 못했으면 null 일 수 있다.</summary>
    public IdentityInfo? Identity { get; init; }
}

public enum ConstraintKind
{
    PrimaryKey,
    Unique,
    ForeignKey,
    Check,
}

public sealed record ConstraintInfo(string Name, ConstraintKind Kind, IReadOnlyList<string> Columns)
{
    public DbObjectRef? ReferencedTable { get; init; }

    /// <summary>
    /// 외래키가 참조하는 부모 테이블의 기본키·유일 키 이름(r_constraint_name). 외래키가 아니거나 모르면 null.
    /// 부모 키 열은 <see cref="Columns"/> 와 위치(position) 순서로 짝을 이룬다.
    /// </summary>
    public string? ReferencedConstraint { get; init; }

    public string? Condition { get; init; }

    public bool IsEnabled { get; init; } = true;

    /// <summary>기존 행을 검사한 제약인가(<c>VALIDATED</c>). false = <c>NOVALIDATE</c>(<c>NOT VALIDATED</c>). 모르면(예전 캐시) true.</summary>
    public bool IsValidated { get; init; } = true;

    /// <summary>외래키 삭제 규칙(TE-29). 외래키가 아니거나 모르면 <see cref="DeleteRule.NoAction"/>.</summary>
    public DeleteRule DeleteRule { get; init; }

    /// <summary>외래키가 참조하는 부모 키 열(위치 순서로 <see cref="Columns"/> 와 짝). 외래키가 아니거나 모르면 빈 목록(TE-29).</summary>
    public IReadOnlyList<string> ReferencedColumns { get; init; } = [];
}

public sealed record IndexInfo(string Name, bool IsUnique, IReadOnlyList<string> Columns)
{
    public string? IndexType { get; init; }

    /// <summary>열별 내림차순 여부(<see cref="Columns"/> 와 같은 순서). 빈 목록 = 모두 오름차순(예전 캐시 포함). TE-29.</summary>
    public IReadOnlyList<bool> Descending { get; init; } = [];

    /// <summary>인덱스 테이블스페이스. 모르면 null(TE-29).</summary>
    public string? Tablespace { get; init; }

    /// <summary>이 인덱스를 만든 PK·UK 제약 이름(<c>ALL_CONSTRAINTS.INDEX_NAME</c> 으로 맞춤). 제약 인덱스가 아니면 null(TE-29).</summary>
    public string? ConstraintName { get; init; }

    /// <summary>
    /// 함수 기반 인덱스의 열별 식(<c>ALL_IND_EXPRESSIONS.COLUMN_EXPRESSION</c>, <see cref="Columns"/> 와 같은 순서, 일반 열 자리는 null).
    /// 빈 목록 = 식 없음(설계 18.6).
    /// </summary>
    public IReadOnlyList<string?> Expressions { get; init; } = [];

    /// <summary>파티션 인덱스인가(<c>PARTITIONED = 'YES'</c>). 모르면(예전 캐시) false.</summary>
    public bool IsPartitioned { get; init; }

    /// <summary>쓸 수 없는 인덱스인가(<c>STATUS = 'UNUSABLE'</c>). 파티션 인덱스는 파티션별 상태라 여기서는 false(모름). 모르면 false.</summary>
    public bool IsUnusable { get; init; }
}

/// <summary>DBMS_METADATA 변환 옵션(SCH DDL 보기).</summary>
public sealed record DdlOptions
{
    public bool IncludeStorage { get; init; }

    public bool IncludeSegmentAttributes { get; init; }

    public bool IncludeTablespace { get; init; }

    public bool SqlTerminator { get; init; } = true;

    public bool IncludeDependentObjects { get; init; }
}

public enum ArgumentDirection
{
    In,
    Out,
    InOut,
}

public sealed record ArgumentInfo(string Name, int Position, string DataType, ArgumentDirection Direction)
{
    public bool HasDefault { get; init; }

    /// <summary>사용자 정의 형식이면 <c>OWNER.TYPE</c>.</summary>
    public string? TypeName { get; init; }
}

/// <summary>프로시저·함수 1개(패키지 멤버면 <see cref="Overload"/> 로 구분).</summary>
public sealed record ProcedureInfo(string Name, bool IsFunction, IReadOnlyList<ArgumentInfo> Arguments)
{
    public int? Overload { get; init; }

    public string? ReturnType { get; init; }
}

/// <summary>표 형태 상세 한 묶음(예: 「권한」, 「파티션」).</summary>
public sealed record DetailSection(string Title, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows);

public sealed record ObjectDetail(DbObjectRef Target, IReadOnlyList<DetailSection> Sections)
{
    /// <summary>이 객체를 만든 소스 객체(예: JAVA CLASS → 같은 스키마의 JAVA SOURCE). 없으면 null. 상세 화면이 「소스 열기」 단추로 보인다(TSK-14-22).</summary>
    public DbObjectRef? SourceObject { get; init; }
}

/// <summary>서버 컴파일 오류(all_errors). 줄·열은 1부터.</summary>
public sealed record CompileError(int Line, int Column, string Message, bool IsWarning)
{
    public int MessageNumber { get; init; }

    /// <summary>오류가 난 단위의 유형(<c>PACKAGE</c>·<c>PACKAGE BODY</c> 등). 명세와 본문을 한 탭에 보일 때 어느 쪽 오류인지 가른다. 모르면 null.</summary>
    public string? ObjectType { get; init; }
}

/// <summary>
/// 파티션 테이블의 방식(설계 18.4). <see cref="Method"/>·<see cref="SubpartitionMethod"/> 는 사전 표기(<c>RANGE</c>·<c>LIST</c>·<c>HASH</c>, 하위 없음 = null).
/// <see cref="Interval"/> 은 INTERVAL 식(사전 표기 그대로, 없으면 null). 하위 파티션은 보기만 한다(TE-42).
/// </summary>
public sealed record PartitioningInfo(string Method, IReadOnlyList<string> KeyColumns, IReadOnlyList<PartitionInfo> Partitions)
{
    public string? Interval { get; init; }

    public string? SubpartitionMethod { get; init; }

    public IReadOnlyList<string> SubpartitionKeyColumns { get; init; } = [];

    /// <summary>
    /// 파티션 인덱스 이름(LOCAL·GLOBAL 파티션). 나머지 인덱스 = 비파티션 전역 인덱스 — 나누기·합치기 뒤 통째로 다시 만들 대상(Tibero, 파티션 인덱스는 통째 REBUILD 가 안 됨).
    /// </summary>
    public IReadOnlyList<string> PartitionedIndexes { get; init; } = [];
}

/// <summary>
/// 파티션 하나. <see cref="Bound"/> = 경계 글(RANGE 의 LESS THAN 값 목록, LIST 의 값 목록, HASH 는 null — 사전 HIGH_VALUE/BOUND 그대로).
/// <see cref="Position"/> 은 1부터. 행 수는 통계(없으면 null).
/// </summary>
public sealed record PartitionInfo(string Name, int Position, string? Bound)
{
    public string? Tablespace { get; init; }

    public long? NumRows { get; init; }
}
