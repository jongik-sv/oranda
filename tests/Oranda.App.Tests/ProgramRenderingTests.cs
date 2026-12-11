using Avalonia;

namespace Oranda.App.Tests;

/// <summary>macOS 그리기 방식: 기본 OpenGL 먼저, 환경 변수 ORANDA_MAC_RENDERING 으로 바꾼다.</summary>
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
    public void Empty_or_unknown_values_use_opengl_first(string? value)
    {
        Assert.Null(Program.MacRenderingOverride(value));
        Assert.Equal([AvaloniaNativeRenderingMode.OpenGl, AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.Software], Program.MacRendering(value));
    }

    [Fact]
    public void Metal_value_keeps_metal_first() =>
        Assert.Equal([AvaloniaNativeRenderingMode.Metal, AvaloniaNativeRenderingMode.Software], Program.MacRendering("metal"));
}
