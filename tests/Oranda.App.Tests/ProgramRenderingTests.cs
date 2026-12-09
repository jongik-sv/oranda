using Avalonia;

namespace Oranda.App.Tests;

/// <summary>진단용 macOS 그리기 방식 환경 변수(ORANDA_MAC_RENDERING).</summary>
public sealed class ProgramRenderingTests
{
    [Theory]
    [InlineData("metal", new[] { AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.Software })]
    [InlineData(" OpenGL ", new[] { AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Software })]
    [InlineData("software", new[] { AvaloniaNativeRenderingMode.Software })]
    public void Known_values_choose_the_rendering_mode(string value, AvaloniaNativeRenderingMode[] expected) =>
        Assert.Equal(expected, Program.MacRenderingOverride(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("vulkan")]
    public void Empty_or_unknown_values_keep_the_avalonia_default(string? value) =>
        Assert.Null(Program.MacRenderingOverride(value));
}
