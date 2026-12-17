using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Oranda.App.Features.ResultGrid;
using Oranda.App.Shell.Settings;
using Oranda.Core.Events;
using CoreTheme = Oranda.Core.Settings.Theme;

namespace Oranda.App.Shell.Appearance;

/// <summary>
/// 설정 → 화면 반영(ui-shell.md 6장, 5장): 밝게/어둡게/OS 따르기를 재시작 없이 바꾸고,
/// 에디터 글꼴·크기를 앱 리소스(<see cref="EditorFontFamilyKey"/>, <see cref="EditorFontSizeKey"/>)로 내보낸다.
/// 에디터·그리드·출력 View 는 이 리소스를 <c>DynamicResource</c> 로 쓴다.
/// </summary>
public sealed class ThemeService : IDisposable
{
    public const string EditorFontFamilyKey = "OrandaEditorFontFamily";

    public const string EditorFontSizeKey = "OrandaEditorFontSize";

    /// <summary>편집기 들여쓰기 칸 수(int). 편집기 View 가 옵션으로 옮긴다(AvaloniaEdit 옵션은 스타일 속성이 아니다).</summary>
    public const string EditorTabSizeKey = "OrandaEditorTabSize";

    /// <summary>탭 머리글 글자 크기 키(Fluent 탭 템플릿이 읽는다). 기본 글자 크기보다 0.5 작게 쓴다.</summary>
    public const string TabHeaderFontSizeKey = "TabItemHeaderFontSize";

    public const string GridFontFamilyKey = "OrandaGridFontFamily";

    public const string GridFontSizeKey = "OrandaGridFontSize";

    /// <summary>표 머리글·행 번호 글자 크기 키. 표 글자(<see cref="GridFontSizeKey"/>)와 같은 비율로 움직인다.</summary>
    public const string GridSmallFontSizeKey = "OrandaGridFontSizeSmall";

    /// <summary>분할 칸 머리 줄 높이 키(펼친 SQL 과 원문 칸이 같은 값을 써서 한 줄로 맞는다).</summary>
    public const string PaneHeaderHeightKey = "OrandaPaneHeaderHeight";

    /// <summary>Dock 테마의 도구 창 제목 글자 크기 키(테마 기본값은 12 로 고정).</summary>
    public const string DockFontSizeKey = "DockFontSizeNormal";

    /// <summary>Fluent 테마의 창·입력칸·단추·메뉴 글자 크기 키(테마 기본값은 14 로 고정). 창마다 글자 크기를 적지 않아도 대화상자가 함께 커진다.</summary>
    public const string ControlFontSizeKey = "ControlContentThemeFontSize";

    /// <summary>Fluent 테마의 도움말 풍선 글자 크기 키(테마 기본값은 12 로 고정).</summary>
    public const string ToolTipFontSizeKey = "ToolTipContentThemeFontSize";

    public const string UiFontSizeBaseKey = "OrandaFontSizeBase";

    public const string UiFontSizeSmallKey = "OrandaFontSizeSmall";

    public const double BaseUiFontSize = 14;

    public const double SmallUiFontSize = 12;

    /// <summary>비율 100 % 에서 분할 칸 머리 줄 높이(DIP). 글자가 작아져도 단추가 들어가게 이보다 낮아지지 않는다.</summary>
    public const double PaneHeaderHeight = 30;

    // 표 머리글 12 : 표 글자 13(기본값).
    private const double GridSmallRatio = 12.0 / 13.0;

    public const double MinUiScale = 0.8;

    public const double MaxUiScale = 2.5;

    /// <summary>고대비 변형: 어두운 테마를 바탕으로 앱 색을 흰색·원색 위주로 바꾼다(7.5 접근성).</summary>
    public static readonly ThemeVariant HighContrastVariant = new("HighContrast", ThemeVariant.Dark);

    /// <summary>한글 대체 글꼴을 뒤에 단 UI 글꼴 목록.</summary>
    public const string UiFontFallback = "Inter, Malgun Gothic, Apple SD Gothic Neo";

    private readonly SettingsService _settings;
    private readonly IDisposable _subscription;

    public ThemeService(SettingsService settings, IEventBus events)
    {
        _settings = settings;
        _subscription = events.Subscribe<SettingsChanged>(this, OnSettingsChanged);
        ResultGridControl.FontSizeSaver = size => settings.SetGridFontSizeAsync(size);
    }

    /// <summary>플랫폼 기본 고정폭 글꼴 목록(한글 대체 포함).</summary>
    public static string DefaultEditorFontFamily =>
        OperatingSystem.IsMacOS() ? "SF Mono, Menlo, Apple SD Gothic Neo" : "Cascadia Mono, Consolas, Malgun Gothic";

    /// <summary>결과 그리드 기본 글꼴 목록(고정폭, 사용자가 고른 글꼴이 앞에 붙는다).</summary>
    public const string DefaultGridFontFamily = "Cascadia Mono, Consolas, Menlo, monospace";

    /// <summary>글자 배율을 허용 범위(0.8~2.5)로 맞춘다. 숫자가 아니면 1.0.</summary>
    public static double ClampScale(double scale) =>
        double.IsNaN(scale) || double.IsInfinity(scale) ? 1.0 : Math.Clamp(scale, MinUiScale, MaxUiScale);

    /// <summary>패널·표 글자 크기를 허용 범위(8~32pt)로 맞춘다. 숫자가 아니면 보조 글자 기본 크기.</summary>
    public static double ClampPanelFontSize(double size) =>
        double.IsNaN(size) || double.IsInfinity(size)
            ? SmallUiFontSize
            : Math.Clamp(size, SettingsService.MinEditorFontSize, SettingsService.MaxEditorFontSize);

    /// <summary>
    /// 제목 묶음(편집기 본문과 표를 뺀 모든 화면 글자)의 비율. 보조 글자 크기를 정해 두었으면 그 크기에 맞춘 비율이고 화면 글자 배율은 쓰지 않는다.
    /// 보조 글자만 바꾸면 작은 글자가 메뉴·탭·제목보다 커진다.
    /// </summary>
    public static double TitleRatio(Oranda.Core.Settings.AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.Ui.PanelFontSize is { } panel ? ClampPanelFontSize(panel) / SmallUiFontSize : ClampScale(settings.Ui.UiScale);
    }

    /// <summary>OS 고대비 설정이 켜져 있는가.</summary>
    public static bool SystemPrefersHighContrast(Application app) =>
        app.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;

    public static ThemeVariant ToVariant(CoreTheme theme) => theme switch
    {
        CoreTheme.Light => ThemeVariant.Light,
        CoreTheme.Dark => ThemeVariant.Dark,
        _ => ThemeVariant.Default,
    };

    /// <summary>현재 설정을 앱에 반영한다. UI 스레드에서 부른다.</summary>
    public void Apply()
    {
        if (Application.Current is not { } app)
        {
            return;
        }

        var s = _settings.Current;
        var highContrast = s.Ui.HighContrast || SystemPrefersHighContrast(app);
        if (highContrast && !app.Resources.ThemeDictionaries.ContainsKey(HighContrastVariant))
        {
            app.Resources.ThemeDictionaries[HighContrastVariant] = BuildHighContrastDictionary();
        }

        app.RequestedThemeVariant = highContrast ? HighContrastVariant : ToVariant(s.Ui.Theme);
        var ratio = TitleRatio(s);
        SetIfChanged(app, UiFontSizeBaseKey, BaseUiFontSize * ratio);
        SetIfChanged(app, UiFontSizeSmallKey, SmallUiFontSize * ratio);
        SetIfChanged(app, TabHeaderFontSizeKey, (BaseUiFontSize - 0.5) * ratio);
        SetIfChanged(app, DockFontSizeKey, SmallUiFontSize * ratio);
        SetIfChanged(app, ControlFontSizeKey, BaseUiFontSize * ratio);
        SetIfChanged(app, ToolTipFontSizeKey, SmallUiFontSize * ratio);
        SetIfChanged(app, PaneHeaderHeightKey, Math.Max(PaneHeaderHeight, Math.Ceiling(PaneHeaderHeight * ratio)));
        foreach (var size in UiFont.Steps)
        {
            SetIfChanged(app, UiFont.Key(size), size * ratio);
        }

        var family = string.IsNullOrWhiteSpace(s.Editor.FontFamily)
            ? DefaultEditorFontFamily
            : s.Editor.FontFamily + ", " + DefaultEditorFontFamily;
        SetIfChanged(app, EditorFontFamilyKey, new FontFamily(family));
        SetIfChanged(app, EditorFontSizeKey, s.Editor.FontSize);
        SetIfChanged(app, EditorTabSizeKey, s.Editor.TabSize);
        SetIfChanged(app, GridFontFamilyKey, new FontFamily(string.IsNullOrWhiteSpace(s.Grid.FontFamily)
            ? DefaultGridFontFamily
            : s.Grid.FontFamily + ", " + DefaultGridFontFamily));
        var grid = Math.Clamp(s.Grid.FontSize, SettingsService.MinEditorFontSize, SettingsService.MaxEditorFontSize);
        SetIfChanged(app, GridFontSizeKey, grid);
        SetIfChanged(app, GridSmallFontSizeKey, grid * GridSmallRatio);
    }

    /// <summary>값이 달라졌을 때만 앱 리소스에 넣는다: 같은 값을 다시 넣어도 리소스 변경 통지가 앱 전체로 퍼져 비싸다.</summary>
    private static void SetIfChanged(Application app, string key, object value)
    {
        if (app.Resources.TryGetValue(key, out var current) && Equals(current, value))
        {
            return;
        }

        app.Resources[key] = value;
    }

    private static ResourceDictionary BuildHighContrastDictionary()
    {
        static SolidColorBrush Brush(uint argb) => new(Color.FromUInt32(argb));
        return new ResourceDictionary
        {
            ["OrandaEnvProductionBrush"] = Brush(0xFFFF4040),
            ["OrandaEnvProductionForegroundBrush"] = Brush(0xFF000000),
            ["OrandaEnvTestBrush"] = Brush(0xFFFFD400),
            ["OrandaEnvDevelopmentBrush"] = Brush(0xFF00FF00),
            ["OrandaUncommittedBrush"] = Brush(0xFFFFD400),
            ["OrandaSeparatorBrush"] = Brush(0xFFFFFFFF),
            ["OrandaFocusBrush"] = Brush(0xFFFFFF00),
            ["OrandaGridCurrentRowBrush"] = Brush(0x40FFFFFF),
            ["OrandaGridRowMarkerBrush"] = Brush(0xFFFFFF00),
            ["OrandaGridNeedsChangeBrush"] = Brush(0xFFB35C00),
            ["OrandaGridVersionChangedBrush"] = Brush(0xFF6A1B9A),
        };
    }

    public void Dispose() => _subscription.Dispose();

    private void OnSettingsChanged(SettingsChanged e)
    {
        if (e.Section is "ui" or "editor" or "grid")
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                Apply();
            }
            else
            {
                Dispatcher.UIThread.Post(Apply);
            }
        }
    }
}
