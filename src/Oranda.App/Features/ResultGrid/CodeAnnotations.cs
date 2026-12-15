namespace Oranda.App.Features.ResultGrid;

/// <summary>
/// 결과 하나의 코드 값 풀이 상태(UI 스레드에서만 쓴다): 풀이할 열마다 지금까지 읽은 이름(키 → 이름)과 이미 물은 키, 실패 이유.
/// 그리드는 그리기만 이것을 읽는다 — 셀 글자(<see cref="ResultGridModel.GetCellText"/>)·복사·내보내기·찾기·거르기는 원래 값만 본다.
/// </summary>
public sealed class CodeAnnotations
{
    private readonly Dictionary<int, CodeColumnNames> _columns;

    public CodeAnnotations(IEnumerable<CodeLookupColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        _columns = columns.ToDictionary(c => c.Ordinal, c => new CodeColumnNames(c));
    }

    /// <summary>풀이할 열(결과 열 번호 순서).</summary>
    public IEnumerable<CodeColumnNames> Columns => _columns.Values.OrderBy(c => c.Column.Ordinal);

    /// <summary>결과 열 <paramref name="ordinal"/> 의 풀이 상태. 풀이하지 않는 열이면 null.</summary>
    public CodeColumnNames? For(int ordinal) => _columns.GetValueOrDefault(ordinal);
}

/// <summary>풀이할 열 하나의 상태.</summary>
public sealed class CodeColumnNames(CodeLookupColumn column)
{
    private readonly Dictionary<string, string?> _names = new(StringComparer.Ordinal);
    private readonly HashSet<string> _asked = new(StringComparer.Ordinal);

    public CodeLookupColumn Column { get; } = column;

    /// <summary>풀이하지 못한 이유(권한 없음·시간 초과 등). 실패하면 이 열은 더 묻지 않고 머리글에 표시만 남긴다. 없으면 null.</summary>
    public string? Failure { get; private set; }

    /// <summary>읽은 키 수(시험·진단용).</summary>
    public int KnownCount => _names.Count;

    /// <summary>이 키의 이름을 읽었고 NULL 이 아니면 true.</summary>
    public bool TryGetName(string key, out string name)
    {
        if (_names.TryGetValue(key, out var found) && found is { Length: > 0 })
        {
            name = found;
            return true;
        }

        name = string.Empty;
        return false;
    }

    /// <summary>이미 물었거나(답을 기다리는 중 포함) 답을 받은 키.</summary>
    public bool WasAsked(string key) => _asked.Contains(key) || _names.ContainsKey(key);

    /// <summary>물을 키로 표시한다(같은 키를 두 번 묻지 않게).</summary>
    public void MarkAsked(string key) => _asked.Add(key);

    /// <summary>물었지만 답을 받지 못한 키(세션이 계속 바빴다)를 다시 물을 수 있게 되돌린다.</summary>
    public void ForgetAsked(IEnumerable<string> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (var key in keys)
        {
            _asked.Remove(key);
        }
    }

    /// <summary>받은 답을 더한다.</summary>
    public void Add(IReadOnlyDictionary<string, string?> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        foreach (var (key, name) in names)
        {
            _names[key] = name;
        }
    }

    /// <summary>이 열의 풀이를 멈추고 이유를 남긴다(오류 창은 띄우지 않는다).</summary>
    public void Fail(string reason) => Failure = string.IsNullOrWhiteSpace(reason) ? "알 수 없는 오류" : reason;
}
