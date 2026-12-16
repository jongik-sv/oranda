using System.Text.Json;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;

namespace Oranda.Core.Tests.Settings;

/// <summary>ai.a2ui(「AI가 화면을 그리게 하기」): 기본 켬. 옛 파일과 읽을 수 없는 값도 켬이고, 설정 전체를 버리지 않는다.</summary>
public class AiA2uiSettingTests
{
    private static AiSettings Load(string json) => JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!.Ai;

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"ai":{"model":"opus"}}""")]
    [InlineData("""{"ai":{"model":"opus","a2ui":null}}""")]
    [InlineData("""{"ai":{"model":"opus","a2ui":"no"}}""")]
    [InlineData("""{"ai":{"model":"opus","a2ui":[false]}}""")]
    public void A_missing_or_unreadable_value_reads_as_on(string json)
    {
        var ai = Load(json);
        Assert.True(ai.A2ui);
        Assert.Equal(json.Contains("opus", StringComparison.Ordinal) ? "opus" : null, ai.Model);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Values_round_trip(bool on)
    {
        var settings = new AppSettings { Ai = new AiSettings { A2ui = on } };

        var json = JsonSerializer.Serialize(settings, OrandaJsonContext.Default.AppSettings);
        var loaded = Load(json);

        Assert.Contains("\"a2ui\": " + (on ? "true" : "false"), json, StringComparison.Ordinal);
        Assert.Equal(on, loaded.A2ui);
        Assert.Equal(settings.Ai, loaded);
    }

    [Fact]
    public void Equals_includes_the_setting() => Assert.NotEqual(new AiSettings(), new AiSettings { A2ui = false });
}
