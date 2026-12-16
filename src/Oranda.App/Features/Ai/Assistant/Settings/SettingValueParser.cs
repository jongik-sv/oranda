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
        "false", "off", "no", "n", "0", "끔", "꺼", "끄", "끄기", "꺼라", "끄자", "사용안함", "사용안해", "비활성", "비활성화", "해제", "disable", "disabled",
    };

    private static readonly string[] Polite = ["해주세요", "해줘", "주세요", "줘", "세요", "해", "요"];

    private static readonly string[] ChoiceTails = ["으로해주세요", "로해주세요", "으로해줘", "로해줘", "으로바꿔줘", "로바꿔줘", "으로바꿔", "로바꿔", "으로", "로", "모드", "바꿔주세요", "바꿔줘", "바꿔", "해주세요", "해줘", "주세요", "줘", "세요", "해", "요"];

    // 말한 단위 글자 → 단위 종류(SettingEntry.Unit). 한국어·영어 표기.
    private static readonly Dictionary<string, string> UnitWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["%"] = "percent", ["퍼센트"] = "percent", ["percent"] = "percent",
        ["pt"] = "pt", ["포인트"] = "pt", ["point"] = "pt", ["points"] = "pt",
        ["초"] = "sec", ["s"] = "sec", ["sec"] = "sec", ["secs"] = "sec", ["second"] = "sec", ["seconds"] = "sec",
        ["일"] = "day", ["날"] = "day", ["day"] = "day", ["days"] = "day",
        ["행"] = "row", ["row"] = "row", ["rows"] = "row",
        ["개"] = "count",
        ["mb"] = "mb", ["메가"] = "mb", ["메가바이트"] = "mb", ["megabyte"] = "mb", ["megabytes"] = "mb",
        ["바이트"] = "byte", ["byte"] = "byte", ["bytes"] = "byte",
        ["칸"] = "col",
    };

    private static readonly Dictionary<string, string> UnitNames = new()
    {
        ["percent"] = "%", ["pt"] = "pt", ["sec"] = "초", ["day"] = "일", ["row"] = "행",
        ["count"] = "개", ["mb"] = "MB", ["byte"] = "바이트", ["col"] = "칸",
    };

    private static readonly string[] BlankWords = ["", "기본", "기본값", "default", "auto", "자동", "none", "null", "없음", "비움"];

    // 숫자 하나와 뒤따르는 단위 글자(단위는 UnitOf 가 풀고 항목의 단위와 맞는지 본다). 천 단위 쉼표는 먼저 걷어 낸다.
    [GeneratedRegex(@"^\s*(-?\d+(?:\.\d+)?)\s*(\S.*?)?\s*$", RegexOptions.CultureInvariant)]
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
        for (var pass = 0; pass < 3 && key.Length > 0; pass++)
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

        if (match.Groups[2].Success && !UnitMatches(entry, match.Groups[2].Value.Trim()))
        {
            error = entry.Unit is { } unit
                ? $"단위는 {UnitNames[unit]} 로 말해야 합니다(단위 변환은 하지 않습니다). {RangeHint(entry)}"
                : $"이 항목은 단위 없이 숫자만 씁니다. {RangeHint(entry)}";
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
        for (var pass = 0; pass < 3 && key.Length > 0; pass++)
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

    // 글에 단위가 있으면 항목 자신의 단위와 같을 때만 받는다(항목에서 정한다, 글에서 짐작하지 않는다).
    private static bool UnitMatches(SettingEntry entry, string unitText) =>
        entry.Unit is { } unit && UnitWords.TryGetValue(unitText, out var spoken) && spoken == unit;

    // 설정 창 글꼴 칸의 첫 선택지(「기본 고정폭 글꼴」, 저장하면 null)를 말한 글인가. 두 언어 모두 본다.
    private static bool IsDefaultFontName(string raw)
    {
        var key = Squash(raw).Trim('(', ')');
        return StringCatalog.Languages.Any(l =>
            StringCatalog.Get(l, "Shell.settings.editorFontDefault") is { } name && Squash(name).Trim('(', ')') == key);
    }

    private static bool ParseText(SettingEntry entry, string raw, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        if (raw.Length == 0 || BlankWords.Contains(raw, StringComparer.OrdinalIgnoreCase) || (entry.Nullable && IsDefaultFontName(raw)))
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

    // 비울 수 있는 항목은 기본으로 되돌리는 말도 알린다(그 말을 모르면 AI 가 숫자로 짐작해 넣는다).
    private static string RangeHint(SettingEntry entry) =>
        (entry.Min is not null && entry.Max is not null ? $"허용 범위는 {RangeText(entry)} 입니다." : string.Empty)
        + (entry.Nullable ? " 기본으로 되돌리려면 「자동」(auto)이라고 합니다." : string.Empty);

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
