using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;

namespace Oranda.App.Tests.Features.Ai.Assistant.OpenWith;

/// <summary>
/// 통합(2026-12-21): open_with 화면의 허용 수준은 실행·결과 도구와 같은 운영 규칙 하나(<see cref="AssistantRunPolicy.ChatLevel"/>)를 쓴다 —
/// 운영 접속을 클라우드 모델로 보내면 이 대화의 접속이든 다른 접속이든 Query 로 줄고, 로컬 모델·개발 접속은 그대로다.
/// </summary>
public sealed class OpenWithRulesTests
{
    [Fact]
    public void Production_sent_to_a_cloud_model_is_capped_at_query_like_the_run_tools()
    {
        var prod = OpenWithRig.Prod(level: AiAccessLevel.QueryRows);
        var dev = OpenWithRig.Dev(level: AiAccessLevel.QueryRows);

        Assert.Equal(AiAccessLevel.Query, OpenWithRules.LevelOf(OpenWithRig.Session(prod), prod));
        Assert.Equal(AssistantRunPolicy.ChatConnection(prod, localModel: false).Level, OpenWithRules.LevelOf(OpenWithRig.Session(prod), prod));
        Assert.Equal(AiAccessLevel.Query, OpenWithRules.LevelOf(OpenWithRig.Session(dev), prod)); // 다른 접속이 운영이어도
        Assert.Equal(AiAccessLevel.QueryRows, OpenWithRules.LevelOf(OpenWithRig.Session(prod, localAi: true), prod));
        Assert.Equal(AiAccessLevel.QueryRows, OpenWithRules.LevelOf(OpenWithRig.Session(dev), dev));
    }

    [Fact]
    public void Lower_levels_and_off_are_not_raised()
    {
        var plan = OpenWithRig.Prod(level: AiAccessLevel.Plan);
        var off = OpenWithRig.Dev(level: AiAccessLevel.Off);

        Assert.Equal(AiAccessLevel.Plan, OpenWithRules.LevelOf(OpenWithRig.Session(plan), plan));
        Assert.Equal(AiAccessLevel.Off, OpenWithRules.LevelOf(OpenWithRig.Session(off), off));
    }
}
