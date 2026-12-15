using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>개인 위키 폴더 배치와 홈 상태.</summary>
public class SqlWikiLayoutTests
{
    [Fact]
    public void Probe_states()
    {
        var home = Path.Combine(Path.GetTempPath(), "oranda-layout-" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.Equal(SqlWikiHomeState.Missing, SqlWikiLayout.Probe(home));
            Directory.CreateDirectory(home);
            Assert.Equal(SqlWikiHomeState.NoSqlWiki, SqlWikiLayout.Probe(home));
            var sql = Path.Combine(home, SqlWikiLayout.FolderName);
            Directory.CreateDirectory(sql);
            Assert.Equal(SqlWikiHomeState.Partial, SqlWikiLayout.Probe(home));
            File.WriteAllText(Path.Combine(sql, SqlWikiLayout.ConfigFile), "{}");
            Assert.Equal(SqlWikiHomeState.Ready, SqlWikiLayout.Probe(home));
        }
        finally { if (Directory.Exists(home)) Directory.Delete(home, true); }
    }

    [Fact]
    public void QueryRelativePath_uses_forward_slash() =>
        Assert.Equal("queries/m26/a.md", SqlWikiLayout.QueryRelativePath("m26", "a.md"));
}
