using System.Globalization;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;

namespace Oranda.App.Features.DbTools;

/// <summary>검색 결과 한 줄(화면용).</summary>
public sealed class ObjectSearchItem
{
    public ObjectSearchItem(ObjectSearchRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        Row = row;
    }

    public ObjectSearchRow Row { get; }

    public DbObjectRef Ref => Row.Ref;

    public string Title => $"{Ref.Owner}.{Ref.Name}";

    public string ObjectType => Ref.ObjectType;

    public string Status => Row.Status;

    public bool IsInvalid => !string.Equals(Row.Status, "VALID", StringComparison.Ordinal);

    public string Created => Row.Created?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

    public string Modified => Row.LastDdlTime?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;

    public string Size => DbToolsSupport.FormatSize(Row.SizeBytes);

    /// <summary>크기 칸 툴팁: 정확한 바이트 수(「12,897,485 B」). 크기가 없으면 null(툴팁 없음).</summary>
    public string? SizeExact => Row.SizeBytes is null ? null : ByteSizeText.Exact(Row.SizeBytes);
}

/// <summary>소스 검색 결과 한 줄(화면용). 두 번 누르면 PL/SQL 편집기에서 그 줄을 연다.</summary>
public sealed class SourceSearchItem
{
    public SourceSearchItem(SourceSearchHit hit) => Hit = hit ?? throw new ArgumentNullException(nameof(hit));

    public SourceSearchHit Hit { get; }

    public DbObjectRef Ref => Hit.Ref;

    public string Title => $"{Ref.Owner}.{Ref.Name}";

    public string ObjectType => Ref.ObjectType;

    public int Line => Hit.Line;

    public string LineText => Hit.Line.ToString(CultureInfo.InvariantCulture);

    /// <summary>앞뒤 공백을 뗀 줄 글자.</summary>
    public string Text => Hit.Text.Trim();
}

/// <summary>열 이름 검색 결과 한 줄(화면용). 두 번 누르면 그 테이블·뷰의 객체 상세를 연다.</summary>
public sealed class ColumnSearchItem
{
    public ColumnSearchItem(ColumnSearchHit hit) => Hit = hit ?? throw new ArgumentNullException(nameof(hit));

    public ColumnSearchHit Hit { get; }

    public DbObjectRef Table => Hit.Table;

    public string Title => $"{Table.Owner}.{Table.Name}";

    public string ObjectType => Table.ObjectType;

    public string Column => Hit.ColumnName;

    public string DataType => Hit.DataType;

    public string Nullable => Hit.IsNullable ? "Y" : "N";
}

/// <summary>INVALID 일괄 컴파일 결과 한 줄.</summary>
public enum CompileOutcome
{
    /// <summary>컴파일 뒤 VALID.</summary>
    Compiled,

    /// <summary>컴파일했지만 여전히 INVALID(컴파일 오류 있음).</summary>
    StillInvalid,

    /// <summary>실행 엔진이 실패·거부·취소.</summary>
    Failed,

    /// <summary>컴파일할 수 없는 유형.</summary>
    Skipped,
}

public sealed record CompileResultItem(DbObjectRef Ref, CompileOutcome Outcome, string? Message)
{
    public string Title => $"{Ref.ObjectType} {Ref.Owner}.{Ref.Name}";

    public string OutcomeText => Outcome switch
    {
        CompileOutcome.Compiled => "컴파일됨",
        CompileOutcome.StillInvalid => "여전히 INVALID",
        CompileOutcome.Skipped => "건너뜀",
        _ => "실패",
    };

    public string Line => Message is null ? $"{OutcomeText}  {Title}" : $"{OutcomeText}  {Title} — {Message}";
}

/// <summary>휴지통 항목 한 줄(화면용).</summary>
public sealed class RecycleBinRow
{
    public RecycleBinRow(RecycleBinItem item) => Item = item ?? throw new ArgumentNullException(nameof(item));

    public RecycleBinItem Item { get; }

    public string Title => $"{Item.OriginalName}  ({Item.ObjectType})";

    public string Dropped => Item.DropTime?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) ?? string.Empty;

    public string Flags => (Item.CanUndrop ? "되살리기 " : string.Empty) + (Item.CanPurge ? "비우기" : string.Empty);
}
