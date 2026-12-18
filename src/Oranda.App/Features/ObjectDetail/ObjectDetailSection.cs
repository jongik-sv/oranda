using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Localization;
using Oranda.Core.Metadata;

namespace Oranda.App.Features.ObjectDetail;

/// <summary>구역 줄을 고르면 열을 따로 읽는 키 종류(TSK-13-34).</summary>
public enum DetailKeyKind
{
    None,
    Index,
    Constraint,
}

/// <summary>상세 탭 하나(열·제약·인덱스 …). 화면은 격자 표(<see cref="Oranda.App.Shell.Controls.DetailTable"/>), <see cref="Text"/> 는 글자 맞춤 텍스트(복사·DB 정보용).</summary>
public sealed class ObjectDetailSection : ObservableObject
{
    private IReadOnlyList<IReadOnlyList<object?>> _rows;
    private IReadOnlyList<string> _columns;
    private int _editCount;
    private string _notice = string.Empty;

    public ObjectDetailSection(DetailSection source)
    {
        ArgumentNullException.ThrowIfNull(source);
        Title = source.Title;
        _columns = source.Columns;
        _rows = source.Rows;
        IsLoaded = true;
        KeyKind = source.Title switch
        {
            "인덱스" => DetailKeyKind.Index,
            "제약" => DetailKeyKind.Constraint,
            _ => DetailKeyKind.None,
        };
    }

    public string Title { get; }

    /// <summary>테이블 편집 중 이 페이지의 바뀐 건수(설계 7.1). 0 이면 이름만 보인다.</summary>
    public int EditCount
    {
        get => _editCount;
        set
        {
            if (SetProperty(ref _editCount, value))
            {
                OnPropertyChanged(nameof(DisplayTitle));
            }
        }
    }

    /// <summary>구역 목록에 보일 이름(편집 중 바뀐 건수가 있으면 「열 (2)」).</summary>
    public string DisplayTitle => EditCount > 0 ? $"{Title} ({EditCount})" : Title;

    /// <summary>인덱스·제약 구역이면 그 종류(줄의 첫 칸 = 키 이름).</summary>
    public DetailKeyKind KeyKind { get; }

    /// <summary>표에 자체 「#」 칸(열 위치 등)이 첫 칸으로 있다 — 표의 행 머리에 번호를 겹쳐 쓰지 않는다.</summary>
    public bool HasNumberColumn => Columns.Count > 0 && Columns[0] == "#";

    /// <summary>「데이터」 탭(표 대신 데이터 그리드를 보인다, <see cref="ObjectDataViewModel"/>).</summary>
    public bool IsData { get; private init; }

    /// <summary>고를 수 있는 페이지. 거짓 = 흐림(새 테이블 탭의 데이터·통계·크기, 설계 7.5).</summary>
    public bool IsAvailable { get; init; } = true;

    public IReadOnlyList<string> Columns
    {
        get => _columns;
        private set
        {
            if (SetProperty(ref _columns, value))
            {
                OnPropertyChanged(nameof(HasNumberColumn));
                OnPropertyChanged(nameof(Text));
            }
        }
    }

    /// <summary>이 탭을 읽을 때 공급자에 넘길 구역 종류(DL-1). 이미 읽힌 채로 온 탭은 <see cref="DetailPart.Whole"/>·<see cref="DetailPart.Table"/>.</summary>
    public DetailPart Part { get; private init; } = DetailPart.Whole;

    /// <summary>내용을 읽었다(행이 없어 「없음」인 것 포함). 거짓이면 고를 때 <see cref="Part"/> 를 읽는다.</summary>
    public bool IsLoaded { get; private set; }

    /// <summary>표 대신 보일 안내(읽는 중·없음·읽지 못함). 빈 글이면 표를 보인다.</summary>
    public string Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
            {
                OnPropertyChanged(nameof(HasNotice));
            }
        }
    }

    public bool HasNotice => Notice.Length > 0;

    public IReadOnlyList<IReadOnlyList<object?>> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                OnPropertyChanged(nameof(Text));
            }
        }
    }

    /// <summary>열 너비를 맞춘 표 텍스트(첫 줄 = 머리).</summary>
    public string Text => Format(new DetailSection(Title, Columns, Rows));

    /// <summary>첫 칸이 <paramref name="key"/> 인 줄의 <paramref name="column"/> 칸을 바꾼다(인덱스 열을 읽은 뒤 식·DESC 로 바꿔 보일 때). 바뀌면 true.</summary>
    internal bool ReplaceCell(string key, string column, object? value)
    {
        var c = Columns.ToList().IndexOf(column);
        var r = Rows.ToList().FindIndex(row => row.Count > 0 && string.Equals(row[0] as string, key, StringComparison.Ordinal));
        if (c < 0 || r < 0 || c >= Rows[r].Count || Equals(Rows[r][c], value))
        {
            return false;
        }

        var rows = Rows.ToList();
        var row = rows[r].ToArray();
        row[c] = value;
        rows[r] = row;
        Rows = rows;
        return true;
    }

    /// <summary>아직 읽지 않은 탭 머리(DL-1): 고르면 <paramref name="part"/> 를 읽는다.</summary>
    internal static ObjectDetailSection CreatePending(string title, DetailPart part) =>
        new(new DetailSection(title, [], [])) { Part = part, IsLoaded = false };

    /// <summary>읽은 내용을 채운다. <paramref name="source"/> 가 null 이면 행이 없다(「없음」 안내).</summary>
    internal void Load(DetailSection? source)
    {
        if (source is null)
        {
            Columns = [];
            Rows = [];
            Notice = LiteralTranslator.IsEnglish ? "None" : "없음";
        }
        else
        {
            Columns = source.Columns;
            Rows = source.Rows;
            Notice = string.Empty;
        }

        IsLoaded = true;
    }

    /// <summary>표 대신 안내만 바꾼다(읽는 중·읽지 못함). 내용은 읽지 않은 채로 둔다.</summary>
    internal void ShowNotice(string notice) => Notice = notice;

    /// <summary>읽은 내용을 낡은 것으로 둔다(통계 수집 뒤): 내용은 그대로 보이고, 다음에 고를 때 다시 읽는다.</summary>
    internal void Forget()
    {
        if (Part is not (DetailPart.Whole or DetailPart.Table))
        {
            IsLoaded = false;
        }
    }

    /// <summary>「데이터」 탭 항목(표 내용 없음).</summary>
    internal static ObjectDetailSection CreateData() =>
        new(new DetailSection(ObjectDataViewModel.SectionTitle, [], [])) { IsData = true };

    internal static string Cell(object? v) => v switch
    {
        null => string.Empty,
        DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        DateTimeOffset d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString()?.ReplaceLineEndings(" ") ?? string.Empty,
    };

    private static string Format(DetailSection s)
    {
        var table = s.Rows.Select(r => r.Select(Cell).ToArray()).ToList();
        var widths = s.Columns.Select((c, i) => Math.Max(c.Length, table.Count == 0 ? 0 : table.Max(r => i < r.Length ? r[i].Length : 0))).ToArray();
        var sb = new StringBuilder();

        void Line(IReadOnlyList<string> cells)
        {
            for (var i = 0; i < widths.Length; i++)
            {
                var text = i < cells.Count ? cells[i] : string.Empty;
                sb.Append(text).Append(' ', widths[i] - text.Length);
                if (i < widths.Length - 1)
                {
                    sb.Append("  ");
                }
            }

            sb.AppendLine();
        }

        Line(s.Columns);
        Line([.. widths.Select(w => new string('-', w))]);
        foreach (var r in table)
        {
            Line(r);
        }

        return sb.ToString().TrimEnd();
    }
}
