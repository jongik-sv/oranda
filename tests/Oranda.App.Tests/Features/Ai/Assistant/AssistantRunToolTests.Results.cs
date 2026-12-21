using System.Text.Json.Nodes;
using Oranda.App.Features.Execution;
using Oranda.App.Tests.Features.SqlEditor;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Execution;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 기능 2(사용자 결정 2026-12-21): 「결과 몇 건이야 / 이 오류 뭐야」 — get_result·get_last_error 를 대화의 접속으로 읽는다.
/// 모델이 값을 받으므로 수준을 올리지 않는다: get_result 는 Query 이상, 행 값은 QueryRows(클라우드 운영은 행 값 없음), 다른 접속은 잠김. 오류는 운영이면 번호·위치만.
/// </summary>
public sealed partial class AssistantRunToolTests
{
    private const string ErrorSql = "SELECT X FROM SAMPLE.ORDERS WHERE STAT_CD = 'A'";

    private static void SetLevel(Chat chat, AiAccessLevel level) => chat.Store.Profiles = [chat.Env.Rig.Profile with { AiAccess = level }];

    private static void SetError(Chat chat, Guid profile, Guid tab) =>
        ExecutionState.For(chat.ErrorBus).SetError(
            new SqlStatement(ErrorSql, new Oranda.Core.Text.TextRange(0, ErrorSql.Length), StatementKind.Query),
            new DbError("ORA-00904", "ORA-00904: \"X\": invalid identifier") { Number = 904, Line = 1, Column = 8 },
            tab,
            profile);

    [Fact]
    public Task Result_count_and_rows_of_the_front_tab_at_query_rows() => Ui.Run(async () =>
    {
        using var chat = Open();
        SetLevel(chat, AiAccessLevel.QueryRows);
        Assert.False((await chat.Env.RunAsync()).IsError); // 사람이 실행했다

        var result = Chat.Result(await chat.CallAsync(AppToolNames.GetResult, [])); // 탭을 빼면 앞에 있는 SQL 탭

        Assert.Equal(3, (int)result["fetched"]!);
        Assert.False((bool)result["more"]!);
        Assert.Equal(3, result[AgentFields.RowValues]!.AsArray().Count);
        Assert.Equal("query", (string?)result["statement_kind"]);
    });

    [Fact]
    public Task Result_at_query_gives_the_count_without_row_values() => Ui.Run(async () =>
    {
        using var chat = Open();
        SetLevel(chat, AiAccessLevel.Query);
        Assert.False((await chat.Env.RunAsync()).IsError);

        var result = Chat.Result(await chat.CallAsync(AppToolNames.GetResult, new JsonObject { ["tab"] = chat.Env.Tab.TabId.ToString() }));

        Assert.Equal(3, (int)result["fetched"]!);
        Assert.Null(result[AgentFields.RowValues]);
        Assert.NotNull(result["columns"]);
    });

    [Fact]
    public Task Production_result_never_sends_row_values_to_a_cloud_model() => Ui.Run(async () =>
    {
        using var chat = Open(environment: ConnectionEnvironment.Production, vault: new LiteralVault(), mask: true);
        SetLevel(chat, AiAccessLevel.QueryRows); // 운영도 최대 수준까지 올렸다
        Assert.False((await chat.Env.RunAsync()).IsError);

        var response = await chat.CallAsync(AppToolNames.GetResult, []);

        var result = Chat.Result(response);
        Assert.Null(result[AgentFields.RowValues]);
        Assert.Equal(3, (int)result["fetched"]!);
    });

    [Fact]
    public Task Result_is_refused_below_query_before_any_run_and_on_other_connections() => Ui.Run(async () =>
    {
        using var chat = Open();

        // 개발 기본 수준(Plan): 결과를 읽지 못한다(사람이 누르는 실행과 달리 올리지 않는다).
        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.GetResult, [])));

        SetLevel(chat, AiAccessLevel.QueryRows);
        Assert.Equal(AgentErrorCodes.NoResult, Chat.Code(await chat.CallAsync(AppToolNames.GetResult, []))); // 아직 실행하지 않았다

        var other = chat.Env.Rig.Host.NewDocument("SELECT 1 FROM dual");
        other.ConnectionProfileId = Guid.NewGuid();
        Assert.Equal(AgentErrorCodes.Locked, Chat.Code(await chat.CallAsync(AppToolNames.GetResult, new JsonObject { ["tab"] = other.TabId.ToString() })));
        Assert.Equal(AgentErrorCodes.TabNotFound, Chat.Code(await chat.CallAsync(AppToolNames.GetResult, new JsonObject { ["tab"] = Guid.NewGuid().ToString() })));
    });

    [Fact]
    public Task Last_error_of_the_chat_connection_is_explained_with_its_statement() => Ui.Run(async () =>
    {
        using var chat = Open();
        SetError(chat, chat.Profile.Id, chat.Env.Tab.TabId);

        var result = Chat.Result(await chat.CallAsync(AppToolNames.GetLastError, []));

        Assert.Equal("ORA-00904", (string?)result["code"]);
        Assert.Contains("invalid identifier", (string?)result["message"], StringComparison.Ordinal);
        Assert.Equal(ErrorSql, (string?)result["sql_text"]);
        Assert.Equal(8, (int)result["col"]!);
    });

    [Fact]
    public Task Last_error_in_a_masked_chat_hides_the_literals_of_the_statement() => Ui.Run(async () =>
    {
        var vault = new LiteralVault();
        using var chat = Open(vault: vault, mask: true);
        SetError(chat, chat.Profile.Id, chat.Env.Tab.TabId);

        var response = await chat.CallAsync(AppToolNames.GetLastError, []);

        var result = Chat.Result(response);
        Assert.DoesNotContain("'A'", (string?)result["sql_text"], StringComparison.Ordinal);
        Assert.DoesNotContain("'A'", response.Result.Text, StringComparison.Ordinal);
    });

    [Fact]
    public Task Production_last_error_gives_only_the_code_and_position() => Ui.Run(async () =>
    {
        using var chat = Open(environment: ConnectionEnvironment.Production, vault: new LiteralVault(), mask: true);
        SetError(chat, chat.Profile.Id, chat.Env.Tab.TabId);

        var response = await chat.CallAsync(AppToolNames.GetLastError, []);

        var result = Chat.Result(response);
        Assert.Equal("ORA-00904", (string?)result["code"]);
        Assert.Equal(AppToolValues.Masked, (string?)result["message"]);
        Assert.Null(result["sql_text"]);
        Assert.DoesNotContain("SAMPLE", response.Result.Text, StringComparison.Ordinal);
    });

    [Fact]
    public Task Last_error_of_another_connection_is_locked_and_none_is_no_result() => Ui.Run(async () =>
    {
        using var chat = Open();
        Assert.Equal(AgentErrorCodes.NoResult, Chat.Code(await chat.CallAsync(AppToolNames.GetLastError, [])));

        SetError(chat, Guid.NewGuid(), chat.Env.Tab.TabId);
        Assert.Equal(AgentErrorCodes.Locked, Chat.Code(await chat.CallAsync(AppToolNames.GetLastError, [])));
    });

    [Fact]
    public Task Last_error_is_refused_when_the_chat_connection_is_off() => Ui.Run(async () =>
    {
        using var chat = Open();
        SetLevel(chat, AiAccessLevel.Off);
        SetError(chat, chat.Profile.Id, chat.Env.Tab.TabId);

        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.GetLastError, [])));
        Assert.Equal(AgentErrorCodes.Level, Chat.Code(await chat.CallAsync(AppToolNames.GetResult, [])));
    });
}
