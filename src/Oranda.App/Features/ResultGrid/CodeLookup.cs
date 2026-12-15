using System.Globalization;
using System.Text;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Execution;
using Oranda.Core.Grid;
using Oranda.Core.Metadata;
using Oranda.Core.Sessions;
using Oranda.Core.Text;

namespace Oranda.App.Features.ResultGrid;

/// <summary>
/// 코드 값 풀이(idea §2.4)의 열 하나: 결과 열 <see cref="Ordinal"/> 은 단일 열 외래키로 <see cref="Parent"/> 의 <see cref="KeyColumn"/> 을 참조하고,
/// 그 부모 행의 이름은 <see cref="NameColumn"/> 에 있다. <see cref="Numeric"/> 이면 키 값을 숫자로 맞춰 비교한다(10 과 10.0 이 같다).
/// </summary>
public sealed record CodeLookupColumn(int Ordinal, DbObjectRef Parent, string KeyColumn, string NameColumn, bool Numeric)
{
    /// <summary>머리글 풍선 도움말에 보이는 출처(<c>DEPT.DNAME</c>).</summary>
    public string SourceLabel => Parent.Name + "." + NameColumn;
}

/// <summary>부모 테이블에서 찾을 키 하나: 비교용으로 맞춘 글(<see cref="CodeNameRule.NormalizeKey"/>)과 바인드로 넘길 값.</summary>
public sealed record CodeKey(string Normalized, BindValue Value);

/// <summary>
/// 코드 값 풀이의 서버 쪽(실행 화면이 채운다, <see cref="ResultGridCommands.CodeNames"/>). 결과를 만든 세션으로만 부른다 — 활성 탭이 바뀌어도 다른 DB 를 읽지 않게.
/// 세션이 바쁘면 서버에 보내지 않고 <see cref="SessionBusyException"/>(부른 쪽이 잠시 뒤 다시 한다), 그 밖의 실패는 이유를 담은 예외.
/// </summary>
public interface ICodeNameSource
{
    /// <summary>결과 열 가운데 풀이할 열(단일 열 외래키 + 부모의 이름 열을 찾은 열). 없으면 빈 목록.</summary>
    Task<IReadOnlyList<CodeLookupColumn>> PlanAsync(ISession session, SqlStatement query, IReadOnlyList<ResultColumn> columns, CancellationToken ct);

    /// <summary>
    /// 키마다 부모 행의 이름(키 → 이름, 부모 행이 없거나 이름이 NULL 이면 null). 받은 키는 모두 답에 들어 있다.
    /// 이미 읽은 키는 접속·부모 테이블마다 기억해 두고 다시 묻지 않는다.
    /// </summary>
    Task<IReadOnlyDictionary<string, string?>> LookupAsync(ISession session, CodeLookupColumn column, IReadOnlyList<CodeKey> keys, CancellationToken ct);
}

/// <summary>코드 값 풀이의 규칙(서버를 부르지 않는 순수 함수): 이름 열 고르기, 키 값 맞추기, 조회 문장 만들기.</summary>
public static class CodeNameRule
{
    /// <summary>한 번에 묻는 키 수의 상한(결과 페이지 하나·열 하나마다). Oracle IN 목록 한도(1000)보다 작게 둔다.</summary>
    public const int MaxKeysPerQuery = 500;

    /// <summary>이름 열로 보는 이름 끝(대소문자 무시). <c>_NM</c>·<c>_NAME</c> 은 <c>NM</c>·<c>NAME</c> 에 들어 있다.</summary>
    private static readonly string[] NameSuffixes = ["NM", "NAME"];

    /// <summary>주석에 이 낱말이 있는 문자 열은 이름 열로 본다.</summary>
    private static readonly string[] NameCommentWords = ["명", "이름"];

    /// <summary>
    /// 부모 테이블의 「이름 열」: 키 열을 빼고 열 순서대로, 먼저 이름이 <c>_NM</c>·<c>_NAME</c>·<c>NM</c>·<c>NAME</c> 로 끝나는 문자 열,
    /// 없으면 주석에 「명」·「이름」 이 든 VARCHAR2 열. 민감 컬럼 이름 규칙(<see cref="SensitiveColumns.IsSensitive"/>, 고객명·전화 등)에 걸리는 열은
    /// 고르지 않는다 — 결과 그리드 옆에 개인 정보를 덧붙여 보이지 않게. 없으면 null(그 열은 풀이하지 않는다).
    /// 나중에 접속마다 사용자가 이름 열을 고를 수 있게 이 함수 하나로 모아 둔다.
    /// </summary>
    public static ColumnInfo? PickNameColumn(TableInfo parent, IReadOnlyCollection<string> keyColumns)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(keyColumns);
        var candidates = parent.Columns
            .OrderBy(c => c.Position)
            .Where(c => !keyColumns.Contains(c.Name, StringComparer.OrdinalIgnoreCase) && IsText(c.DataType) && !SensitiveColumns.IsSensitive(c.Name))
            .ToList();
        return candidates.FirstOrDefault(c => NameSuffixes.Any(s => c.Name.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
               ?? candidates.FirstOrDefault(c => IsVarchar(c.DataType) && c.Comment is { Length: > 0 } comment
                                                 && NameCommentWords.Any(w => comment.Contains(w, StringComparison.Ordinal)));
    }

    /// <summary>풀이할 수 있는 키 열 종류(문자·숫자). 날짜·LOB·RAW 등은 풀이하지 않는다.</summary>
    public static bool IsKeyKind(ColumnDataKind kind) => kind is ColumnDataKind.Text or ColumnDataKind.Number;

    /// <summary>
    /// 키 값을 비교용 글로 맞춘다. 숫자 열(<paramref name="numeric"/>)이면 소수 끝 0 을 지운 불변 문화 숫자(<c>10.0</c> → <c>10</c>, 드라이버가 준 원시 숫자 글도),
    /// 문자 열이면 글 그대로. NULL·빈 값·맞출 수 없는 형식이면 null(풀이하지 않는다).
    /// </summary>
    public static string? NormalizeKey(object? value, bool numeric)
    {
        switch (value)
        {
            case null or DBNull:
                return null;
            case string s when numeric:
                return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? Number(parsed) : s.Trim();
            case string s:
                return s.Length == 0 ? null : s;
            case decimal d:
                return Number(d);
            case byte or sbyte or short or ushort or int or uint or long or ulong:
                return Convert.ToDecimal(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
            case double or float when numeric:
                var dbl = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return double.IsFinite(dbl) && Math.Abs(dbl) < 7.9e28 ? Number((decimal)dbl) : null;
            default:
                return null;
        }

        static string Number(decimal d) => (d / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// <c>SELECT "KEY", "NAME" FROM "OWNER"."TABLE" WHERE "KEY" IN (:k1, :k2, …)</c>. 이름은 사전에 적힌 그대로 큰따옴표로 감싸고
    /// 값은 본문에 넣지 않고 바인드(<c>k1</c>…)로만 넘긴다. 키가 없거나 <see cref="MaxKeysPerQuery"/> 를 넘으면 예외.
    /// </summary>
    public static (SqlStatement Statement, Dictionary<string, BindValue> Binds) BuildQuery(CodeLookupColumn column, IReadOnlyList<CodeKey> keys)
    {
        ArgumentNullException.ThrowIfNull(column);
        ArgumentNullException.ThrowIfNull(keys);
        if (keys.Count == 0 || keys.Count > MaxKeysPerQuery)
        {
            throw new ArgumentOutOfRangeException(nameof(keys), keys.Count, $"키는 1~{MaxKeysPerQuery}개여야 합니다.");
        }

        var text = new StringBuilder("SELECT ")
            .Append(Quote(column.KeyColumn)).Append(", ").Append(Quote(column.NameColumn))
            .Append(" FROM ").Append(Quote(column.Parent.Owner)).Append('.').Append(Quote(column.Parent.Name))
            .Append(" WHERE ").Append(Quote(column.KeyColumn)).Append(" IN (");
        var names = new List<string>(keys.Count);
        var binds = new Dictionary<string, BindValue>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < keys.Count; i++)
        {
            var name = "k" + (i + 1).ToString(CultureInfo.InvariantCulture);
            text.Append(i == 0 ? ":" : ", :").Append(name);
            names.Add(name);
            binds[name] = keys[i].Value;
        }

        text.Append(')');
        return (new SqlStatement(text.ToString(), default, StatementKind.Query) { Verb = "SELECT", BindNames = names }, binds);
    }

    private static bool IsText(string? dataType) =>
        string.IsNullOrEmpty(dataType)
        || dataType.StartsWith("VARCHAR", StringComparison.OrdinalIgnoreCase)
        || dataType.StartsWith("NVARCHAR", StringComparison.OrdinalIgnoreCase)
        || dataType.StartsWith("CHAR", StringComparison.OrdinalIgnoreCase)
        || dataType.StartsWith("NCHAR", StringComparison.OrdinalIgnoreCase);

    private static bool IsVarchar(string? dataType) =>
        dataType is not null && (dataType.StartsWith("VARCHAR", StringComparison.OrdinalIgnoreCase) || dataType.StartsWith("NVARCHAR", StringComparison.OrdinalIgnoreCase));

    private static string Quote(string name) =>
        string.IsNullOrEmpty(name) || name.Contains('\0', StringComparison.Ordinal)
            ? throw new InvalidOperationException($"이름 {name} 은(는) SQL 에 쓸 수 없습니다.")
            : SqlIdentifier.QuoteAlways(name);
}
