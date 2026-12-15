using System.Globalization;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Tests.Ai.Wiki.Register;

/// <summary>등록 파일 이름 슬러그.</summary>
public class QuerySlugTests
{
    [Theory]
    [InlineData("지난달 공장별 반품 건수", "지난달-공장별-반품-건수")]
    [InlineData("a/b:c*d?\"e<f>g|h", "abcdefgh")]
    [InlineData("  여러   칸  ", "여러-칸")]
    [InlineData("CON", "CON-q")]
    [InlineData("nul.", "nul-q")]
    [InlineData("???", "query")]
    [InlineData("a - b", "a-b")]
    [InlineData("a -/- b", "a-b")]
    public void Make_cleans(string q, string expected) => Assert.Equal(expected, QuerySlug.Make(q));

    [Fact]
    public void Make_cuts_at_30_text_elements_without_splitting_pairs()
    {
        var slug = QuerySlug.Make(string.Concat(Enumerable.Repeat("😀", 40)));
        Assert.Equal(30, new StringInfo(slug).LengthInTextElements);
        Assert.Equal(60, slug.Length);
        for (var i = 0; i < slug.Length; i++)
        {
            if (char.IsHighSurrogate(slug[i])) { Assert.True(char.IsLowSurrogate(slug[i + 1])); i++; }
            else Assert.False(char.IsLowSurrogate(slug[i]));
        }

        // "가" + 결합 문자(U+0301) 는 한 글자.
        var combined = QuerySlug.Make(string.Concat(Enumerable.Repeat("가́", 40)));
        Assert.Equal(30, new StringInfo(combined).LengthInTextElements);
        Assert.Equal(60, combined.Length);
    }

    [Fact]
    public void UniqueFileName_appends_suffix()
    {
        var dir = Path.Combine(Path.GetTempPath(), "oranda-slug-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Equal("a.md", QuerySlug.UniqueFileName(dir, "a"));
            File.WriteAllText(Path.Combine(dir, "a.md"), "");
            File.WriteAllText(Path.Combine(dir, "a-2.md"), "");
            Assert.Equal("a-3.md", QuerySlug.UniqueFileName(dir, "a"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
