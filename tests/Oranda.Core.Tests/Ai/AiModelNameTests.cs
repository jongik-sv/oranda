using Oranda.Core.Ai;

namespace Oranda.Core.Tests.Ai;

public sealed class AiModelNameTests
{
    [Theory]
    [InlineData("opus", "opus")]
    [InlineData("  claude-sonnet-5-5 ", "claude-sonnet-5-5")]
    [InlineData("claude-opus-5-5[1m]", "claude-opus-5-5[1m]")]
    [InlineData("us.anthropic.claude-opus-5-5-v1:0", "us.anthropic.claude-opus-5-5-v1:0")]
    public void Accepts_aliases_and_full_names(string text, string expected) => Assert.Equal(expected, AiModelName.Clean(text));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("--dangerously-skip-permissions")]
    [InlineData("opus --verbose")]
    [InlineData("opus\nsonnet")]
    [InlineData("모델")]
    public void Rejects_what_could_be_read_as_an_option_or_more_than_one_word(string? text) =>
        Assert.Null(AiModelName.Clean(text));
}
