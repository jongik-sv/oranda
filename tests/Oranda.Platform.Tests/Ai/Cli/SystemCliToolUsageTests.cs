using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Schemas;
using Oranda.Platform.Ai.Cli;

namespace Oranda.Platform.Tests.Ai.Cli;

/// <summary>도구 사용 집계의 판정표(성공 · 실행 뒤 실패 · 게이트 거부).</summary>
public sealed class SystemCliToolUsageTests
{
    [Fact]
    public void One_or_more_successes_pass_whatever_else_happened()
    {
        var usage = Usage(Ok(), Fail(), Deny());

        Assert.Null(usage.AllFailedError("CLI"));
        Assert.Null(usage.Notice(structuredResult: true, firstTurn: true));
    }

    [Fact]
    public void A_masked_result_counts_as_a_success()
    {
        var usage = Usage([new AiToolCall("1", "t", "{}"), new AiToolResult("1", "t", 5, AiToolJudgement.Masked)]);

        Assert.Null(usage.AllFailedError("CLI"));
        Assert.Equal(1, usage.Succeeded);
    }

    [Fact]
    public void No_success_and_at_least_one_failure_closes_even_with_denials_mixed_in()
    {
        var failedOnly = Usage(Fail(), Fail());
        var mixed = Usage(Fail(), Deny());

        Assert.Equal("all_tools_failed", failedOnly.AllFailedError("CLI")!.Code);
        Assert.Contains("모두 실패", failedOnly.AllFailedError("CLI")!.Message, StringComparison.Ordinal);
        var mixedError = mixed.AllFailedError("CLI")!;
        Assert.Equal("all_tools_failed", mixedError.Code);
        Assert.Contains("모두 실패하거나 거부", mixedError.Message, StringComparison.Ordinal);
        Assert.Contains("실패 1건, 거부 1건", mixedError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_call_without_any_result_counts_as_a_failure()
    {
        var usage = Usage([new AiToolCall("1", "t", "{}")]);

        Assert.Equal(1, usage.Failed);
        Assert.Equal("all_tools_failed", usage.AllFailedError("CLI")!.Code);
    }

    [Fact]
    public void Only_denials_do_not_close_and_get_the_denied_notice_on_the_first_turn_regardless_of_the_schema()
    {
        var usage = Usage(Deny(), Deny());

        Assert.Null(usage.AllFailedError("CLI"));
        Assert.Equal("[안내] 모든 도구 호출이 거부되어 실측 근거가 없습니다.\n\n", usage.Notice(structuredResult: false, firstTurn: true));
        Assert.Equal("[안내] 모든 도구 호출이 거부되어 실측 근거가 없습니다.\n\n", usage.Notice(structuredResult: true, firstTurn: true));
        Assert.Null(usage.Notice(structuredResult: true, firstTurn: false)); // 이어 말하기: 레포트로 모이므로 안내 없이 통과
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    public void No_calls_give_the_no_evidence_line_only_for_a_structured_first_turn(bool structured, bool firstTurn, bool expected)
    {
        var usage = new SystemCliToolUsage();

        Assert.Null(usage.AllFailedError("CLI"));
        Assert.Equal(expected ? "[안내] AI 가 도구를 쓰지 않고 답했으므로 실측 근거가 없습니다.\n\n" : null, usage.Notice(structured, firstTurn));
    }

    [Fact]
    public void Other_events_are_ignored()
    {
        var usage = Usage([new AiTextDelta("x"), new AiStarted("c")]);

        Assert.Equal(0, usage.Calls);
    }

    // ---- 앱 도구(AssistantTools): DB 실측이 아니므로 세지 않는다 ----

    [Theory]
    [InlineData(AssistantToolNames.SearchOranda)]
    [InlineData(AssistantToolNames.ReadManual)]
    [InlineData(AssistantToolNames.RunMenuCommand)]
    [InlineData(AssistantToolNames.ChangeSetting)]
    [InlineData("orandactl_run_menu_command")]
    [InlineData("mcp__orandactl__run_menu_command")]
    public void App_tool_calls_do_not_count_whatever_their_result(string tool)
    {
        var usage = Usage(
            Call(AiToolJudgement.Allowed, tool),
            Call(AiToolJudgement.Masked, tool),
            Call(AiToolJudgement.Denied, tool),
            Call(AiToolJudgement.Failed, tool),
            [new AiToolCall("pending", tool, "{}")]); // 결과가 오지 않은 호출

        Assert.Equal((0, 0, 0, 0), (usage.Calls, usage.Succeeded, usage.Denied, usage.Failed));
        Assert.Null(usage.AllFailedError("CLI"));
        Assert.Null(usage.Notice(structuredResult: false, firstTurn: true)); // 일반 대화는 구조 결과를 쓰지 않는다
    }

    [Fact]
    public void An_app_tool_success_does_not_hide_that_every_database_call_failed()
    {
        var error = Usage(Call(AiToolJudgement.Allowed, AssistantToolNames.SearchOranda), Fail()).AllFailedError("CLI")!;

        Assert.Equal("all_tools_failed", error.Code);
        Assert.Contains("도구 호출 1건", error.Message, StringComparison.Ordinal); // DB 도구만 센 수
    }

    [Fact]
    public void An_app_tool_call_does_not_change_the_denied_notice_of_database_calls()
    {
        var usage = Usage(Call(AiToolJudgement.Allowed, AssistantToolNames.SearchOranda), Deny());

        Assert.Null(usage.AllFailedError("CLI"));
        Assert.Equal("[안내] 모든 도구 호출이 거부되어 실측 근거가 없습니다.\n\n", usage.Notice(structuredResult: false, firstTurn: true));
    }

    [Theory]
    [InlineData("other__search_oranda")]
    [InlineData("search_oranda_all")]
    [InlineData("run_command")]
    public void Names_that_only_look_like_app_tools_still_count(string tool) =>
        Assert.Equal("all_tools_failed", Usage(Call(AiToolJudgement.Failed, tool)).AllFailedError("CLI")!.Code);

    private static int _id;

    private static SystemCliToolUsage Usage(params AiEvent[][] groups)
    {
        var usage = new SystemCliToolUsage();
        foreach (var e in groups.SelectMany(g => g))
        {
            usage.Observe(e);
        }

        return usage;
    }

    private static AiEvent[] Call(AiToolJudgement judgement, string tool = "t")
    {
        var id = Interlocked.Increment(ref _id).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return [new AiToolCall(id, tool, "{}"), new AiToolResult(id, tool, 1, judgement)];
    }

    private static AiEvent[] Ok() => Call(AiToolJudgement.Allowed);

    private static AiEvent[] Fail() => Call(AiToolJudgement.Failed);

    private static AiEvent[] Deny() => Call(AiToolJudgement.Denied);
}
