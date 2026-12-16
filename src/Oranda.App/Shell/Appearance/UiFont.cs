using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Data;
using Avalonia.Markup.Xaml.MarkupExtensions;
using AvaloniaEdit;

namespace Oranda.App.Shell.Appearance;

/// <summary>
/// 화면 글자 크기. 글자는 세 묶음이다.
/// <list type="bullet">
/// <item>제목 묶음: 메뉴·탭·도구 창 제목·도구 막대·칩·상태 표시줄·대화상자. 모두 같은 비율(<see cref="ThemeService.TitleRatio"/>)로 커진다.</item>
/// <item>본문 묶음: SQL 편집기와 SQL 미리보기(<see cref="ThemeService.EditorFontSizeKey"/>).</item>
/// <item>표 묶음: 결과 그리드와 표 모양 목록, 그 머리글(<see cref="ThemeService.GridFontSizeKey"/>).</item>
/// </list>
/// 제목 묶음에 숫자를 그대로 적으면 그 글자만 커지지 않는다. 코드에서는 <see cref="Scaled"/>, XAML 에서는 같은 키(<c>OrandaFontSize15</c> 등)를 쓴다.
/// </summary>
internal static class UiFont
{
    /// <summary>기본·보조(14·12) 말고 제목 묶음이 쓰는 크기. 여기 없는 크기는 <see cref="Scaled"/> 가 거절한다.</summary>
    public static readonly IReadOnlyList<double> Steps = [9, 10, 11, 14.5, 15, 16, 17, 18, 20, 22, 28];

    /// <summary>글자 크기 속성: <c>new TextBlock { [!UiFont.Size] = UiFont.Scaled(12) }</c>.</summary>
    public static AvaloniaProperty<double> Size => TextElement.FontSizeProperty;

    /// <summary>비율 100 % 에서 <paramref name="size"/> 인 글자(또는 그 글자를 담는 상자 높이)의 리소스 키.</summary>
    public static string Key(double size) => size switch
    {
        ThemeService.BaseUiFontSize => ThemeService.UiFontSizeBaseKey,
        ThemeService.SmallUiFontSize => ThemeService.UiFontSizeSmallKey,
        _ when Steps.Contains(size) => "OrandaFontSize" + size.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentOutOfRangeException(nameof(size), size, "Add the size to UiFont.Steps."),
    };

    /// <summary>비율 100 % 에서 <paramref name="size"/> 이고 제목 묶음과 함께 커지는 크기.</summary>
    public static BindingBase Scaled(double size) => new DynamicResourceExtension(Key(size));

    /// <summary>표 안의 작은 글자(행 번호 등). 표 글자와 함께 커진다.</summary>
    public static BindingBase GridSmall() => new DynamicResourceExtension(ThemeService.GridSmallFontSizeKey);

    /// <summary>
    /// 편집기 글자 크기가 처음 바뀔 때도 줄 높이와 글자가 다시 그려지게 한다. 편집기를 만든 곳마다 부른다.
    /// AvaloniaEdit 은 크기가 바뀌면 안쪽 글자 면에 값을 직접 넣는데, 그때는 물려받은 값이 이미 같아서 변경 통지가 없고 옛 크기로 남는다.
    /// 처음부터 값을 직접 넣어 두면 물려받지 않으므로 바뀔 때마다 통지가 간다.
    /// </summary>
    public static void TrackEditorSize(TextEditor editor) =>
        editor.TextArea.TextView.SetValue(TextElement.FontSizeProperty, editor.FontSize);
}
