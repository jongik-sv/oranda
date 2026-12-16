using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Oranda.Core.Ai.A2ui;

/// <summary>A2UI 기본 카탈로그의 함수. 값만 계산한다(바깥에 영향이 없다). <c>openUrl</c> 은 누름 처리에서 따로 한다.</summary>
internal static partial class A2uiFunctions
{
    public const int MaxPattern = 256;

    /// <summary>정규식으로 볼 값의 길이(규격 값).</summary>
    private const int MaxMatchedText = 4_096;

    private static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(100);

    public static JsonNode? Call(A2uiScope scope, string name, JsonObject args) => name switch
    {
        "required" => Result(IsPresent(scope.Evaluate(args["value"]))),
        "regex" => Result(Matches(scope.Text(args["value"]), args["pattern"].AsText())),
        "length" => Result(InRange(LengthOf(scope.Evaluate(args["value"])), args["min"].AsNumber(), args["max"].AsNumber())),
        "numeric" => Result(scope.Number(args["value"]) is { } n && InRange(n, args["min"].AsNumber(), args["max"].AsNumber())),
        "email" => Result(EmailPattern().IsMatch(scope.Text(args["value"]))),
        "formatString" => A2uiTemplate.Format(scope, scope.Text(args["value"])),
        "formatNumber" => scope.Number(args["value"]) is { } number ? Number(number, scope.Number(args["decimals"]), Grouping(scope, args)) : string.Empty,
        "formatCurrency" => scope.Number(args["value"]) is { } amount ? Currency(amount, scope.Text(args["currency"]), scope.Number(args["decimals"]), Grouping(scope, args)) : string.Empty,
        "formatDate" => Date(scope.Evaluate(args["value"]), scope.Text(args["format"])),
        "pluralize" => Pluralize(scope, args),
        "and" => Values(scope, args).All(v => v),
        "or" => Values(scope, args).Any(v => v),
        "not" => !scope.Flag(args["value"]),
        "@index" => scope.Index is { } index ? index + (scope.Number(args["offset"]) ?? 0) : null,
        _ => null,
    };

    public static bool IsUsablePattern(string? pattern)
    {
        if (pattern is null || pattern.Length > MaxPattern || BackReference().IsMatch(pattern))
        {
            return false;
        }

        try
        {
            _ = new Regex(pattern, RegexOptions.CultureInvariant, MatchTimeout);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static bool Matches(string value, string? pattern)
    {
        if (value.Length > MaxMatchedText || !IsUsablePattern(pattern))
        {
            return false;
        }

        try
        {
            return Regex.IsMatch(value, pattern!, RegexOptions.CultureInvariant, MatchTimeout);
        }
        catch (RegexMatchTimeoutException)
        {
            return false; // AI 가 준 정규식이 화면을 멈추지 못하게 한다
        }
    }

    private static JsonObject Result(bool valid) => new() { ["valid"] = valid };

    private static bool IsPresent(JsonNode? value) => value switch
    {
        null => false,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => value.AsBoolean() ?? value.ToDisplay().Trim().Length > 0, // 체크 안 한 칸(false)은 비어 있는 것으로 본다
    };

    private static double LengthOf(JsonNode? value) => value is JsonArray a ? a.Count : value.ToDisplay().EnumerateRunes().Count();

    private static bool InRange(double value, double? min, double? max) => (min is null || value >= min) && (max is null || value <= max);

    private static IEnumerable<bool> Values(A2uiScope scope, JsonObject args) =>
        args["values"] is JsonArray values ? values.Select(scope.Flag) : [scope.Flag(args["values"])];

    private static bool Grouping(A2uiScope scope, JsonObject args) => args["grouping"] is not { } grouping || scope.Flag(grouping);

    private static string Number(double value, double? decimals, bool grouping)
    {
        var digits = decimals is { } d ? (int)Math.Clamp(d, 0, 15) : -1;
        var fraction = digits < 0 ? ".###" : digits == 0 ? string.Empty : "." + new string('0', digits);
        return value.ToString((grouping ? "#,##0" : "0") + fraction, CultureInfo.CurrentCulture);
    }

    private static string Currency(double value, string currency, double? decimals, bool grouping)
    {
        var code = currency.Trim().ToUpperInvariant();
        var text = Number(Math.Abs(value), decimals ?? (code is "KRW" or "JPY" ? 0 : 2), grouping);
        var symbol = code switch
        {
            "KRW" => "₩",
            "USD" => "$",
            "EUR" => "€",
            "JPY" or "CNY" => "¥",
            "GBP" => "£",
            _ => code + " ",
        };
        return (value < 0 ? "-" : string.Empty) + symbol + text;
    }

    private static string Pluralize(A2uiScope scope, JsonObject args)
    {
        var form = scope.Number(args["value"]) switch
        {
            0 => "zero",
            1 => "one",
            2 => "two",
            _ => "other",
        };
        return scope.Text(args[form] ?? args["other"]);
    }

    /// <summary>ISO 8601 날짜·시각(또는 epoch 밀리초)을 TR35 꼴로 쓴다. 날짜로 못 읽으면 온 글 그대로.</summary>
    private static string Date(JsonNode? value, string format)
    {
        var text = value.ToDisplay();
        DateTime date;
        if (value.AsNumber() is { } epoch && value.AsText() is null)
        {
            date = DateTimeOffset.UnixEpoch.AddMilliseconds(Math.Clamp(epoch, -6e13, 2e14)).LocalDateTime;
        }
        else if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var parsed))
        {
            date = parsed.LocalDateTime;
        }
        else
        {
            return text;
        }

        var result = new StringBuilder();
        for (var i = 0; i < format.Length;)
        {
            var c = format[i];
            if (c == '\'')
            {
                var end = format.IndexOf('\'', i + 1);
                end = end < 0 ? format.Length : end;
                result.Append(end == i + 1 ? "'" : format.AsSpan(i + 1, end - i - 1));
                i = end + 1;
                continue;
            }

            var count = 1;
            while (i + count < format.Length && format[i + count] == c)
            {
                count++;
            }

            result.Append(char.IsAsciiLetter(c) && NetFormat(c, count) is { } net ? date.ToString(net, CultureInfo.CurrentCulture) : format.AsSpan(i, count));
            i += count;
        }

        return result.ToString();
    }

    /// <summary>TR35 글자 묶음 → .NET 사용자 지정 서식(글자 하나면 <c>%</c> 를 붙인다).</summary>
    private static string? NetFormat(char c, int count) => c switch
    {
        'y' => count == 2 ? "yy" : "yyyy",
        'M' or 'L' => count == 1 ? "%M" : new string('M', Math.Min(count, 4)),
        'd' => count == 1 ? "%d" : "dd",
        'E' => count >= 4 ? "dddd" : "ddd",
        'H' or 'h' or 'm' or 's' => count == 1 ? "%" + c : new string(c, 2),
        'a' => "tt",
        'S' => count > 7 ? null : count == 1 ? "%f" : new string('f', count),
        _ => null,
    };

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.CultureInvariant)]
    private static partial Regex EmailPattern();

    [GeneratedRegex(@"\\[1-9]|\\k|\(\?<|\(\?'", RegexOptions.CultureInvariant)]
    private static partial Regex BackReference();
}
