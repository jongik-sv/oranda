using Oranda.Core.Ai.Wiki;

namespace Oranda.Core.Tests.Ai.Wiki;

/// <summary>위키 실행 자식의 Python 인코딩 변수 규칙(Windows cp949 콘솔에서 Python 도구가 한글 출력으로 죽던 문제).</summary>
public class WikiRunEncodingTests
{
    [Fact]
    public void Without_parent_values_the_child_gets_utf8()
    {
        var variables = WikiRunEncoding.Resolve(_ => null);

        Assert.Equal(
            [new WikiRunVariable("PYTHONUTF8", "1", false), new WikiRunVariable("PYTHONIOENCODING", "utf-8", false)],
            variables);
    }

    [Fact]
    public void Values_the_user_set_are_kept_as_they_are()
    {
        var parent = new Dictionary<string, string>(StringComparer.Ordinal) { ["PYTHONUTF8"] = "0", ["PYTHONIOENCODING"] = "cp949" };

        var variables = WikiRunEncoding.Resolve(name => parent.GetValueOrDefault(name));

        Assert.Equal(
            [new WikiRunVariable("PYTHONUTF8", "0", true), new WikiRunVariable("PYTHONIOENCODING", "cp949", true)],
            variables);
    }

    [Fact]
    public void An_empty_value_counts_as_not_set()
    {
        var parent = new Dictionary<string, string>(StringComparer.Ordinal) { ["PYTHONUTF8"] = string.Empty };

        var variables = WikiRunEncoding.Resolve(name => parent.GetValueOrDefault(name));

        Assert.Equal(new WikiRunVariable("PYTHONUTF8", "1", false), variables[0]);
        Assert.Equal(new WikiRunVariable("PYTHONIOENCODING", "utf-8", false), variables[1]);
    }

    [Fact]
    public void A_missing_lookup_is_refused()
    {
        Assert.Throws<ArgumentNullException>(() => WikiRunEncoding.Resolve(null!));
    }
}
