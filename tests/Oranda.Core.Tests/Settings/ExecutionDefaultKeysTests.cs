using System.Text.Json;
using System.Text.Json.Nodes;
using Oranda.Core.Execution;
using Oranda.Core.Serialization;
using Oranda.Core.Settings;
using Xunit;

namespace Oranda.Core.Tests.Settings;

/// <summary>
/// 자동 커밋·스크립트 오류 처리·빈 줄 나누기는 0.1.40 까지 저장만 하고 쓰지 않았다. 그때 저장한 값이 새 버전에서 갑자기 DB 동작을 바꾸면 안 되므로
/// 새 키로 저장하고 옛 키는 읽지 않는다.
/// </summary>
public sealed class ExecutionDefaultKeysTests
{
    [Fact]
    public void Values_stored_while_they_did_nothing_are_not_taken_over()
    {
        var old = JsonSerializer.Deserialize(
            """{"schemaVersion":1,"execution":{"autoCommit":true,"dbmsOutput":false,"scriptErrorMode":"Continue","splitOnBlankLine":true}}""",
            OrandaJsonContext.Default.AppSettings)!.Execution;

        Assert.False(old.AutoCommit);
        Assert.Equal(ScriptErrorMode.Ask, old.ScriptErrorMode);
        Assert.False(old.SplitOnBlankLine);
        Assert.False(old.DbmsOutput); // DB 로 가는 문장을 바꾸지 않으므로 저장한 값을 그대로 쓴다
    }

    [Fact]
    public void New_values_survive_a_round_trip_under_the_new_keys()
    {
        var saved = new AppSettings { Execution = new ExecutionSettings { AutoCommit = true, ScriptErrorMode = ScriptErrorMode.Stop, SplitOnBlankLine = true } };

        var json = JsonSerializer.Serialize(saved, OrandaJsonContext.Default.AppSettings);
        var execution = JsonNode.Parse(json)!["execution"]!.AsObject();

        Assert.True((bool)execution["autoCommitDefault"]!);
        Assert.True((bool)execution["splitOnBlankLineDefault"]!);
        Assert.Equal("Stop", (string)execution["scriptErrorModeDefault"]!);
        Assert.False(execution.ContainsKey("autoCommit"));
        Assert.Equal(saved.Execution, JsonSerializer.Deserialize(json, OrandaJsonContext.Default.AppSettings)!.Execution);
    }
}
