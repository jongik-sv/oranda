using System.Text.Json;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.Core.Tests.Settings;

/// <summary>ai.maskComments(「주석도 가리기」): 기본 끔, 옛 파일과 읽을 수 없는 값은 설정 전체를 버리지 않고 끔으로 읽는다.</summary>
public class AiMaskCommentsSettingTests
{
    private static AiSettings Load(string json) => JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!.Ai;

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"ai":{"model":"opus","maskLiterals":true}}""")]
    public void Old_files_without_the_field_read_as_off(string json) => Assert.False(Load(json).MaskComments);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Values_round_trip(bool on)
    {
        var settings = new AppSettings { Ai = new AiSettings { MaskLiterals = true, MaskComments = on } };

        var json = JsonSerializer.Serialize(settings, OrandaJsonContext.Default.AppSettings);
        var loaded = Load(json);

        Assert.Contains("\"maskComments\": " + (on ? "true" : "false"), json, StringComparison.Ordinal);
        Assert.Equal(on, loaded.MaskComments);
        Assert.Equal(settings.Ai, loaded);
    }

    [Theory]
    [InlineData("\"true\"")]
    [InlineData("1")]
    [InlineData("null")]
    [InlineData("{\"a\":1}")]
    [InlineData("[true]")]
    public void Unreadable_values_read_as_off_and_keep_the_rest_of_the_settings(string value)
    {
        var ai = Load($$$"""{"ai":{"model":"opus","maskLiterals":true,"maskComments":{{{value}}},"joinSyntax":"ansi"}}""");

        Assert.False(ai.MaskComments);
        Assert.Equal("opus", ai.Model);
        Assert.True(ai.MaskLiterals);
        Assert.Equal(AiJoinSyntax.Ansi, ai.JoinSyntax);
    }

    [Fact]
    public void Equals_includes_the_setting()
    {
        Assert.Equal(new AiSettings { MaskComments = true }, new AiSettings { MaskComments = true });
        Assert.Equal(new AiSettings { MaskComments = true }.GetHashCode(), new AiSettings { MaskComments = true }.GetHashCode());
        Assert.NotEqual(new AiSettings(), new AiSettings { MaskComments = true });
    }
}
