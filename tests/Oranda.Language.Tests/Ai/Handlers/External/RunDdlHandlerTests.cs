using System.Text.Json.Nodes;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Core.Sessions;
using Oranda.Language.Ai.Handlers.External;
using Oranda.Testing;

namespace Oranda.Language.Tests.Ai.Handlers.External;

/// <summary><c>run_ddl</c> 처리자(D-073).</summary>
public class RunDdlHandlerTests
{
    private readonly FakeExecutionService _exec = new();

    private static AgentToolInvocation Call(
        JsonObject args, AiAccessLevel level = AiAccessLevel.Query, ConnectionEnvironment env = ConnectionEnvironment.Development,
        ISession? db = null, bool external = true)
    {
        var profile = TestData.Profile(env) with { AiAccess = level };
        var run = new AgentRunScope("g1:dev-example", profile, new AiContext("dev-example", env, level)) { External = external };
        return new AgentToolInvocation(new AgentSession(run), db ?? new FakeSession(profile), level, args, new Dictionary<string, AgentObjectRef>());
    }

    private static JsonObject Sql(string sql) => new() { ["sql"] = sql };

    [Theory]
    [InlineData(ConnectionEnvironment.Development)]
    [InlineData(ConnectionEnvironment.Test)]
    public async Task Runs_one_statement_with_agent_source_and_the_ddl_flag(ConnectionEnvironment env)
    {
        var output = await new RunDdlHandler(_exec).ExecuteAsync(Call(Sql("CREATE TABLE t (x NUMBER);"), env: env), CancellationToken.None);

        Assert.False(output.IsError, output.ErrorMessage);
        Assert.Equal("succeeded", (string?)output.Result!["status"]);
        var call = Assert.Single(_exec.Calls);
        Assert.Equal("CREATE TABLE t (x NUMBER)", call.Statement.Text);
        Assert.Equal(HistorySource.Agent, call.Options.Source);
        Assert.True(call.Options.AgentDdl);
        Assert.Null(call.Options.PreConfirmed); // 확인을 건너뛰지 않는다
    }

    [Fact]
    public async Task Production_is_refused_even_when_only_the_db_session_is_production()
    {
        var output = await new RunDdlHandler(_exec).ExecuteAsync(Call(Sql("CREATE TABLE t (x NUMBER)"), env: ConnectionEnvironment.Production), CancellationToken.None);
        Assert.Equal("environment", output.ErrorCode);

        var mixed = Call(Sql("CREATE TABLE t (x NUMBER)"), db: new FakeSession(TestData.Profile(ConnectionEnvironment.Production)));
        Assert.Equal("environment", (await new RunDdlHandler(_exec).ExecuteAsync(mixed, CancellationToken.None)).ErrorCode);
        Assert.Empty(_exec.Calls);
    }

    [Theory]
    [InlineData("SELECT 1 FROM dual")]
    [InlineData("DELETE FROM t")]
    [InlineData("GRANT SELECT ON t TO u")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("BEGIN NULL; END;")]
    [InlineData("CREATE TABLE a (x NUMBER); CREATE TABLE b (x NUMBER);")]
    [InlineData("CREATE TABLE t AS SELECT * FROM s@prod")]
    [InlineData("CREATE TABLE &name (x NUMBER)")]
    public async Task Other_statements_are_refused(string sql)
    {
        var output = await new RunDdlHandler(_exec).ExecuteAsync(Call(Sql(sql)), CancellationToken.None);

        Assert.Equal("sql_not_ddl", output.ErrorCode);
        Assert.Empty(_exec.Calls);
    }

    [Fact]
    public async Task Read_only_connections_and_runs_inside_the_app_are_refused()
    {
        var readOnly = Call(Sql("CREATE TABLE t (x NUMBER)"), db: new FakeSession(TestData.Profile(ConnectionEnvironment.Development, readOnly: true)));
        Assert.Equal("read_only", (await new RunDdlHandler(_exec).ExecuteAsync(readOnly, CancellationToken.None)).ErrorCode);

        var inside = Call(Sql("CREATE TABLE t (x NUMBER)"), external: false);
        Assert.Equal("not_allowed", (await new RunDdlHandler(_exec).ExecuteAsync(inside, CancellationToken.None)).ErrorCode);
        Assert.Empty(_exec.Calls);
    }

    [Fact]
    public async Task Low_level_and_database_errors_are_reported()
    {
        var low = await new RunDdlHandler(_exec).ExecuteAsync(Call(Sql("CREATE TABLE t (x NUMBER)"), AiAccessLevel.Plan), CancellationToken.None);
        Assert.Equal("level", low.ErrorCode);
        Assert.Empty(_exec.Calls);

        _exec.Responder = call => new ExecutionResult(call.Statement, ExecutionStatus.Denied);
        var denied = await new RunDdlHandler(_exec).ExecuteAsync(Call(Sql("CREATE TABLE t (x NUMBER)")), CancellationToken.None);
        Assert.Equal("not_allowed", denied.ErrorCode);
    }
}
