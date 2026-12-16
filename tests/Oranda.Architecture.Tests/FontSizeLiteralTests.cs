using System.Text.RegularExpressions;

namespace Oranda.Architecture.Tests;

/// <summary>
/// 화면 글자 크기를 숫자로 적지 않는다: 설정에서 글자를 키워도 그 글자만 그대로 남아 제목이 본문보다 작아진다.
/// 코드는 <c>UiFont.Scaled(12)</c>, XAML 은 <c>{DynamicResource OrandaFontSizeSmall}</c> 같은 키를 쓴다.
/// </summary>
public partial class FontSizeLiteralTests
{
    // 글자가 아니라 크기가 정해진 자리에 그리는 표시(▶, 접기 화살표).
    private static readonly string[] Glyphs =
    [
        Path.Combine("Styles", "GridC.axaml"),
        Path.Combine("Features", "ExecutionPlan", "PlanView.axaml"),
    ];

    [GeneratedRegex("""\bFontSize\s*=\s*"?[0-9]|"FontSize"\s+Value="[0-9]""", RegexOptions.CultureInvariant)]
    private static partial Regex Literal();

    [Fact]
    public void App_sources_do_not_set_a_font_size_as_a_number()
    {
        var app = Path.Combine(FindRepositoryRoot(), "src", "Oranda.App");
        var violations = Directory.EnumerateFiles(app, "*.*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p) is ".cs" or ".axaml")
            .Select(p => (Path: p, Relative: Path.GetRelativePath(app, p)))
            .Where(f => !f.Relative.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !f.Relative.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .SelectMany(f => File.ReadLines(f.Path).Select((line, i) => (f.Relative, Line: i + 1, Text: line)))
            .Where(l => Literal().IsMatch(l.Text) && !l.Text.Contains("const double", StringComparison.Ordinal))
            .GroupBy(l => l.Relative)
            .SelectMany(g => Glyphs.Contains(g.Key) ? g.Skip(1) : g)
            .Select(l => $"{l.Relative}:{l.Line}")
            .ToList();

        Assert.True(violations.Count == 0, "글자 크기를 숫자로 적었다(UiFont.Scaled 를 쓴다): " + string.Join(", ", violations));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Oranda.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
