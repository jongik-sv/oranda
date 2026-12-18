using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Text;

namespace Oranda.App.Features.SchemaBrowser;

public enum SchemaNodeKind
{
    Favorites,
    Schema,
    Category,
    Item,
    Folder,
    Column,
    Index,
    Constraint,
    More,
    Placeholder,
    Message,
}

/// <summary>표·뷰 노드 아래 폴더 종류(TSK-13-08). 선언 순서가 화면 순서다.</summary>
public enum SchemaFolderKind
{
    Columns,
    Indexes,
    Constraints,
    Triggers,
    SnapshotLog,
    RecycleBin,
}

/// <summary>편집기에 넣을 내용 3종(SCH-07).</summary>
public enum SchemaInsertMode
{
    Name,
    Select,
    Columns,
}

/// <summary>패키지·타입 노드의 한 쪽(명세·본문) 상태 표(PKG1). <see cref="None"/> = 표를 보이지 않는다(쌍이 없는 유형·모름).</summary>
public enum SchemaPartState
{
    None,
    Valid,
    Invalid,
    Missing,
}

/// <summary>
/// 패키지·타입 한 줄이 묶은 명세·본문(PKG1). <see cref="Ref"/> 는 노드의 대표(명세가 있으면 명세, 본문만 있으면 본문 — 이름은 같다).
/// 쌍이 없는 유형은 쓰지 않는다.
/// </summary>
public sealed record SchemaPair(DbObjectRef Ref, DbObjectRef? Spec, DbObjectRef? Body);

/// <summary>트리 노드. 펼치면 소유 ViewModel 이 자식을 지연 로딩한다.</summary>
public sealed partial class SchemaNode : ObservableObject
{
    private readonly SchemaBrowserViewModel? _owner;
    private bool _isExpanded;

    internal SchemaNode(SchemaBrowserViewModel? owner, SchemaNodeKind kind, string title)
    {
        _owner = owner;
        Kind = kind;
        Title = title;
    }

    public SchemaNodeKind Kind { get; }

    [ObservableProperty]
    private string _title;

    public DbObjectRef? Ref { get; internal init; }

    public string? Owner { get; internal init; }

    /// <summary>폴더 노드의 종류. 다른 노드는 null.</summary>
    public SchemaFolderKind? FolderKind { get; internal init; }

    /// <summary>표·뷰 노드: 폴더들이 같이 쓰는 <c>GetTableAsync</c> 결과(Columns·Indexes·Constraints 가 한 번만 읽는다).</summary>
    internal Task<TableInfo>? TableLoad { get; set; }

    public string? Status { get; internal set; }

    /// <summary>인덱스·제약 노드: 누르면 여는 표(<see cref="Ref"/> 는 비워 즐겨찾기·속성 창이 따라가지 않게 한다).</summary>
    internal DbObjectRef? OpenRef { get; init; }

    /// <summary>누르면 열 대상. 객체 노드는 자기 자신, 인덱스·제약은 소속 표, 그 밖은 null.</summary>
    internal DbObjectRef? OpenTarget => Kind == SchemaNodeKind.Item ? Ref : Kind is SchemaNodeKind.Index or SchemaNodeKind.Constraint ? OpenRef : null;

    /// <summary>열 노드의 자료형 요약 등 부가 설명.</summary>
    public string? Detail { get; internal init; }

    /// <summary>
    /// 객체 노드: 세부 종류·상태 표식(보조 질의 <c>meta.marks_*</c>, <see cref="IMetadataProvider.ListObjectMarksAsync"/>). 목록을 보인 뒤 늦게 붙는다(바뀌면 아이콘을 다시 그린다).
    /// null = 표식 없음·아직 안 읽음.
    /// </summary>
    [ObservableProperty]
    private ObjectMark? _mark;

    partial void OnMarkChanged(ObjectMark? value) => LookChanged();

    /// <summary>열 노드: 그 열(뱃지: 기본키·NOT NULL·IDENTITY·가상·LOB·숨김). 다른 노드는 null.</summary>
    internal ColumnInfo? Column { get; init; }

    /// <summary>열 노드: 기본키 열인가(테이블의 PK 제약 열).</summary>
    internal bool IsKeyColumn { get; init; }

    /// <summary>인덱스 노드: 그 인덱스(뱃지: 유니크·비트맵·함수 기반·역방향·파티션·UNUSABLE). 다른 노드는 null.</summary>
    internal IndexInfo? IndexDef { get; init; }

    /// <summary>제약 노드: 그 제약(뱃지: PK·UK·FK·CHECK·NOT NULL·NOVALIDATE, 꺼짐은 흐림). 다른 노드는 null.</summary>
    internal ConstraintInfo? ConstraintDef { get; init; }

    /// <summary>표의 「Recycle Bin」 폴더 항목: 그 휴지통 항목(휴지통 비우기·되살리기의 대상, <c>recyclebinNodeSelected</c>). 다른 노드는 null.</summary>
    internal RecycleBinItem? RecycleItem { get; init; }

    private SchemaLook? _look;

    /// <summary>줄 모양(기본 아이콘 + 이름 오른쪽 글자 표식 + 흐림, <see cref="SchemaLooks"/>). 줄 앞 아이콘과 표식 줄이 이것을 그린다.</summary>
    public SchemaLook Look => _look ??= Kind switch
    {
        SchemaNodeKind.Item when Ref is { } r => SchemaLooks.ForObject(IconKey ?? "objOther", r, Mark, IsInvalid),
        SchemaNodeKind.Column when Column is { } c => SchemaLooks.ForColumn(c, IsKeyColumn),
        SchemaNodeKind.Index when IndexDef is { } i => SchemaLooks.ForIndex(i),
        SchemaNodeKind.Constraint when ConstraintDef is { } k => SchemaLooks.ForConstraint(k),
        _ => SchemaLook.Plain(IconKey),
    };

    /// <summary>꺼진 것(트리거·제약·작업 DISABLED, 숨은 열): 아이콘·이름을 흐린 회색으로.</summary>
    public bool IsDimmed => Look.Dimmed;

    /// <summary>뱃지·상태 툴팁(종류 이름 줄들). 없으면 null.</summary>
    public string? LookTip => Look.Tip;

    /// <summary>화면 언어가 바뀌었다: 툴팁을 다시 만든다.</summary>
    internal void RefreshLook()
    {
        if (_look is not null)
        {
            LookChanged();
        }
    }

    private void LookChanged()
    {
        _look = null;
        OnPropertyChanged(nameof(Look));
        OnPropertyChanged(nameof(IsDimmed));
        OnPropertyChanged(nameof(LookTip));
    }

    /// <summary>표·뷰 노드: 테이블 명(주석) 한 줄. 이름 옆에 흐리게 보이며 「테이블 명」 체크를 끄면 숨는다. 없으면 null.</summary>
    public string? Comment { get; internal init; }

    /// <summary>범주 노드: 아직 화면에 올리지 않은 전체 항목.</summary>
    internal IReadOnlyList<DbObjectRef> Items { get; set; } = [];

    /// <summary>패키지·타입 범주 노드: 항목(대표 참조)마다 묶은 명세·본문. 쌍이 없는 범주면 null.</summary>
    internal IReadOnlyDictionary<DbObjectRef, SchemaPair>? Pairs { get; set; }

    /// <summary>패키지·타입 노드: 묶은 명세·본문(즐겨찾기·INVALID 가 두 쪽 열쇠를 함께 본다). 다른 노드는 null.</summary>
    internal SchemaPair? Pair { get; init; }

    /// <summary>패키지·타입 노드의 명세 상태(「명세 정상」·「명세 오류」). 다른 노드는 <see cref="SchemaPartState.None"/>.</summary>
    public SchemaPartState SpecState { get; internal init; }

    /// <summary>패키지·타입 노드의 본문 상태(「본문 정상」·「본문 오류」·「본문 없음」). 다른 노드는 <see cref="SchemaPartState.None"/>.</summary>
    public SchemaPartState BodyState { get; internal init; }

    public string? SpecBadge => SpecState switch
    {
        SchemaPartState.Valid => Oranda.App.Features.Localization.UiText.Get("Shell.schemaBrowser.specValid", "명세 정상"),
        SchemaPartState.Invalid => Oranda.App.Features.Localization.UiText.Get("Shell.schemaBrowser.specInvalid", "명세 오류"),
        SchemaPartState.Missing => Oranda.App.Features.Localization.UiText.Get("Shell.schemaBrowser.specMissing", "명세 없음"),
        _ => null,
    };

    public string? BodyBadge => BodyState switch
    {
        SchemaPartState.Valid => Oranda.App.Features.Localization.UiText.Get("Shell.schemaBrowser.bodyValid", "본문 정상"),
        SchemaPartState.Invalid => Oranda.App.Features.Localization.UiText.Get("Shell.schemaBrowser.bodyInvalid", "본문 오류"),
        SchemaPartState.Missing => Oranda.App.Features.Localization.UiText.Get("Shell.schemaBrowser.bodyMissing", "본문 없음"),
        _ => null,
    };

    public bool HasSpecBadge => SpecState != SchemaPartState.None;

    public bool HasBodyBadge => BodyState != SchemaPartState.None;

    public bool SpecBadgeInvalid => SpecState == SchemaPartState.Invalid;

    public bool BodyBadgeInvalid => BodyState == SchemaPartState.Invalid;

    /// <summary>이 노드의 즐겨찾기 열쇠들(패키지·타입은 명세·본문 둘 다 — 예전에 본문을 즐겨찾기한 것도 이 노드로 보인다).</summary>
    internal IEnumerable<string> FavoriteKeys => Ref is not { } r ? []
        : Pair is { } p ? new[] { p.Spec, p.Body }.OfType<DbObjectRef>().Select(SchemaSql.FavoriteKey).Append(SchemaSql.FavoriteKey(r)).Distinct(StringComparer.Ordinal)
        : [SchemaSql.FavoriteKey(r)];

    internal int Shown { get; set; }

    internal SchemaNode? Parent { get; init; }

    internal bool Loaded { get; set; }

    internal bool Loading { get; set; }

    /// <summary>지금 읽는 중인 읽기의 세대. 필터를 다시 걸어 세대가 바뀌면 그 읽기는 버려지고 새 읽기가 시작된다.</summary>
    internal int LoadGeneration { get; set; }

    [ObservableProperty]
    private bool _isFavorite;

    public ObservableCollection<SchemaNode> Children { get; } = [];

    public bool IsInvalid => Status is not null && !string.Equals(Status, "VALID", StringComparison.Ordinal);

    /// <summary>범주 노드가 묶은 객체 유형(<c>TABLE</c> 등). 다른 노드는 null.</summary>
    public string? CategoryType { get; internal init; }

    /// <summary>트리 앞 아이콘 키(<see cref="Oranda.App.Shell.Icons.ShellIcons"/>). Orange 처럼 객체 유형마다 다르게 보인다.</summary>
    public string? IconKey => Kind switch
    {
        SchemaNodeKind.Favorites => "star",
        SchemaNodeKind.Schema => "schemaUser",
        SchemaNodeKind.Category => IconForType(CategoryType),
        SchemaNodeKind.Item => IconForType(Ref?.ObjectType),
        SchemaNodeKind.Column => "column",
        SchemaNodeKind.Index => "objIndex",
        SchemaNodeKind.Constraint => "key",
        SchemaNodeKind.Folder => FolderKind switch
        {
            SchemaFolderKind.Columns => "column",
            SchemaFolderKind.Indexes => "objIndex",
            SchemaFolderKind.Constraints => "key",
            SchemaFolderKind.Triggers => "objTrigger",
            SchemaFolderKind.SnapshotLog => "objMview",
            SchemaFolderKind.RecycleBin => "recycle",
            _ => null,
        },
        _ => null,
    };

    internal static string IconForType(string? type) => type switch
    {
        "TABLE" => "table",
        "VIEW" => "objView",
        "MATERIALIZED VIEW" => "objMview",
        "INDEX" => "objIndex",
        "PACKAGE" or "PACKAGE BODY" => "objPackage",
        "PROCEDURE" => "objProcedure",
        "FUNCTION" => "objFunction",
        "TYPE" or "TYPE BODY" => "objType",
        "SEQUENCE" => "objSequence",
        "TRIGGER" => "objTrigger",
        "SYNONYM" => "objSynonym",
        "DATABASE LINK" => "objDbLink",
        "JOB" or "SCHEDULER JOB" => "objJob",
        "JAVA CLASS" or "JAVA SOURCE" or "JAVA RESOURCE" => "objJava",
        _ => "objOther",
    };

    public bool HasChildrenToLoad => Kind is SchemaNodeKind.Favorites or SchemaNodeKind.Schema or SchemaNodeKind.Category or SchemaNodeKind.Folder
        || (Kind == SchemaNodeKind.Item && Ref is { } r && IsTableLike(r.ObjectType));

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value) && value && _owner is not null)
            {
                _ = _owner.ExpandAsync(this);
            }
        }
    }

    /// <summary>펼침 표시만 바꾼다(자식은 이미 읽은 상태일 때, 다시 읽지 않게).</summary>
    internal bool IsExpandedSilently
    {
        set
        {
            _isExpanded = value;
            OnPropertyChanged(nameof(IsExpanded));
        }
    }

    internal static bool IsTableLike(string type) => type is "TABLE" or "VIEW" or "MATERIALIZED VIEW";

    internal void ResetChildren()
    {
        Children.Clear();
        Loaded = false;
        Items = [];
        Pairs = null;
        Shown = 0;
        TableLoad = null;
        if (HasChildrenToLoad)
        {
            Children.Add(new SchemaNode(null, SchemaNodeKind.Placeholder, "…"));
        }
    }
}

/// <summary>이름 필터가 찾을 곳(패널의 「찾을 곳」 확인란). 하나라도 맞으면 보인다.</summary>
[Flags]
public enum SchemaSearchScope
{
    None = 0,

    /// <summary>객체 이름(모든 유형).</summary>
    Name = 1,

    /// <summary>테이블·뷰 주석(테이블 명).</summary>
    TableComment = 2,

    /// <summary>테이블·뷰의 컬럼 이름.</summary>
    ColumnName = 4,

    /// <summary>테이블·뷰의 컬럼 주석.</summary>
    ColumnComment = 8,
}

/// <summary>찾을 곳 ↔ 설정 글(<c>name|tableComment|columnName|columnComment</c>).</summary>
public static class SchemaSearchScopes
{
    /// <summary>설정이 없을 때: 이름과 테이블 명.</summary>
    public const SchemaSearchScope Default = SchemaSearchScope.Name | SchemaSearchScope.TableComment;

    private static readonly (SchemaSearchScope Flag, string Key)[] Keys =
    [
        (SchemaSearchScope.Name, "name"),
        (SchemaSearchScope.TableComment, "tableComment"),
        (SchemaSearchScope.ColumnName, "columnName"),
        (SchemaSearchScope.ColumnComment, "columnComment"),
    ];

    /// <summary>설정 글을 읽는다. null 이면 <see cref="Default"/>, 아무것도 남지 않으면 이름만(필터를 쳐도 트리가 비지 않게). 모르는 낱말은 건너뛴다.</summary>
    public static SchemaSearchScope Parse(string? text)
    {
        if (text is null)
        {
            return Default;
        }

        var scope = SchemaSearchScope.None;
        foreach (var part in text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var (flag, key) in Keys)
            {
                if (string.Equals(part, key, StringComparison.Ordinal))
                {
                    scope |= flag;
                }
            }
        }

        return scope == SchemaSearchScope.None ? SchemaSearchScope.Name : scope;
    }

    public static string Format(SchemaSearchScope scope)
        => string.Join('|', Keys.Where(k => scope.HasFlag(k.Flag)).Select(k => k.Key));

    /// <summary>이름 밖(주석·컬럼)도 찾는가.</summary>
    public static bool BeyondNames(SchemaSearchScope scope) => (scope & ~SchemaSearchScope.Name) != SchemaSearchScope.None;

    /// <summary>컬럼(이름·주석)을 찾는가.</summary>
    public static bool Columns(SchemaSearchScope scope) => (scope & (SchemaSearchScope.ColumnName | SchemaSearchScope.ColumnComment)) != SchemaSearchScope.None;
}

/// <summary>필터 바 값. 이름 패턴 · 유형 · INVALID 만 · 즐겨찾기만 · 찾을 곳.</summary>
public sealed record SchemaFilter(string? Text = null, IReadOnlyList<string>? ObjectTypes = null, bool InvalidOnly = false, bool FavoritesOnly = false,
    SchemaSearchScope Scope = SchemaSearchScope.Name)
{
    /// <summary>필터 글이 있고 이름 밖(주석·컬럼)도 찾는다: 서버 이름 조건 없이 목록을 받아 앱에서 거른다.</summary>
    public bool SearchesBeyondNames => ToLikePattern(Text) is not null && SchemaSearchScopes.BeyondNames(Scope);

    /// <summary>거를 유형(빈 목록 = 모든 유형).</summary>
    public IReadOnlyList<string> Types => ObjectTypes ?? [];

    public bool IsEmpty => string.IsNullOrWhiteSpace(Text) && Types.Count == 0 && !InvalidOnly && !FavoritesOnly;

    /// <summary>
    /// 사용자 입력을 SQL LIKE(이스케이프 <c>\</c>)로 바꾼다. <c>*</c>·<c>%</c> 는 와일드카드, 그 밖의 <c>_</c> 는 글자 그대로.
    /// 와일드카드가 없으면 「포함」 검색. 따옴표로 감싸면 대소문자를 그대로, 아니면 대문자로(Oracle 기본 이름).
    /// </summary>
    public static string? ToLikePattern(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        text = text.Trim();
        var keepCase = text.Length >= 2 && text[0] == '"' && text[^1] == '"';
        if (keepCase)
        {
            text = text[1..^1];
        }
        else
        {
            text = text.ToUpperInvariant();
        }

        var hasWildcard = text.Contains('*', StringComparison.Ordinal) || text.Contains('%', StringComparison.Ordinal);
        var sb = new StringBuilder();
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '*':
                case '%':
                    sb.Append('%');
                    break;
                case '_':
                case '\\':
                    sb.Append('\\').Append(ch);
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }

        return hasWildcard ? sb.ToString() : $"%{sb}%";
    }
}

/// <summary>접속별 즐겨찾기. 키는 <see cref="SchemaSql.FavoriteKey"/>. 영구 저장 구현은 저장소 계약이 생기면 붙인다.</summary>
public interface ISchemaFavoriteStore
{
    Task<IReadOnlySet<string>> LoadAsync(Guid profileId, CancellationToken ct);

    Task SetAsync(Guid profileId, string key, bool isFavorite, CancellationToken ct);
}

public sealed class InMemorySchemaFavoriteStore : ISchemaFavoriteStore
{
    private readonly Dictionary<Guid, HashSet<string>> _data = [];
    private readonly object _gate = new();

    public Task<IReadOnlySet<string>> LoadAsync(Guid profileId, CancellationToken ct)
    {
        lock (_gate)
        {
            IReadOnlySet<string> copy = _data.TryGetValue(profileId, out var s)
                ? new HashSet<string>(s, StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);
            return Task.FromResult(copy);
        }
    }

    public Task SetAsync(Guid profileId, string key, bool isFavorite, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_data.TryGetValue(profileId, out var s))
            {
                _data[profileId] = s = new HashSet<string>(StringComparer.Ordinal);
            }

            _ = isFavorite ? s.Add(key) : s.Remove(key);
        }

        return Task.CompletedTask;
    }
}

/// <summary>편집기에 넣을 SQL 조각 만들기(순수 함수).</summary>
public static partial class SchemaSql
{
    /// <summary>드래그 데이터 형식 이름(편집기가 DbObjectRef 를 알아볼 때 쓴다). 본문은 <see cref="FavoriteKey"/> 형식.</summary>
    public const string DragFormat = "application/x-oranda-schema-object";

    public static string FavoriteKey(DbObjectRef r) => $"{r.Owner}.{r.Name}|{r.ObjectType}";

    public static string Quote(string identifier) => SqlIdentifier.Quote(identifier);

    public static string QualifiedName(DbObjectRef r) => $"{Quote(r.Owner)}.{Quote(r.Name)}";

    public static string ColumnList(IEnumerable<ColumnInfo> columns, string separator = ", ") =>
        string.Join(separator, columns.Where(c => !c.IsInvisible).OrderBy(c => c.Position).Select(c => Quote(c.Name)));

    public static string Select(DbObjectRef r, IReadOnlyList<ColumnInfo>? columns)
    {
        if (r.ObjectType == "SEQUENCE")
        {
            return $"SELECT {QualifiedName(r)}.NEXTVAL FROM DUAL";
        }

        if (!SchemaNode.IsTableLike(r.ObjectType) || columns is null || columns.Count == 0)
        {
            return QualifiedName(r);
        }

        var list = ColumnList(columns, ",\n       ");
        return $"SELECT {list}\nFROM   {QualifiedName(r)}";
    }
}
