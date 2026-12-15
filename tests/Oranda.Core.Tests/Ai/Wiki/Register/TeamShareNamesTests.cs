using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

public class TeamShareNamesTests
{
    [Theory]
    [InlineData("홍길동", "홍길동")]
    [InlineData("Hong Gil Dong", "Hong-Gil-Dong")]
    [InlineData("a/b\\c:d~e^f?g*h[i", "abcdefghi")]
    [InlineData("", "user")]
    [InlineData("  ", "user")]
    [InlineData("///", "user")]
    [InlineData("..", "user")]
    [InlineData(".", "user")]
    [InlineData("x.lock", "x")]
    [InlineData("a@{b", "a@b")]
    [InlineData(".hidden", "hidden")]
    public void AuthorSegment(string input, string expected) => Assert.Equal(expected, TeamShareNames.AuthorSegment(input));

    [Fact]
    public void Branch_has_author_date_and_slug()
    {
        var b = TeamShareNames.Branch("홍 길동", new DateOnly(2026, 12, 15), "지난달 공장별 반품 건수");
        Assert.Equal("contrib/홍-길동/20261215-지난달-공장별-반품-건수", b);
        Assert.True(TeamShareNames.IsValidBranch(b));
    }

    [Fact]
    public void Branch_is_valid_for_hostile_question()
    {
        var b = TeamShareNames.Branch("x", new DateOnly(2026, 1, 2), "a..b ~^[x @{y} z.lock");
        Assert.True(TeamShareNames.IsValidBranch(b), b);
    }

    [Theory]
    [InlineData("contrib/kim/20261215-q", true)]
    [InlineData("contrib/홍길동/20261215-반품", true)]
    [InlineData("main", false)]
    [InlineData("contrib/", false)]
    [InlineData("contrib/a..b", false)]
    [InlineData("contrib/a@{b", false)]
    [InlineData("contrib/a.lock", false)]
    [InlineData("contrib/a/", false)]
    [InlineData("contrib//a", false)]
    [InlineData("contrib/a b", false)]
    [InlineData("contrib/a\tb", false)]
    [InlineData("contrib/a~b", false)]
    [InlineData("contrib/a^b", false)]
    [InlineData("contrib/a:b", false)]
    [InlineData("contrib/a?b", false)]
    [InlineData("contrib/a*b", false)]
    [InlineData("contrib/a[b", false)]
    [InlineData("contrib/a\\b", false)]
    [InlineData("contrib/.hidden/x", false)]
    [InlineData("", false)]
    public void IsValidBranch(string name, bool expected) => Assert.Equal(expected, TeamShareNames.IsValidBranch(name));

    [Theory]
    [InlineData("https://gitlab.example.com/grp/proj.git", "https://gitlab.example.com/grp/proj")]
    [InlineData("https://gitlab.example.com/grp/sub/proj", "https://gitlab.example.com/grp/sub/proj")]
    [InlineData("http://192.0.2.10/grp/proj.git", "http://192.0.2.10/grp/proj")]
    [InlineData("git@gitlab.example.com:grp/proj.git", "https://gitlab.example.com/grp/proj")]
    [InlineData("ssh://git@gitlab.example.com:2222/grp/proj.git", "https://gitlab.example.com/grp/proj")]
    [InlineData("ssh://git@gitlab.example.com/grp/proj.git", "https://gitlab.example.com/grp/proj")]
    [InlineData("https://user:pw@gitlab.example.com/grp/proj.git", "https://gitlab.example.com/grp/proj")]
    [InlineData("git@gitlab.example.com:grp/sub/proj.git", "https://gitlab.example.com/grp/sub/proj")]
    public void MergeRequestUrl_forms(string remote, string project)
    {
        var url = TeamShareNames.MergeRequestUrl(remote, "contrib/kim/1", "main", "제목 & 1", "본문\n줄");
        Assert.Equal(project + "/-/merge_requests/new?merge_request[source_branch]=contrib%2Fkim%2F1&merge_request[target_branch]=main"
            + "&merge_request[title]=" + Uri.EscapeDataString("제목 & 1") + "&merge_request[description]=" + Uri.EscapeDataString("본문\n줄"), url);
    }

    [Fact]
    public void MergeRequestUrl_escapes_hash_in_description()
    {
        var url = TeamShareNames.MergeRequestUrl("https://gitlab.example.com/g/p.git", "b", "main", "t", "# 제목");
        Assert.Contains("%23", url);
        Assert.DoesNotContain("#", url);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("/local/path/repo.git")]
    [InlineData("https://gitlab.example.com/onlyone")]
    [InlineData("file:///tmp/x.git")]
    public void MergeRequestUrl_unknown_is_null(string remote) =>
        Assert.Null(TeamShareNames.MergeRequestUrl(remote, "b", "main", "t", "d"));

    [Theory]
    [InlineData("https://user:pw@gitlab.example.com/g/p.git", "https://gitlab.example.com/g/p.git")]
    [InlineData("https://user:p@ss@gitlab.example.com/g/p.git", "https://gitlab.example.com/g/p.git")]
    [InlineData("  https://user:pw@gitlab.example.com/g/p.git", "https://gitlab.example.com/g/p.git")]
    [InlineData("https://token@gitlab.example.com/g/p.git", "https://gitlab.example.com/g/p.git")]
    [InlineData("ssh://git@gitlab.example.com/g/p.git", "ssh://gitlab.example.com/g/p.git")]
    [InlineData("https://gitlab.example.com/g/p.git", "https://gitlab.example.com/g/p.git")]
    [InlineData("git@gitlab.example.com:g/p.git", "git@gitlab.example.com:g/p.git")]
    public void Redact(string input, string expected) => Assert.Equal(expected, TeamShareNames.Redact(input));

    [Theory]
    [InlineData("fatal: https://kim:p@ss@host/x not found", "fatal: https://host/x not found")]
    [InlineData("a https://u:pw@gitlab.example.com/g/p.git b ssh://git@gitlab.example.com/g/p.git", "a https://gitlab.example.com/g/p.git b ssh://gitlab.example.com/g/p.git")]
    [InlineData("no url here, mail kim@example.com", "no url here, mail kim@example.com")]
    [InlineData("https://gitlab.example.com/g/p.git", "https://gitlab.example.com/g/p.git")]
    public void ScrubText(string input, string expected) => Assert.Equal(expected, TeamShareNames.ScrubText(input));

    [Fact]
    public void Redact_removes_a_password_containing_at() => Assert.Equal("https://host/x", TeamShareNames.Redact("https://kim:p@ss@host/x"));
}
