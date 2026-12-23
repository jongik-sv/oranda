using Oranda.Core.Connection;
using Oranda.Core.Execution;
using Oranda.Core.History;
using Oranda.Testing;

namespace Oranda.Core.Tests.Execution;

/// <summary>run_ddl 의 허용 목록과 정책 규칙 0 예외(D-073).</summary>
public class AgentDdlTests
{
    private static SqlStatement Ddl(string text) => new(text, default, StatementKind.Ddl) { Verb = text.TrimStart().Split(' ')[0].ToUpperInvariant() };

    private static PolicyDecision Eval(string text, ConnectionEnvironment env, bool agentDdl = true, bool readOnly = false, StatementKind kind = StatementKind.Ddl) =>
        new ExecutionPolicy().EvaluateAsync(
            new PolicyContext(TestData.Profile(env, readOnly, LicensePack.None), TestData.Server(), HistorySource.Agent) { AgentDdl = agentDdl },
            new SqlStatement(text, default, kind) { Verb = text.Split(' ')[0].ToUpperInvariant() }, default).AsTask().GetAwaiter().GetResult();

    [Theory]
    [InlineData("CREATE TABLE t (x NUMBER)")]
    [InlineData("/* a */ create -- b\n global temporary table t (x number)")]
    [InlineData("CREATE UNIQUE INDEX i ON t (x)")]
    [InlineData("CREATE OR REPLACE VIEW v AS SELECT 'a@b;c' x FROM dual")]
    [InlineData("CREATE MATERIALIZED VIEW m AS SELECT 1 x FROM dual")]
    [InlineData("CREATE SEQUENCE s")]
    [InlineData("CREATE SYNONYM s FOR o.t")]
    [InlineData("ALTER TABLE \"o\".\"t@x\" ADD (c VARCHAR2(10 CHAR) DEFAULT q'[it's;@]' NOT NULL)")]
    [InlineData("DROP TABLE t")]
    [InlineData("COMMENT ON COLUMN t.c IS 'it''s @ ; 주문번호'")]
    [InlineData("RENAME a TO b")]
    public void Schema_object_ddl_is_allowed(string text) => Assert.True(AgentDdl.IsAllowedStatement(Ddl(text)));

    [Theory]
    [InlineData("GRANT SELECT ON t TO u")]
    [InlineData("REVOKE SELECT ON t FROM u")]
    [InlineData("TRUNCATE TABLE t")]
    [InlineData("PURGE RECYCLEBIN")]
    [InlineData("ALTER SYSTEM SET a = 1")]
    [InlineData("ALTER SESSION SET CURRENT_SCHEMA = x")]
    [InlineData("ALTER DATABASE OPEN")]
    [InlineData("ALTER USER u IDENTIFIED BY p")]
    [InlineData("CREATE USER u IDENTIFIED BY p")]
    [InlineData("DROP USER u CASCADE")]
    [InlineData("CREATE DATABASE LINK l CONNECT TO u IDENTIFIED BY p USING 'x'")]
    [InlineData("CREATE PUBLIC SYNONYM s FOR o.t")]
    [InlineData("CREATE OR REPLACE PROCEDURE p AS BEGIN NULL; END;")]
    [InlineData("CREATE DIRECTORY d AS '/tmp'")]
    [InlineData("CREATE \"TABLE\" t (x NUMBER)")]
    [InlineData("ALTER TABLE t TRUNCATE PARTITION p1")]
    [InlineData("CREATE TABLE t (x NUMBER) ORGANIZATION EXTERNAL (DEFAULT DIRECTORY d)")]
    [InlineData("CREATE TABLE t AS SELECT * FROM s@prod")]
    [InlineData("CREATE TABLE t (x NUMBER); DROP TABLE u")]
    [InlineData("CREATE TABLE t (x VARCHAR2(1) DEFAULT 'a")]
    [InlineData("CREATE /* TABLE t")]
    [InlineData("CREATE")]
    public void Everything_else_is_refused(string text) => Assert.False(AgentDdl.IsAllowedStatement(Ddl(text)));

    [Fact]
    public void Other_kinds_and_uncertain_classification_are_refused()
    {
        Assert.False(AgentDdl.IsAllowedStatement(Ddl("CREATE TABLE t (x NUMBER)") with { Kind = StatementKind.PlSql }));
        Assert.False(AgentDdl.IsAllowedStatement(Ddl("CREATE TABLE t (x NUMBER)") with { IsClassificationUncertain = true }));
    }

    [Theory]
    [InlineData(ConnectionEnvironment.Development, true)]
    [InlineData(ConnectionEnvironment.Test, true)]
    [InlineData(ConnectionEnvironment.Production, false)]
    [InlineData((ConnectionEnvironment)99, false)]
    public void Rule_zero_opens_only_outside_production(ConnectionEnvironment env, bool allowed)
    {
        var d = Eval("CREATE TABLE t (x NUMBER)", env);

        Assert.Equal(allowed ? PolicyDecisionKind.Allow : PolicyDecisionKind.Deny, d.Kind);
        Assert.Equal(allowed ? PolicyRule.None : PolicyRule.AgentSource, d.Rule);
    }

    [Fact]
    public void Rule_zero_still_denies_without_the_flag_and_for_dml()
    {
        Assert.Equal(PolicyRule.AgentSource, Eval("CREATE TABLE t (x NUMBER)", ConnectionEnvironment.Development, agentDdl: false).Rule);
        Assert.Equal(PolicyRule.AgentSource, Eval("DELETE FROM t WHERE x = 1", ConnectionEnvironment.Development, kind: StatementKind.Dml).Rule);
        Assert.Equal(PolicyRule.AgentSource, Eval("GRANT SELECT ON t TO u", ConnectionEnvironment.Test).Rule);
    }

    [Fact]
    public void Later_rules_still_apply()
    {
        Assert.Equal(PolicyRule.ReadOnlyProfile, Eval("CREATE TABLE t (x NUMBER)", ConnectionEnvironment.Development, readOnly: true).Rule);
        Assert.Equal(PolicyDecisionKind.Confirm, Eval("DROP TABLE t", ConnectionEnvironment.Test).Kind);
    }
}
