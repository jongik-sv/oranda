using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.Localization;
using Oranda.App.Shell;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>설정 등록표(설계 3.4, 4.3): 키·값 왕복·매뉴얼 표·설정 창 범위가 코드와 같고, 말한 글을 값으로 읽는다.</summary>
[Collection("UiLanguage")] // 화면 언어(프로세스 하나)를 바꾸는 시험이 있어 같은 묶음끼리 차례로 돈다
[Oranda.App.Tests.TestSupport.ResetUiLanguage]
public sealed class SettingCatalogTests
{
    public static IEnumerable<object[]> Keys() => SettingCatalog.All.Select(e => new object[] { e.Key });

    // 설정 창의 숫자 칸(SettingsWindow.axaml 의 Value 바인딩)과 등록표 키의 짝.
    private static readonly Dictionary<string, string> AxamlBinding = new()
    {
        ["ui.uiScale"] = "UiScalePercent",
        ["ui.panelFontSize"] = "PanelFontSize",
        ["workspace.autosaveSeconds"] = "AutosaveSeconds",
        ["editor.fontSize"] = "FontSize",
        ["editor.tabSize"] = "TabSize",
        ["execution.plsqlCompileWaitSeconds"] = "PlsqlCompileWaitSeconds",
        ["rollback.maxRowsPerStatement"] = "Rollback.MaxRowsPerStatement",
        ["rollback.retentionDays"] = "Rollback.RetentionDays",
        ["grid.pageSize"] = "PageSize",
        ["grid.memoryLimitMb"] = "MemoryLimitMb",
        ["grid.initialLobFetchSize"] = "LobFetchSize",
        ["grid.fontSize"] = "GridFontSize",
        ["grid.flashbackTrackDays"] = "FlashbackTrackDays",
        ["history.maxEntries"] = "HistoryMaxEntries",
        ["history.maxAgeDays"] = "HistoryMaxAgeDays",
        ["metadataCache.retentionDays"] = "CacheRetentionDays",
        ["metadataCache.objectListMaxAgeDays"] = "ObjectListMaxAgeDays",
    };

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Oranda.sln")) && !File.Exists(Path.Combine(dir.FullName, "Oranda.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static SettingEntry Entry(string key) => SettingCatalog.Find(key) ?? throw new InvalidOperationException(key);

    private static Dictionary<string, string> Flatten(AppSettings s)
    {
        var map = new Dictionary<string, string>();
        Walk(JsonSerializer.SerializeToNode(s, OrandaJsonContext.Default.AppSettings), string.Empty, map);
        return map;

        static void Walk(JsonNode? node, string path, Dictionary<string, string> into)
        {
            if (node is JsonObject obj)
            {
                foreach (var (name, child) in obj)
                {
                    Walk(child, path.Length == 0 ? name : path + "." + name, into);
                }
            }
            else
            {
                into[path] = node?.ToJsonString() ?? "null";
            }
        }
    }

    private static object? OtherValue(SettingEntry e, object? current) => e.Kind switch
    {
        SettingKind.Toggle => !(bool)current!,
        SettingKind.Integer => Convert.ToInt32(current, CultureInfo.InvariantCulture) == (int)e.Min! ? (int)e.Max! : (int)e.Min!,
        SettingKind.Number => current is double d && d == (double)e.Min! ? (double)e.Max! : (double)e.Min!,
        SettingKind.Choice => e.Choices!.First(c => c.Value != (string)current!).Value,
        _ => "Alt Font",
    };

    [Fact]
    public void Keys_are_unique_and_the_window_only_groups_are_absent()
    {
        var keys = SettingCatalog.All.Select(e => e.Key).ToList();
        Assert.Equal(keys.Count, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(keys.Count, SettingCatalog.All.Select(e => e.Label).Distinct().Count());
        Assert.DoesNotContain(keys, k => k.StartsWith("ai.", StringComparison.Ordinal)
            || k.StartsWith("features.", StringComparison.Ordinal)
            || k.StartsWith("drivers.", StringComparison.Ordinal)
            || k.StartsWith("tableLayout.", StringComparison.Ordinal));
        Assert.DoesNotContain("update.feedUrl", keys);
        Assert.DoesNotContain("update.pinnedVersion", keys);
        Assert.DoesNotContain("formatterProfileId", keys);
        Assert.Null(SettingCatalog.Find("ai.driver"));
        Assert.Same(SettingCatalog.All[0], SettingCatalog.Find(SettingCatalog.All[0].Key.ToUpperInvariant()));
    }

    [Fact]
    public void Grades_follow_design_3_4()
    {
        var confirm = SettingCatalog.All.Where(e => e.Grade == SettingGrade.Confirm).Select(e => e.Key).Order().ToList();
        string[] expected =
        [
            "history.enabled", "history.saveBindValues", "history.maxEntries", "history.maxAgeDays", "grid.codeLookupOnProduction",
            "rollback.recordPoint", "rollback.scriptOnProduction", "rollback.maxRowsPerStatement", "rollback.retentionDays",
            "rollback.warnRowCountMismatch",
        ];
        Assert.Equal(expected.Order().ToList(), confirm);
        Assert.Equal(5, SettingCatalog.All.Count(e => e.Key.StartsWith("rollback.", StringComparison.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void Set_of_Get_keeps_settings_and_another_value_changes_only_that_key(string key)
    {
        var e = Entry(key);
        var s = new AppSettings();
        Assert.Equal(Flatten(s), Flatten(e.Set(s, e.Get(s))));

        var other = OtherValue(e, e.Get(s));
        var changed = e.Set(s, other);
        var before = Flatten(s);
        var after = Flatten(changed);
        var diff = before.Keys.Union(after.Keys)
            .Where(k => !before.TryGetValue(k, out var a) || !after.TryGetValue(k, out var b) || a != b)
            .ToList();
        Assert.Equal([e.Key], diff);
        Assert.Equal(Show(e, other), Show(e, e.Get(changed)));
    }

    private static string Show(SettingEntry e, object? v) => SettingValueParser.Show(e, v);

    [Theory]
    [MemberData(nameof(Keys))]
    public void Entry_is_described_in_both_languages(string key)
    {
        var e = Entry(key);
        Assert.InRange(e.Words.Count, 2, 5);
        Assert.All(e.Words, w => Assert.False(string.IsNullOrWhiteSpace(w)));
        Assert.False(string.IsNullOrEmpty(e.LabelKey));
        Assert.False(string.IsNullOrEmpty(e.TabKey));
        Assert.StartsWith(e.Label, StringCatalog.Get("ko", e.LabelKey!));
        Assert.Equal(e.Tab, StringCatalog.Get("ko", e.TabKey!));
        Assert.False(string.IsNullOrWhiteSpace(StringCatalog.Get("en", e.LabelKey!)));
        Assert.False(string.IsNullOrWhiteSpace(StringCatalog.Get("en", e.TabKey!)));
        Assert.Equal("settings/options", e.Page);
        Assert.Equal(e.Tab, e.Section);
        if (e.Kind == SettingKind.Choice)
        {
            Assert.True(e.Choices!.Count >= 2);
            Assert.All(e.Choices, c =>
            {
                Assert.NotEmpty(c.Words);
                Assert.StartsWith(c.Label, StringCatalog.Get("ko", c.LabelKey!));
                Assert.False(string.IsNullOrWhiteSpace(StringCatalog.Get("en", c.LabelKey!)));
            });
        }

        if (e.Kind is SettingKind.Integer or SettingKind.Number)
        {
            Assert.NotNull(e.Min);
            Assert.NotNull(e.Max);
        }
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public void Manual_table_has_a_row_for_the_label_with_range_and_default(string key)
    {
        var e = Entry(key);
        var row = ManualRow(e);
        Assert.True(row is not null, $"options.md 「{e.Tab}」 절의 표에 「{e.Label}」 줄이 없다.");
        if (e.Kind is not (SettingKind.Integer or SettingKind.Number))
        {
            return;
        }

        var numbers = Regex.Matches(Regex.Replace(row!, @"(?<=\d),(?=\d{3})", string.Empty), @"\d+(?:\.\d+)?")
            .Select(m => decimal.Parse(m.Value, CultureInfo.InvariantCulture))
            .ToHashSet();
        Assert.Contains(e.Min!.Value, numbers);
        Assert.Contains(e.Max!.Value, numbers);
        if (e.Get(new AppSettings()) is { } initial)
        {
            Assert.Contains(Convert.ToDecimal(initial, CultureInfo.InvariantCulture), numbers);
        }
    }

    private static string? ManualRow(SettingEntry e)
    {
        var lines = File.ReadAllLines(Path.Combine(RepoRoot(), "site", "src", "content", "docs", "settings", "options.md"));
        var start = Array.FindIndex(lines, l => l.Trim() == "### " + e.Tab);
        Assert.True(start >= 0, $"options.md 에 「### {e.Tab}」 절이 없다.");
        var rows = new List<string>();
        for (var i = start + 1; i < lines.Length && !lines[i].StartsWith("##", StringComparison.Ordinal); i++)
        {
            if (lines[i].StartsWith('|') && !Regex.IsMatch(lines[i], @"^\|[\s\-|]+\|?$"))
            {
                rows.Add(lines[i]);
            }
        }

        return rows.FirstOrDefault(r => r.Split('|').ElementAtOrDefault(1)?.Contains(e.Label, StringComparison.Ordinal) == true)
            ?? rows.FirstOrDefault(r => r.Contains(e.Label, StringComparison.Ordinal));
    }

    [Fact]
    public void Numeric_ranges_equal_the_settings_window()
    {
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Oranda.App", "Shell", "Settings", "SettingsWindow.axaml"));
        var boxes = new Dictionary<string, (decimal Min, decimal Max)>();
        foreach (Match m in Regex.Matches(xaml, @"<NumericUpDown\b([^>]*)>", RegexOptions.Singleline))
        {
            var a = m.Groups[1].Value;
            var value = Regex.Match(a, @"\bValue=""\{Binding ([^}]+)\}""");
            var min = Regex.Match(a, @"\bMinimum=""([^""]+)""");
            var max = Regex.Match(a, @"\bMaximum=""([^""]+)""");
            Assert.True(value.Success && min.Success && max.Success, "숫자 칸의 Value·Minimum·Maximum 을 읽을 수 없다: " + a);
            boxes[value.Groups[1].Value] = (decimal.Parse(min.Groups[1].Value, CultureInfo.InvariantCulture), decimal.Parse(max.Groups[1].Value, CultureInfo.InvariantCulture));
        }

        var numeric = SettingCatalog.All.Where(e => e.Kind is SettingKind.Integer or SettingKind.Number).Select(e => e.Key).Order().ToList();
        Assert.Equal(AxamlBinding.Keys.Order().ToList(), numeric);
        // 모니터 새로 고침 칸은 앱이 값을 읽지 않아 등록표에서 뺐다(Settings_nothing_reads_are_not_listed).
        Assert.Equal(AxamlBinding.Values.Order().ToList(), boxes.Keys.Where(b => b != "MonitorRefreshSeconds").Order().ToList());
        foreach (var (key, binding) in AxamlBinding)
        {
            var e = Entry(key);
            Assert.Equal(boxes[binding], (e.Min!.Value, e.Max!.Value));
        }
    }

    [Theory]
    [InlineData("editor.fontSize", "14", 14.0)]
    [InlineData("editor.fontSize", "13.5", 13.5)]
    [InlineData("ui.uiScale", "150%", 150)]
    [InlineData("grid.pageSize", "100,000", 100000)]
    [InlineData("workspace.autosaveSeconds", "5초", 5)]
    [InlineData("execution.plsqlCompileWaitSeconds", "0", 0)]
    public void Numbers_are_read_with_units_and_thousands_commas(string key, string text, object expected)
    {
        Assert.True(SettingValueParser.TryParse(Entry(key), text, out var value, out var error), error);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("editor.fontSize", "33", "8~32")]
    [InlineData("editor.fontSize", "7", "8~32")]
    [InlineData("ui.uiScale", "79", "80~250")]
    [InlineData("grid.flashbackTrackDays", "0", "0.01~365")]
    [InlineData("rollback.maxRowsPerStatement", "1000001", "1~1000000")]
    public void Out_of_range_is_not_clamped_and_the_error_names_the_range(string key, string text, string range)
    {
        Assert.False(SettingValueParser.TryParse(Entry(key), text, out var value, out var error, language: "ko"));
        Assert.Null(value);
        Assert.Contains(range, error);
    }

    [Theory]
    [InlineData("editor.tabSize", "4.5")]
    [InlineData("editor.tabSize", "많이")]
    [InlineData("editor.tabSize", "")]
    [InlineData("ui.uiScale", "자동")]
    public void Unreadable_or_blank_numbers_are_errors_unless_blank_means_something(string key, string text)
    {
        Assert.False(SettingValueParser.TryParse(Entry(key), text, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Theory]
    [InlineData("ui.panelFontSize", "자동")]
    [InlineData("ui.panelFontSize", "")]
    [InlineData("editor.fontFamily", "기본")]
    [InlineData("editor.fontFamily", "")]
    [InlineData("grid.fontFamily", "default")]
    public void Blank_or_default_means_null_where_null_is_meaningful(string key, string text)
    {
        Assert.True(SettingValueParser.TryParse(Entry(key), text, out var value, out var error), error);
        Assert.Null(value);
    }

    private static readonly string[] Fonts = ["Alt Sans", "Cascadia Code", "Cascadia Mono", "Consolas", "D2 Coding Nerd", "D2Coding", "JetBrains Mono", "Noto Sans Mono", "Roboto Mono", "SF Mono", "Ubuntu Mono"];

    [Theory]
    [InlineData("d2coding", "D2Coding")]
    [InlineData(" D2 Coding ", "D2Coding")]
    [InlineData("JETBRAINSMONO", "JetBrains Mono")]
    [InlineData("jetbrains  mono", "JetBrains Mono")]
    public void A_font_is_found_without_case_and_spaces_and_stored_by_its_installed_name(string text, string installed)
    {
        foreach (var key in new[] { "editor.fontFamily", "grid.fontFamily" })
        {
            Assert.True(SettingValueParser.TryParse(Entry(key), text, out var value, out var error, () => Fonts), error);
            Assert.Equal(installed, value);
        }

        Assert.Equal(installed, Entry("editor.fontFamily").Set(new AppSettings(), installed).Editor.FontFamily);
    }

    [Theory]
    [InlineData("D2Coding", "D2Coding")]
    [InlineData("d2 coding", "D2 Coding")]
    public void When_two_fonts_differ_only_by_spaces_the_closer_spelling_wins(string text, string installed)
    {
        Assert.True(SettingValueParser.TryParse(Entry("editor.fontFamily"), text, out var value, out _, () => ["D2 Coding", "D2Coding"]));
        Assert.Equal(installed, value);
    }

    [Theory]
    [InlineData("맑은 고딕", "Malgun Gothic")]
    [InlineData("굴림", "Gulim")]
    [InlineData("굴림체", "GulimChe")]
    [InlineData("돋움", "Dotum")]
    [InlineData("돋움체", "DotumChe")]
    [InlineData("바탕", "Batang")]
    [InlineData("바탕체", "BatangChe")]
    [InlineData("궁서", "Gungsuh")]
    [InlineData("궁서체", "GungsuhChe")]
    [InlineData("나눔고딕", "NanumGothic")]
    [InlineData("나눔고딕코딩", "NanumGothicCoding")]
    [InlineData("나눔명조", "NanumMyeongjo")]
    public void A_korean_font_is_found_by_either_name_and_stored_by_the_name_in_the_list(string korean, string english)
    {
        string[] others = ["Arial", "Consolas", "돋움 다른 글꼴", "Gulim Other"];
        foreach (var said in new[] { korean, english, " " + korean.Replace(" ", string.Empty, StringComparison.Ordinal), english.ToLowerInvariant() })
        {
            foreach (var listed in new[] { korean, english })
            {
                Assert.True(SettingValueParser.TryParse(Entry("editor.fontFamily"), said, out var value, out var error, () => [.. others, listed]), said + " / " + listed + ": " + error);
                Assert.Equal(listed, value);
            }
        }
    }

    [Theory]
    [InlineData("궁서", "GungSeo")]
    [InlineData("궁서체", "GungSeoChe")]
    [InlineData("Gungsuh", "GungSeo")]
    [InlineData("gungseo", "궁서")]
    [InlineData("GungSeo", "Gungsuh")]
    public void A_font_with_two_english_names_is_found_by_any_of_them(string said, string listed)
    {
        Assert.True(SettingValueParser.TryParse(Entry("editor.fontFamily"), said, out var value, out var error, () => ["Arial", listed]), error);
        Assert.Equal(listed, value);
    }

    [Theory]
    [InlineData("editor.lintEnabled", "글쎄")]
    [InlineData("editor.fontSize", "")]
    [InlineData("editor.fontSize", "abc")]
    [InlineData("editor.fontSize", "14초")]
    [InlineData("editor.fontSize", "1.5pt 5")]
    [InlineData("editor.fontSize", "99")]
    [InlineData("editor.tabSize", "2.5")]
    [InlineData("editor.tabSize", "99")]
    [InlineData("ui.uiScale", "150pt")]
    [InlineData("ui.theme", "보라색")]
    [InlineData("ui.panelFontSize", "99")]
    [InlineData("editor.fontFamily", "없는글꼴")]
    [InlineData("grid.fontFamily", "없는글꼴")]
    public void The_parse_errors_are_in_the_asked_language(string key, string text)
    {
        Assert.False(SettingValueParser.TryParse(Entry(key), text, out _, out var ko, () => ["Arial"], "ko"));
        Assert.False(SettingValueParser.TryParse(Entry(key), text, out _, out var en, () => ["Arial"], "en"));
        Assert.Matches("[가-힣]", ko);
        Assert.DoesNotMatch("[가-힣]", en);
    }

    [Fact]
    public void The_screen_language_is_the_default_for_the_parse_errors()
    {
        var before = LiteralTranslator.Language;
        try
        {
            LiteralTranslator.Install(new ShellText(language: "en"));
            Assert.False(SettingValueParser.TryParse(Entry("editor.tabSize"), "99", out _, out var en));
            LiteralTranslator.Install(new ShellText(language: "ko"));
            Assert.False(SettingValueParser.TryParse(Entry("editor.tabSize"), "99", out _, out var ko));
            Assert.Equal("Out of range. The allowed range is 1~16.", en);
            Assert.Equal("범위를 벗어났습니다. 허용 범위는 1~16 입니다.", ko);
        }
        finally
        {
            LiteralTranslator.Install(new ShellText(language: before));
        }
    }

    [Fact]
    public void The_english_choice_error_names_the_english_labels_and_the_unit_error_names_the_english_unit()
    {
        Assert.False(SettingValueParser.TryParse(Entry("ui.theme"), "x", out _, out var theme, language: "en"));
        Assert.Equal("Must be one of: system(Follow OS setting), light(Light), dark(Dark)", theme);
        Assert.False(SettingValueParser.TryParse(Entry("workspace.autosaveSeconds"), "5일", out _, out var unit, language: "en"));
        Assert.StartsWith("Use seconds as the unit", unit, StringComparison.Ordinal);
    }

    [Fact]
    public void The_font_error_keeps_the_font_names_last_in_both_languages()
    {
        foreach (var language in new[] { "ko", "en" })
        {
            Assert.False(SettingValueParser.TryParse(Entry("editor.fontFamily"), "Consolaz", out _, out var error, () => ["Consolas", "Consolas Bold"], language));
            Assert.EndsWith("Consolas, Consolas Bold", error, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void When_the_list_has_both_names_the_one_that_was_said_wins()
    {
        Assert.True(SettingValueParser.TryParse(Entry("grid.fontFamily"), "맑은고딕", out var value, out _, () => ["Malgun Gothic", "맑은 고딕"]));
        Assert.Equal("맑은 고딕", value);
    }

    [Fact]
    public void Similar_fonts_are_found_by_either_name_too()
    {
        Assert.False(SettingValueParser.TryParse(Entry("editor.fontFamily"), "나눔코딩고딕", out _, out var error, () => ["Arial", "NanumGothicCoding"], "ko"));
        Assert.EndsWith("비슷한 글꼴: NanumGothicCoding", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_font_that_is_not_installed_is_refused_with_up_to_five_similar_ones_and_without_the_text_that_was_said()
    {
        Assert.False(SettingValueParser.TryParse(Entry("grid.fontFamily"), "Hack Mono Zq", out var value, out var error, () => Fonts, "ko"));

        Assert.Null(value);
        Assert.Contains("이 PC 의 글꼴 목록에 없는 글꼴입니다", error, StringComparison.Ordinal);
        Assert.Contains("「기본」(default)", error, StringComparison.Ordinal);
        Assert.Equal(5, Fonts.Count(f => error.Contains(f, StringComparison.Ordinal)));
        Assert.Contains("SF Mono", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Consolas", error, StringComparison.Ordinal);
        Assert.DoesNotContain("Hack", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_most_similar_font_comes_first()
    {
        Assert.False(SettingValueParser.TryParse(Entry("editor.fontFamily"), "cascadia", out _, out var error, () => Fonts, "ko"));

        Assert.EndsWith("비슷한 글꼴: Cascadia Code, Cascadia Mono", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_similar_font_the_refusal_names_none()
    {
        Assert.False(SettingValueParser.TryParse(Entry("editor.fontFamily"), "맑은 고딕", out _, out var error, () => Fonts, "ko"));

        Assert.Contains("글꼴 목록에 없는 글꼴입니다", error, StringComparison.Ordinal);
        Assert.DoesNotContain("비슷한 글꼴", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_font_is_never_accepted_unseen_and_the_default_words_do_not_need_the_list()
    {
        Assert.False(SettingValueParser.TryParse(Entry("editor.fontFamily"), "D2Coding", out _, out _)); // 목록을 주지 않았다
        Assert.True(SettingValueParser.TryParse(Entry("editor.fontFamily"), "기본", out var value, out _, () => throw new InvalidOperationException()));
        Assert.Null(value);
    }

    [Theory]
    [InlineData("어둡게", Theme.Dark)]
    [InlineData("dark", Theme.Dark)]
    [InlineData("Dark", Theme.Dark)]
    [InlineData("다크 모드", Theme.Dark)]
    [InlineData("밝게", Theme.Light)]
    [InlineData("OS 설정 따르기", Theme.System)]
    public void Theme_words_become_the_theme(string text, Theme expected)
    {
        var e = Entry("ui.theme");
        Assert.True(SettingValueParser.TryParse(e, text, out var value, out var error), error);
        Assert.Equal(expected, e.Set(new AppSettings { Ui = new UiSettings { Theme = expected == Theme.Dark ? Theme.Light : Theme.Dark } }, value).Ui.Theme);
    }

    [Fact]
    public void Unknown_choice_lists_the_choices()
    {
        Assert.False(SettingValueParser.TryParse(Entry("ui.theme"), "보라색", out _, out var error, language: "ko"));
        Assert.Contains("dark", error);
        Assert.Contains("light", error);
        Assert.False(SettingValueParser.TryParse(Entry("ui.language"), "fr", out _, out _));
        Assert.True(SettingValueParser.TryParse(Entry("ui.language"), "영어", out var lang, out _));
        Assert.Equal("en", lang);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("On", true)]
    [InlineData("켬", true)]
    [InlineData("켜", true)]
    [InlineData("켜기", true)]
    [InlineData("켜줘", true)]
    [InlineData("false", false)]
    [InlineData("OFF", false)]
    [InlineData("끔", false)]
    [InlineData("꺼", false)]
    [InlineData("끄기", false)]
    [InlineData("꺼 주세요", false)]
    public void Toggle_words(string text, bool expected)
    {
        Assert.True(SettingValueParser.TryParse(Entry("editor.lintEnabled"), text, out var value, out var error), error);
        Assert.Equal(expected, value);
    }

    [Fact]
    public void Unclear_toggle_is_an_error()
    {
        Assert.False(SettingValueParser.TryParse(Entry("editor.lintEnabled"), "글쎄", out var value, out var error));
        Assert.Null(value);
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Every_unit_name_an_error_shows_is_accepted_by_its_own_setting_in_both_languages()
    {
        foreach (var entry in SettingCatalog.All.Where(e => e.Unit is not null))
        {
            foreach (var language in new[] { "ko", "en" })
            {
                var name = SettingValueParser.UnitName(entry.Unit!, language);
                Assert.True(SettingValueParser.TryParse(entry, $"{SettingValueParser.RangeText(entry).Split('~')[0]} {name}", out _, out var error, language: language), $"{entry.Key} {language} '{name}': {error}");
                Assert.True(SettingValueParser.TryParse(entry, $"{SettingValueParser.RangeText(entry).Split('~')[0]}{name}", out _, out error, language: language), $"{entry.Key} {language} '{name}' (붙여 씀): {error}");

                // 단위가 틀린 글의 오류가 보이는 이름은 바로 그 이름이다.
                Assert.False(SettingValueParser.TryParse(entry, "1 zzz", out _, out error, language: language));
                Assert.Contains(name, error, StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData("editor.lintEnabled", "멈추세요", false)]
    [InlineData("editor.lintEnabled", "멈추십시오", false)]
    [InlineData("editor.lintEnabled", "꺼 주십시오", false)]
    [InlineData("editor.lintEnabled", "켜 주십시오", true)]
    public void More_polite_endings_work_for_toggles(string key, string text, bool expected)
    {
        Assert.True(SettingValueParser.TryParse(Entry(key), text, out var value, out var error), error);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("끄지 마")]
    [InlineData("끄지 마세요")]
    [InlineData("멈추지 마")]
    [InlineData("멈추지 마세요")]
    [InlineData("켜지 마")]
    [InlineData("켜지 마십시오")]
    public void A_negated_request_is_not_read_as_on_or_off(string text)
    {
        Assert.False(SettingValueParser.TryParse(Entry("editor.lintEnabled"), text, out _, out _));
    }

    [Fact]
    public void Setting_the_value_that_is_shown_keeps_a_hand_edited_scale()
    {
        var e = Entry("ui.uiScale");
        var edited = new AppSettings { Ui = new AppSettings().Ui with { UiScale = 1.255 } };
        Assert.Equal(1.255, e.Set(edited, e.Get(edited)).Ui.UiScale);
    }

    [Theory]
    [InlineData("editor.fontSize")]
    [InlineData("grid.fontSize")]
    [InlineData("grid.flashbackTrackDays")]
    [InlineData("editor.tabSize")]
    [InlineData("history.maxEntries")]
    public void A_number_setter_that_cannot_be_empty_refuses_null_without_a_null_reference(string key)
    {
        Assert.Throws<ArgumentNullException>(() => Entry(key).Set(new AppSettings(), null));
    }

    [Fact]
    public void Ui_scale_is_a_percentage_and_stored_as_a_factor()
    {
        var e = Entry("ui.uiScale");
        Assert.Equal(100, e.Get(new AppSettings()));
        var s = e.Set(new AppSettings(), 125);
        Assert.Equal(1.25, s.Ui.UiScale, 6);
        Assert.Equal(125, e.Get(s));
    }

    [Fact]
    public void Show_formats_values_in_the_card_language()
    {
        Assert.Equal("켬", SettingValueParser.Show(Entry("editor.lintEnabled"), true));
        Assert.Equal("끔", SettingValueParser.Show(Entry("editor.lintEnabled"), false));
        Assert.Equal("On", SettingValueParser.Show(Entry("editor.lintEnabled"), true, "en"));
        Assert.Equal("13", SettingValueParser.Show(Entry("editor.fontSize"), 13.0));
        Assert.Equal("1.5", SettingValueParser.Show(Entry("grid.flashbackTrackDays"), 1.5));
        Assert.Equal("100", SettingValueParser.Show(Entry("ui.uiScale"), 100));
        Assert.Equal("어둡게", SettingValueParser.Show(Entry("ui.theme"), "dark"));
        Assert.Equal("Dark", SettingValueParser.Show(Entry("ui.theme"), "dark", "en"));
        Assert.Equal("자동", SettingValueParser.Show(Entry("ui.panelFontSize"), null));
        Assert.Equal("기본", SettingValueParser.Show(Entry("editor.fontFamily"), null));
        Assert.Equal("Auto", SettingValueParser.Show(Entry("ui.panelFontSize"), null, "en"));
        Assert.Equal("D2Coding", SettingValueParser.Show(Entry("editor.fontFamily"), "D2Coding"));
    }

    // 앱이 저장만 하고 읽지 않는 설정. 채팅이 바꾸면 바뀐 척만 하게 되므로, 앱이 읽도록 이어 놓기 전에는 등록표에 넣지 않는다.
    // 이어 놓은 뒤에 넣을 때 이 목록에서 뺀다. (실행 기본값 넷은 ExecutionState 로 복사되지 않고, 모니터 새로 고침은 모니터가 5초로 시작한다.)
    [Theory]
    [InlineData("execution.autoCommit")]
    [InlineData("execution.dbmsOutput")]
    [InlineData("execution.scriptErrorMode")]
    [InlineData("execution.splitOnBlankLine")]
    [InlineData("monitor.refreshSeconds")]
    [InlineData("rollback.suggestBackupBeforeDataLossDdl")]
    public void Settings_nothing_reads_are_not_listed(string key)
    {
        Assert.Null(SettingCatalog.Find(key));
    }

    [Fact]
    public void Applies_note_is_set_where_the_value_is_not_used_at_once()
    {
        var expected = new Dictionary<string, string>
        {
            ["workspace.restoreOnStartup"] = "restart",
            ["workspace.autosaveSeconds"] = "restart",
            ["workspace.sessionPerWorkspace"] = "next",
            ["editor.lintEnabled"] = "edit",
            ["execution.gatherPlanStatisticsHint"] = "next",
            ["grid.pageSize"] = "next",
            ["grid.memoryLimitMb"] = "next",
            ["grid.initialLobFetchSize"] = "next",
            ["grid.codeLookupEnabled"] = "next",
            ["grid.codeLookupOnProduction"] = "next",
            ["history.maxEntries"] = "prune",
            ["history.maxAgeDays"] = "prune",
            ["rollback.retentionDays"] = "prune",
        };
        var actual = SettingCatalog.All.Where(e => e.AppliesKey is not null).ToDictionary(e => e.Key, e => e.AppliesKey!["Ai.setting.applies.".Length..]);
        Assert.Equal(expected.OrderBy(p => p.Key), actual.OrderBy(p => p.Key));
        foreach (var e in SettingCatalog.All.Where(e => e.AppliesKey is not null))
        {
            Assert.False(string.IsNullOrWhiteSpace(StringCatalog.Get("ko", e.AppliesKey!)));
            Assert.False(string.IsNullOrWhiteSpace(StringCatalog.Get("en", e.AppliesKey!)));
        }
    }

    [Fact]
    public void Lower_warning_is_set_only_where_lowering_deletes_records()
    {
        var withWarning = SettingCatalog.All.Where(e => e.LowerWarningKey is not null).Select(e => e.Key).Order().ToList();
        Assert.Equal(["history.maxAgeDays", "history.maxEntries", "rollback.retentionDays"], withWarning);
        foreach (var e in SettingCatalog.All.Where(e => e.LowerWarningKey is not null))
        {
            Assert.False(string.IsNullOrWhiteSpace(StringCatalog.Get("ko", e.LowerWarningKey!)));
            Assert.False(string.IsNullOrWhiteSpace(StringCatalog.Get("en", e.LowerWarningKey!)));
        }
    }

    [Theory]
    [InlineData("execution.plsqlCompileWaitSeconds", "1시간")]
    [InlineData("execution.plsqlCompileWaitSeconds", "5일")]
    [InlineData("grid.initialLobFetchSize", "1MB")]
    [InlineData("grid.memoryLimitMb", "100바이트")]
    [InlineData("ui.uiScale", "150pt")]
    [InlineData("editor.fontSize", "14초")]
    [InlineData("editor.fontSize", "80%")]
    [InlineData("grid.fontSize", "80 퍼센트")]
    [InlineData("editor.tabSize", "4일")]
    [InlineData("grid.pageSize", "500개")]
    [InlineData("history.maxEntries", "500행")]
    public void A_unit_other_than_the_entrys_own_is_an_error_naming_unit_and_range(string key, string text)
    {
        var e = Entry(key);
        Assert.False(SettingValueParser.TryParse(e, text, out var value, out var error, language: "ko"));
        Assert.Null(value);
        Assert.Contains(SettingValueParser.RangeText(e), error);
        Assert.Contains("단위", error);
    }

    [Theory]
    [InlineData("execution.plsqlCompileWaitSeconds", "30 sec", 30)]
    [InlineData("execution.plsqlCompileWaitSeconds", "30s", 30)]
    [InlineData("execution.plsqlCompileWaitSeconds", "30초", 30)]
    [InlineData("history.maxAgeDays", "30 days", 30)]
    [InlineData("history.maxAgeDays", "30일", 30)]
    [InlineData("ui.uiScale", "150 퍼센트", 150)]
    [InlineData("grid.memoryLimitMb", "512 메가", 512)]
    [InlineData("grid.memoryLimitMb", "512MB", 512)]
    [InlineData("grid.initialLobFetchSize", "4000 bytes", 4000)]
    [InlineData("grid.pageSize", "500 rows", 500)]
    [InlineData("history.maxEntries", "1000개", 1000)]
    [InlineData("editor.tabSize", "2칸", 2)]
    [InlineData("editor.fontSize", "14 포인트", 14.0)]
    [InlineData("grid.fontSize", "14pt", 14.0)]
    [InlineData("workspace.autosaveSeconds", "5", 5)]
    public void The_entrys_own_unit_is_accepted_in_either_language_without_conversion(string key, string text, object expected)
    {
        Assert.True(SettingValueParser.TryParse(Entry(key), text, out var value, out var error), error);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("editor.lintEnabled", "끄세요", false)]
    [InlineData("editor.lintEnabled", "끄십시오", false)]
    [InlineData("editor.lintEnabled", "켜십시오", true)]
    [InlineData("editor.lintEnabled", "멈춰줘", false)]
    [InlineData("editor.lintEnabled", "멈춰 주세요", false)]
    [InlineData("editor.lintEnabled", "꺼줘", false)]
    [InlineData("editor.lintEnabled", "켜세요", true)]
    [InlineData("editor.lintEnabled", "켜줘", true)]
    [InlineData("editor.lintEnabled", "켜 주세요", true)]
    public void Polite_endings_work_for_toggles(string key, string text, bool expected)
    {
        Assert.True(SettingValueParser.TryParse(Entry(key), text, out var value, out var error), error);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("grid.flashbackTrackRange", "전체 해줘", "all")]
    [InlineData("grid.flashbackTrackRange", "전체 해주세요", "all")]
    [InlineData("grid.flashbackTrackRange", "최근으로 바꿔줘", "recent")]
    [InlineData("ui.theme", "어둡게 해줘", "dark")]
    [InlineData("ui.theme", "어둡게 해주세요", "dark")]
    [InlineData("ui.theme", "밝게 바꿔줘", "light")]
    [InlineData("ui.language", "영어로 해줘", "en")]
    [InlineData("ui.language", "한국어로 바꿔줘", "ko")]
    public void Polite_endings_work_for_choices(string key, string text, string expected)
    {
        Assert.True(SettingValueParser.TryParse(Entry(key), text, out var value, out var error), error);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("editor.fontFamily", "기본 고정폭 글꼴")]
    [InlineData("editor.fontFamily", "(기본 고정폭 글꼴)")]
    [InlineData("editor.fontFamily", "(Default monospace font)")]
    [InlineData("editor.fontFamily", "Default monospace font")]
    [InlineData("grid.fontFamily", "기본 고정폭 글꼴")]
    public void The_settings_windows_default_font_choice_means_null(string key, string text)
    {
        Assert.True(SettingValueParser.TryParse(Entry(key), text, out var value, out var error), error);
        Assert.Null(value);
    }
}
