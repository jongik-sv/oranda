using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Oranda.Core.Rollback;

namespace Oranda.Core.Transfer.Compare;

/// <summary>견주는 값의 무리. 두 쪽 열의 무리가 같아야 견준다(<see cref="DataComparePlanner"/>).</summary>
public enum CompareFamily
{
    /// <summary>문자(VARCHAR2·CHAR·NVARCHAR2·NCHAR). 같음 = 글자 그대로, 키 순서 = 유니코드 코드 포인트(이진 정렬, AL32UTF8 바이트 순서와 같다).</summary>
    Text,

    /// <summary>NUMBER·FLOAT. 같음·순서 = 수 값(TM9 글자 <c>.5</c>·<c>0.50</c>·<c>5E-1</c> 이 모두 같다).</summary>
    Number,

    /// <summary>BINARY_FLOAT·BINARY_DOUBLE. 값 = double(Oracle 드라이버는 수, Tibero 는 <c>TO_CHAR</c> 글자로 온다).</summary>
    Binary,

    /// <summary>날짜·시각·간격·RAW·ROWID: 고정 형식 글자(앞뒤 빈칸 무시).</summary>
    Fixed,

    /// <summary>CLOB·NCLOB·BLOB: 길이와 SHA-256.</summary>
    Lob,

    /// <summary>견줄 수 없는 형식(LONG·XMLTYPE·JSON·객체 등).</summary>
    Unsupported,
}

/// <summary>
/// 데이터 비교의 값 다루기: 읽은 값 다듬기(<see cref="Prepare"/>), 같음(<see cref="AreEqual"/>), 키 순서(<see cref="CompareKey"/>), 화면 글(<see cref="Display"/>).
/// 값은 서버에서 고정 형식 글자로 읽는다(<see cref="IRollbackDialect.ReadExpression"/>, 시점 비교·원복과 같은 식) — Oracle·Tibero 가 같은 글자를 낸다(RB-13).
/// </summary>
public static class DataCompareValues
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>형식 이름(<see cref="RollbackColumn.DataType"/>)이 LOB 인가(CLOB·NCLOB·BLOB).</summary>
    public static bool IsLobType(string dataType)
    {
        ArgumentNullException.ThrowIfNull(dataType);
        var head = dataType.Trim().ToUpperInvariant().Split('(', ' ')[0];
        return head is "CLOB" or "NCLOB" or "BLOB";
    }

    /// <summary>열 형식 → 무리.</summary>
    public static CompareFamily FamilyOf(RollbackColumn column)
    {
        ArgumentNullException.ThrowIfNull(column);
        return column.Kind switch
        {
            RollbackValueKind.Text or RollbackValueKind.NationalText => CompareFamily.Text,
            RollbackValueKind.Number => CompareFamily.Number,
            RollbackValueKind.BinaryFloat or RollbackValueKind.BinaryDouble => CompareFamily.Binary,
            RollbackValueKind.Large => IsLobType(column.DataType) ? CompareFamily.Lob : CompareFamily.Unsupported,
            _ => CompareFamily.Fixed,
        };
    }

    /// <summary>
    /// 드라이버가 준 값 → 견줄 값. NULL 은 null. LOB 은 <see cref="LobDigest"/>(값 자체는 남기지 않는다), 이진 부동소수는 double,
    /// 나머지는 글자(글자가 아니면 <paramref name="toText"/>, 없으면 불변 문화권 글자).
    /// </summary>
    public static object? Prepare(CompareColumn column, object? value, Func<object?, string?>? toText = null)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (value is null or DBNull)
        {
            return null;
        }

        if (column.Mode == CompareMode.Lob)
        {
            return value switch
            {
                byte[] bytes => new LobDigest(bytes.LongLength, Convert.ToHexString(SHA256.HashData(bytes))),
                string text => new LobDigest(text.Length, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))),
                LobDigest digest => digest,
                _ => Prepare(column, Text(value, toText)),
            };
        }

        if (FamilyOf(column.Source) == CompareFamily.Binary)
        {
            return ToDouble(value, column.Source.Kind == RollbackValueKind.BinaryFloat, toText) is { } d ? d : Text(value, toText);
        }

        return value is string s ? s : Text(value, toText);
    }

    /// <summary>두 견줄 값이 같은가(무리 규칙). 둘 다 NULL 이면 같다.</summary>
    public static bool AreEqual(CompareColumn column, object? a, object? b)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        return string.Equals(Canonical(column, a), Canonical(column, b), StringComparison.Ordinal);
    }

    /// <summary>키 값 순서(서버 ORDER BY 와 같은 규칙: 수는 값, 문자는 코드 포인트, 그 밖은 고정 형식 글자). NULL 은 가장 뒤.</summary>
    public static int CompareKey(CompareColumn column, object? a, object? b)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (a is null || b is null)
        {
            return a is null ? (b is null ? 0 : 1) : -1;
        }

        switch (FamilyOf(column.Source))
        {
            case CompareFamily.Number when NumberKey.TryParse(Text(a, null), out var x) && NumberKey.TryParse(Text(b, null), out var y):
                return x.CompareTo(y);
            case CompareFamily.Text:
                return CompareCodePoints(Text(a, null), Text(b, null));
            default:
                return string.CompareOrdinal(Canonical(column, a), Canonical(column, b));
        }
    }

    /// <summary>화면에 보일 글. NULL 은 <c>(NULL)</c>, 수는 다듬은 글(<c>.5</c> → <c>0.5</c>), LOB 은 길이와 해시 앞부분.</summary>
    /// <param name="column">열</param>
    /// <param name="value">견줄 값</param>
    /// <param name="lobTemplate">LOB 칸 틀(<see cref="DataCompareText.LobDisplay"/>, 화면이 번역한 것을 넘긴다)</param>
    public static string Display(CompareColumn column, object? value, string lobTemplate = DataCompareText.LobDisplay)
    {
        ArgumentNullException.ThrowIfNull(column);
        return value switch
        {
            null => "(NULL)",
            LobDigest d => CompareMessage.Fill(lobTemplate, [d.Length.ToString(Inv), d.Sha256[..Math.Min(12, d.Sha256.Length)]]),
            _ when FamilyOf(column.Source) == CompareFamily.Number && NumberKey.TryParse(Text(value, null), out var n) => n.ToDisplay(),
            _ => Canonical(column, value),
        };
    }

    /// <summary>같음 판정에 쓰는 다듬은 글.</summary>
    private static string Canonical(CompareColumn column, object value)
    {
        if (value is LobDigest lob)
        {
            return lob.Length.ToString(Inv) + ":" + lob.Sha256;
        }

        switch (FamilyOf(column.Source))
        {
            case CompareFamily.Number:
                var text = Text(value, null);
                return NumberKey.TryParse(text, out var n) ? n.ToCanonical() : text.Trim();
            case CompareFamily.Binary:
                return ToDouble(value, column.Source.Kind == RollbackValueKind.BinaryFloat, null) is { } d ? DoubleText(d, column.Source.Kind == RollbackValueKind.BinaryFloat) : Text(value, null);
            case CompareFamily.Fixed:
                return Text(value, null).Trim();
            default:
                return Text(value, null);
        }
    }

    private static string Text(object value, Func<object?, string?>? toText) => value switch
    {
        string s => s,
        byte[] bytes => Convert.ToHexString(bytes),
        double d => d.ToString("R", Inv),
        float f => f.ToString("R", Inv),
        IFormattable f when toText is null => f.ToString(null, Inv),
        _ => toText?.Invoke(value) ?? Convert.ToString(value, Inv) ?? string.Empty,
    };

    private static string DoubleText(double d, bool single)
    {
        if (double.IsNaN(d))
        {
            return "NaN";
        }

        if (double.IsInfinity(d))
        {
            return d > 0 ? "Infinity" : "-Infinity";
        }

        return single ? ((float)d).ToString("R", Inv) : d.ToString("R", Inv);
    }

    /// <summary>이진 부동소수 값·글자 → double. Oracle <c>TO_CHAR</c>(<c>1.5E+000</c>, <c>Nan</c>, <c>Inf</c>)·Tibero 글자도 받는다. 못 읽으면 null.</summary>
    private static double? ToDouble(object value, bool single, Func<object?, string?>? toText)
    {
        switch (value)
        {
            case double d:
                return d;
            case float f:
                return f;
            case decimal m:
                return (double)m;
        }

        var t = Text(value, toText).Trim();
        switch (t.ToUpperInvariant())
        {
            case "NAN":
                return double.NaN;
            case "INF" or "+INF" or "INFINITY" or "+INFINITY" or "BINARY_FLOAT_INFINITY" or "BINARY_DOUBLE_INFINITY":
                return double.PositiveInfinity;
            case "-INF" or "-INFINITY" or "-BINARY_FLOAT_INFINITY" or "-BINARY_DOUBLE_INFINITY":
                return double.NegativeInfinity;
        }

        if (single && float.TryParse(t, NumberStyles.Float, Inv, out var s))
        {
            return s;
        }

        return double.TryParse(t, NumberStyles.Float, Inv, out var parsed) ? parsed : null;
    }

    /// <summary>유니코드 코드 포인트 순서(UTF-16 서수 비교와 달리 보충 평면 글자가 U+E000~U+FFFF 뒤에 온다 — UTF-8 바이트 순서와 같다).</summary>
    public static int CompareCodePoints(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            System.Text.Rune.DecodeFromUtf16(a.AsSpan(i), out var ra, out var na);
            System.Text.Rune.DecodeFromUtf16(b.AsSpan(j), out var rb, out var nb);
            var c = ra.Value.CompareTo(rb.Value);
            if (c != 0)
            {
                return c;
            }

            i += Math.Max(na, 1);
            j += Math.Max(nb, 1);
        }

        return (i < a.Length ? 1 : 0) - (j < b.Length ? 1 : 0);
    }

    /// <summary>
    /// 10진 수 글(TM9: 부호, 숫자, 소수점, 지수 <c>E±n</c>)을 정밀도를 잃지 않고 견주는 꼴: 0.d₁d₂… × 10^<see cref="Exponent"/>.
    /// decimal(28자리)보다 긴 NUMBER(38자리)도 다룬다.
    /// </summary>
    private readonly record struct NumberKey(int Sign, string Digits, int Exponent) : IComparable<NumberKey>
    {
        public static bool TryParse(string text, out NumberKey key)
        {
            key = default;
            var s = text.Trim();
            if (s.Length == 0)
            {
                return false;
            }

            var i = 0;
            var negative = false;
            if (s[0] is '-' or '+')
            {
                negative = s[0] == '-';
                i = 1;
            }

            var digits = new StringBuilder();
            var pointAt = -1;
            var seenDigit = false;
            for (; i < s.Length; i++)
            {
                var ch = s[i];
                if (char.IsAsciiDigit(ch))
                {
                    digits.Append(ch);
                    seenDigit = true;
                }
                else if (ch == '.' && pointAt < 0)
                {
                    pointAt = digits.Length;
                }
                else
                {
                    break;
                }
            }

            if (!seenDigit)
            {
                return false;
            }

            var exponent = 0;
            if (i < s.Length)
            {
                if (s[i] is not ('E' or 'e') || !int.TryParse(s.AsSpan(i + 1), NumberStyles.AllowLeadingSign, Inv, out exponent))
                {
                    return false;
                }
            }

            var all = digits.ToString();
            var intDigits = pointAt < 0 ? all.Length : pointAt;
            var lead = 0;
            while (lead < all.Length && all[lead] == '0')
            {
                lead++;
            }

            var body = all[lead..].TrimEnd('0');
            if (body.Length == 0)
            {
                key = new NumberKey(0, string.Empty, 0);
                return true;
            }

            key = new NumberKey(negative ? -1 : 1, body, intDigits - lead + exponent);
            return true;
        }

        public int CompareTo(NumberKey other)
        {
            if (Sign != other.Sign)
            {
                return Sign.CompareTo(other.Sign);
            }

            if (Sign == 0)
            {
                return 0;
            }

            var magnitude = Exponent != other.Exponent ? Exponent.CompareTo(other.Exponent) : CompareDigits(Digits, other.Digits);
            return Sign * magnitude;
        }

        private static int CompareDigits(string a, string b)
        {
            var n = Math.Max(a.Length, b.Length);
            return string.CompareOrdinal(a.PadRight(n, '0'), b.PadRight(n, '0'));
        }

        public string ToCanonical() => Sign == 0 ? "0" : (Sign < 0 ? "-" : string.Empty) + "0." + Digits + "E" + Exponent.ToString(Inv);

        /// <summary>사람이 읽는 글: 지수가 크지 않으면 고정 소수점(<c>0.5</c>, <c>1200</c>), 아니면 <c>1.2E+40</c>.</summary>
        public string ToDisplay()
        {
            if (Sign == 0)
            {
                return "0";
            }

            var sign = Sign < 0 ? "-" : string.Empty;
            if (Exponent is > 40 or < -40)
            {
                var mantissa = Digits.Length == 1 ? Digits : Digits[0] + "." + Digits[1..];
                var e = Exponent - 1;
                return sign + mantissa + "E" + (e >= 0 ? "+" : "-") + Math.Abs(e).ToString(Inv);
            }

            if (Exponent <= 0)
            {
                return sign + "0." + new string('0', -Exponent) + Digits;
            }

            return Exponent >= Digits.Length
                ? sign + Digits + new string('0', Exponent - Digits.Length)
                : sign + Digits[..Exponent] + "." + Digits[Exponent..];
        }
    }
}
