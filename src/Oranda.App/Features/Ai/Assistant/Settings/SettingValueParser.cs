using System.Globalization;
using System.Text.RegularExpressions;
using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.Assistant.Settings;

/// <summary>
/// 사용자가 말한 글을 등록표 항목의 값으로 읽고(<see cref="TryParse"/>), 값을 카드에 보일 글로 바꾼다(<see cref="Show"/>).
/// 범위를 벗어난 값은 자르지 않고 오류와 허용 범위를 돌려준다(설계 3.4). 오류 글은 AI 가 읽고 사용자에게 알린다.
/// </summary>
public static partial class SettingValueParser
{
    private static readonly HashSet<string> On = new(StringComparer.Ordinal)
    {
        "true", "on", "yes", "y", "1", "켬", "켜", "켜기", "켜라", "켜자", "사용", "사용함", "활성", "활성화", "enable", "enabled",
    };

    private static readonly HashSet<string> Off = new(StringComparer.Ordinal)
    {
        "false", "off", "no", "n", "0", "끔", "꺼", "끄기", "꺼라", "끄자", "사용안함", "사용안해", "비활성", "비활성화", "해제", "disable", "disabled",
    };

    private static readonly string[] Polite = ["해주세요", "해줘", "주세요", "줘", "세요", "해", "요"];

    private static readonly string[] ChoiceTails = ["으로해줘", "로해줘", "으로바꿔", "로바꿔", "으로", "로", "모드", "해줘", "주세요"];

    private static readonly string[] BlankWords = ["", "기본", "기본값", "default", "auto", "자동", "none", "null", "없음", "비움"];

    // 숫자 하나와 흔한 단위(퍼센트·pt·초·일·행·MB·바이트). 천 단위 쉼표는 먼저 걷어 낸다.
    [GeneratedRegex(@"^\s*(-?\d+(?:\.\d+)?)\s*(%|퍼센트|pt|px|초|일|행|개|mb|바이트|byte|bytes|s)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"(?<=\d),(?=\d{3})")]
    private static partial Regex ThousandsComma();

    public static bool TryParse(SettingEntry entry, string? text, out object? value, out string error)
    {
        ArgumentNullException.ThrowIfNull(entry);
        value = null;
        error = string.Empty;
        var raw = (text ?? string.Empty).Trim();

        switch (entry.Kind)
        {
            case SettingKind.Toggle:
                return ParseToggle(raw, out value, out error);
            case SettingKind.Integer:
            case SettingKind.Number:
                return ParseNumber(entry, raw, out value, out error);
            case SettingKind.Choice:
                return ParseChoice(entry, raw, out value, out error);
            default:
                return ParseText(entry, raw, out value, out error);
        }
    }

    /// <summary>값을 카드에 보일 글로 바꾼다. <paramref name="language"/> 는 <c>ko</c>·<c>en</c>.</summary>
    public static string Show(SettingEntry entry, object? value, string language = "ko")
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (value is null)
        {
            return Word(language, entry.Kind == SettingKind.Text ? "Ai.setting.default" : "Ai.setting.auto", entry.Kind == SettingKind.Text ? "기본" : "자동");
        }

        return entry.Kind switch
        {
            SettingKind.Toggle => value is true ? Word(language, "Ai.setting.on", "켬") : Word(language, "Ai.setting.off", "끔"),
            SettingKind.Choice => ShowChoice(entry, value, language),
            SettingKind.Integer => Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            SettingKind.Number => FormatDecimal(Convert.ToDecimal(value, CultureInfo.InvariantCulture)),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty,
        };
    }

    /// <summary>허용 범위를 <c>8~32</c> 처럼 적는다.</summary>
    public static string RangeText(SettingEntry entry) =>
        entry.Min is { } min && entry.Max is { } max ? $"{FormatDecimal(min)}~{FormatDecimal(max)}" : string.Empty;

    private static bool ParseToggle(string raw, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        var key = Squash(raw);
        for (var pass = 0; pass < 2 && key.Length > 0; pass++)
        {
            if (On.Contains(key))
            {
                value = true;
                return true;
            }

            if (Off.Contains(key))
            {
                value = false;
                return true;
            }

            key = StripTail(key, Polite);
        }

        error = "켬/끔(true/false, on/off) 중 하나로 말해야 합니다.";
        return false;
    }

    private static bool ParseNumber(SettingEntry entry, string raw, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        if (raw.Length == 0 || BlankWords.Contains(raw, StringComparer.OrdinalIgnoreCase))
        {
            if (entry.Nullable)
            {
                return true; // 비움 = 자동
            }

            error = "값이 비어 있습니다. " + RangeHint(entry);
            return false;
        }

        var match = NumberPattern().Match(ThousandsComma().Replace(raw, string.Empty));
        if (!match.Success || !decimal.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            error = "숫자로 읽을 수 없습니다. " + RangeHint(entry);
            return false;
        }

        if (entry.Kind == SettingKind.Integer && number != decimal.Truncate(number))
        {
            error = "정수만 쓸 수 있습니다. " + RangeHint(entry);
            return false;
        }

        if ((entry.Min is { } min && number < min) || (entry.Max is { } max && number > max))
        {
            error = $"범위를 벗어났습니다. {RangeHint(entry)}";
            return false;
        }

        if (entry.Kind == SettingKind.Integer)
        {
            value = (int)number;
        }
        else
        {
            value = (double)number;
        }

        return true;
    }

    private static bool ParseChoice(SettingEntry entry, string raw, out object? value, out string error)
    {
        value = null;
        var choices = entry.Choices ?? [];
        var key = Squash(raw);
        for (var pass = 0; pass < 2 && key.Length > 0; pass++)
        {
            foreach (var choice in choices)
            {
                if (Squash(choice.Value) == key || Squash(choice.Label) == key || choice.Words.Any(w => Squash(w) == key))
                {
                    value = choice.Value;
                    error = string.Empty;
                    return true;
                }
            }

            key = StripTail(key, ChoiceTails);
        }

        error = "다음 중 하나여야 합니다: " + string.Join(", ", choices.Select(c => $"{c.Value}({c.Label})"));
        return false;
    }

    private static bool ParseText(SettingEntry entry, string raw, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        if (raw.Length == 0 || BlankWords.Contains(raw, StringComparer.OrdinalIgnoreCase))
        {
            if (entry.Nullable)
            {
                return true; // 비움·「기본」 = 기본값(null)
            }

            error = "값이 비어 있습니다.";
            return false;
        }

        // 글꼴은 설치된 글꼴인지 보지 않고 받는다(없는 글꼴은 화면이 기본 글꼴로 대신한다).
        value = raw;
        return true;
    }

    private static string ShowChoice(SettingEntry entry, object value, string language)
    {
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
        var choice = entry.Choices?.FirstOrDefault(c => c.Value == text);
        if (choice is null)
        {
            return text;
        }

        return choice.LabelKey is { } key ? StringCatalog.Get(language, key) ?? choice.Label : choice.Label;
    }

    private static string Word(string language, string key, string fallback) => StringCatalog.Get(language, key) ?? fallback;

    private static string RangeHint(SettingEntry entry) =>
        entry.Min is not null && entry.Max is not null ? $"허용 범위는 {RangeText(entry)} 입니다." : string.Empty;

    private static string FormatDecimal(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Squash(string text) =>
        new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray()).Trim('.', '!', '?', '。').ToLowerInvariant();

    private static string StripTail(string key, string[] tails)
    {
        foreach (var tail in tails)
        {
            if (key.Length > tail.Length && key.EndsWith(tail, StringComparison.Ordinal))
            {
                return key[..^tail.Length];
            }
        }

        return key;
    }
}
