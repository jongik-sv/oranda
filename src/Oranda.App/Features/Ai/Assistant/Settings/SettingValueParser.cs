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
        "false", "off", "no", "n", "0", "끔", "꺼", "끄", "끄기", "꺼라", "끄자", "멈춰", "멈추", "멈춤", "중지", "사용안함", "사용안해", "비활성", "비활성화", "해제", "disable", "disabled",
    };

    private static readonly string[] Polite = ["해주세요", "해줘", "주세요", "줘", "주십시오", "십시오", "세요", "해", "요"];

    private static readonly string[] ChoiceTails = ["으로해주세요", "로해주세요", "으로해줘", "로해줘", "으로바꿔줘", "로바꿔줘", "으로바꿔", "로바꿔", "으로", "로", "모드", "바꿔주세요", "바꿔줘", "바꿔", "해주세요", "해줘", "주세요", "줘", "세요", "해", "요"];

    // 말한 단위 글자 → 단위 종류(SettingEntry.Unit). 한국어·영어 표기.
    private static readonly Dictionary<string, string> UnitWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["%"] = "percent", ["퍼센트"] = "percent", ["percent"] = "percent",
        ["pt"] = "pt", ["포인트"] = "pt", ["point"] = "pt", ["points"] = "pt",
        ["초"] = "sec", ["s"] = "sec", ["sec"] = "sec", ["secs"] = "sec", ["second"] = "sec", ["seconds"] = "sec",
        ["일"] = "day", ["날"] = "day", ["day"] = "day", ["days"] = "day",
        ["행"] = "row", ["row"] = "row", ["rows"] = "row",
        ["개"] = "count", ["item"] = "count", ["items"] = "count", ["entry"] = "count", ["entries"] = "count",
        ["mb"] = "mb", ["메가"] = "mb", ["메가바이트"] = "mb", ["megabyte"] = "mb", ["megabytes"] = "mb",
        ["바이트"] = "byte", ["byte"] = "byte", ["bytes"] = "byte",
        ["칸"] = "col", ["col"] = "col", ["cols"] = "col", ["column"] = "col", ["columns"] = "col",
    };

    // 오류 글에 쓸 단위 이름(한국어 글, 리소스 키가 있으면 화면 언어로 바꾼다). 키가 없는 것은 어느 언어에서나 같다.
    private static readonly Dictionary<string, (string Korean, string? Key)> UnitNames = new()
    {
        ["percent"] = ("%", null), ["pt"] = ("pt", null), ["sec"] = ("초", "Ai.setting.unit.sec"), ["day"] = ("일", "Ai.setting.unit.day"),
        ["row"] = ("행", "Ai.setting.unit.row"), ["count"] = ("개", "Ai.setting.unit.count"), ["mb"] = ("MB", null),
        ["byte"] = ("바이트", "Ai.setting.unit.byte"), ["col"] = ("칸", "Ai.setting.unit.col"),
    };

    private const int MaxSimilarFonts = 5;
    private const double MinFontSimilarity = 0.25;

    // 이름이 여럿인 한글 글꼴. OS 가 목록에 어느 이름을 줄지, 사용자가 어느 이름을 말할지 모르므로 한 묶음의 이름 어느 것으로든 찾는다
    // (한글 이름 하나에 영어 이름이 둘 이상일 수 있다: 궁서는 Windows 에서 Gungsuh, macOS 에서 GungSeo).
    private static readonly Dictionary<string, string[]> OtherFontNames = new (string Korean, string[] English)[]
    {
        ("맑은 고딕", ["Malgun Gothic"]),
        ("굴림", ["Gulim"]),
        ("굴림체", ["GulimChe"]),
        ("돋움", ["Dotum"]),
        ("돋움체", ["DotumChe"]),
        ("바탕", ["Batang"]),
        ("바탕체", ["BatangChe"]),
        ("궁서", ["Gungsuh", "GungSeo"]),
        ("궁서체", ["GungsuhChe", "GungSeoChe"]),
        ("나눔고딕", ["NanumGothic"]),
        ("나눔고딕코딩", ["NanumGothicCoding"]),
        ("나눔명조", ["NanumMyeongjo"]),
    }.Select(f => new[] { f.Korean }.Concat(f.English).Select(Squash).ToArray())
        .SelectMany(names => names.Select(n => (Name: n, Others: names.Where(o => o != n).ToArray())))
        .ToDictionary(f => f.Name, f => f.Others, StringComparer.Ordinal);

    private static readonly string[] BlankWords = ["", "기본", "기본값", "default", "auto", "자동", "none", "null", "없음", "비움"];

    // 숫자 하나와 뒤따르는 단위 글자(단위는 UnitOf 가 풀고 항목의 단위와 맞는지 본다). 천 단위 쉼표는 먼저 걷어 낸다.
    [GeneratedRegex(@"^\s*(-?\d+(?:\.\d+)?)\s*(\S.*?)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"(?<=\d),(?=\d{3})")]
    private static partial Regex ThousandsComma();

    /// <summary>말한 글을 항목의 값으로 읽는다. 못 읽으면 <paramref name="error"/> 에 허용 값을 적는다.</summary>
    /// <param name="installedFonts">이 PC 에 깔린 글꼴 이름(글꼴 항목만 부른다). 없으면 글꼴 이름은 모두 거부하고 「기본」만 받는다.</param>
    /// <param name="language">오류 글의 언어(<c>ko</c>·<c>en</c>). null 이면 지금 화면 언어.</param>
    public static bool TryParse(SettingEntry entry, string? text, out object? value, out string error, Func<IEnumerable<string>>? installedFonts = null, string? language = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        value = null;
        error = string.Empty;
        language ??= LiteralTranslator.Language;
        var raw = (text ?? string.Empty).Trim();

        switch (entry.Kind)
        {
            case SettingKind.Toggle:
                return ParseToggle(raw, language, out value, out error);
            case SettingKind.Integer:
            case SettingKind.Number:
                return ParseNumber(entry, raw, language, out value, out error);
            case SettingKind.Choice:
                return ParseChoice(entry, raw, language, out value, out error);
            default:
                return ParseFont(entry, raw, installedFonts, language, out value, out error);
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

    private static bool ParseToggle(string raw, string language, out object? value, out string error)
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

        error = Word(language, "Ai.setting.err.toggle", "켬/끔(true/false, on/off) 중 하나로 말해야 합니다.");
        return false;
    }

    private static bool ParseNumber(SettingEntry entry, string raw, string language, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        if (raw.Length == 0 || BlankWords.Contains(raw, StringComparer.OrdinalIgnoreCase))
        {
            if (entry.Nullable)
            {
                return true; // 비움 = 자동
            }

            error = Word(language, "Ai.setting.err.empty", "값이 비어 있습니다.") + " " + RangeHint(entry, language);
            return false;
        }

        var match = NumberPattern().Match(ThousandsComma().Replace(raw, string.Empty));
        if (!match.Success || !decimal.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            error = Word(language, "Ai.setting.err.notNumber", "숫자로 읽을 수 없습니다.") + " " + RangeHint(entry, language);
            return false;
        }

        if (match.Groups[2].Success && !UnitMatches(entry, match.Groups[2].Value.Trim()))
        {
            error = (entry.Unit is { } unit
                ? Word(language, "Ai.setting.err.unit", "단위는 {0} 로 말해야 합니다(단위 변환은 하지 않습니다).", UnitName(unit, language))
                : Word(language, "Ai.setting.err.noUnit", "이 항목은 단위 없이 숫자만 씁니다.")) + " " + RangeHint(entry, language);
            return false;
        }

        if (entry.Kind == SettingKind.Integer && number != decimal.Truncate(number))
        {
            error = Word(language, "Ai.setting.err.integer", "정수만 쓸 수 있습니다.") + " " + RangeHint(entry, language);
            return false;
        }

        if ((entry.Min is { } min && number < min) || (entry.Max is { } max && number > max))
        {
            error = Word(language, "Ai.setting.err.range", "범위를 벗어났습니다.") + " " + RangeHint(entry, language);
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

    private static bool ParseChoice(SettingEntry entry, string raw, string language, out object? value, out string error)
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

        error = Word(language, "Ai.setting.err.choice", "다음 중 하나여야 합니다: {0}", string.Join(", ", choices.Select(c => $"{c.Value}({ShowChoice(entry, c.Value, language)})")));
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

    // 글자 값은 글꼴뿐이다. 깔리지 않은 글꼴은 화면이 말없이 다른 글꼴로 대신하므로 「바꿨다」고 답하지 않게 거부한다.
    private static bool ParseFont(SettingEntry entry, string raw, Func<IEnumerable<string>>? installedFonts, string language, out object? value, out string error)
    {
        value = null;
        error = string.Empty;
        if (raw.Length == 0 || BlankWords.Contains(raw, StringComparer.OrdinalIgnoreCase) || (entry.Nullable && IsDefaultFontName(raw)))
        {
            if (entry.Nullable)
            {
                return true; // 비움·「기본」 = 기본값(null)
            }

            error = Word(language, "Ai.setting.err.empty", "값이 비어 있습니다.");
            return false;
        }

        var fonts = (installedFonts?.Invoke() ?? []).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.Ordinal).ToList();
        var key = Squash(raw);
        value = fonts.Find(f => string.Equals(f, raw, StringComparison.OrdinalIgnoreCase))
            ?? fonts.Find(f => key.Length > 0 && Squash(f) == key)
            ?? (OtherFontNames.TryGetValue(key, out var others) ? fonts.Find(f => others.Contains(Squash(f))) : null);
        if (value is not null)
        {
            return true;
        }

        // 관문이 긴 오류 글을 뒤에서 자르므로 글꼴 이름을 맨 뒤에 둔다. 말한 글은 되풀이하지 않는다(무엇이든 될 수 있다).
        var similar = fonts.Select(f => (Name: f, Score: FontSimilarity(Squash(f), key))).Where(f => f.Score >= MinFontSimilarity)
            .OrderByDescending(f => f.Score).ThenBy(f => f.Name, StringComparer.Ordinal).Take(MaxSimilarFonts).Select(f => f.Name).ToList();
        error = Word(language, "Ai.setting.err.fontMissing", "이 PC 의 글꼴 목록에 없는 글꼴입니다.")
            + (entry.Nullable ? " " + Word(language, "Ai.setting.hint.fontDefault", "기본으로 되돌리려면 「기본」(default)이라고 합니다.") : string.Empty)
            + (similar.Count > 0 ? " " + Word(language, "Ai.setting.err.fontSimilar", "비슷한 글꼴: {0}", string.Join(", ", similar)) : string.Empty);
        return false;
    }

    private static double FontSimilarity(string font, string key) =>
        Math.Max(Similarity(font, key), OtherFontNames.TryGetValue(font, out var others) ? others.Max(o => Similarity(o, key)) : 0);

    /// <summary>이어진 두 글자 묶음이 겹치는 정도(0~1, Dice 계수).</summary>
    private static double Similarity(string a, string b)
    {
        var left = Pairs(a);
        var right = Pairs(b);
        return left.Count + right.Count == 0 ? 0 : 2.0 * left.Intersect(right).Count() / (left.Count + right.Count);

        static HashSet<string> Pairs(string text) => [.. Enumerable.Range(0, Math.Max(0, text.Length - 1)).Select(i => text.Substring(i, 2))];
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

    private static string Word(string language, string key, string fallback, params object[] args)
    {
        var text = StringCatalog.Get(language, key) ?? fallback;
        return args.Length == 0 ? text : string.Format(CultureInfo.InvariantCulture, text, args);
    }

    internal static string UnitName(string unit, string language) =>
        UnitNames[unit] is var (korean, key) && key is not null ? Word(language, key, korean) : UnitNames[unit].Korean;

    // 비울 수 있는 항목은 기본으로 되돌리는 말도 알린다(그 말을 모르면 AI 가 숫자로 짐작해 넣는다).
    private static string RangeHint(SettingEntry entry, string language) =>
        (entry.Min is not null && entry.Max is not null ? Word(language, "Ai.setting.hint.range", "허용 범위는 {0} 입니다.", RangeText(entry)) : string.Empty)
        + (entry.Nullable ? " " + Word(language, "Ai.setting.hint.auto", "기본으로 되돌리려면 「자동」(auto)이라고 합니다.") : string.Empty);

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
