using Oranda.Core.Ai.Manual;

namespace Oranda.Core.Tests.Ai.Manual;

/// <summary>포함 리소스로 넣은 매뉴얼 본문(<see cref="ManualLibrary"/>): 쪽 집합, 절 나누기, 링크·그림 처리.</summary>
public sealed class ManualLibraryTests
{
    [Fact]
    public void Pages_have_the_same_urls_as_the_generated_index()
    {
        var expected = OrandaManual.All.Select(e => e.Url).Order(StringComparer.Ordinal);
        var actual = ManualLibrary.Pages.Select(p => p.Url).Order(StringComparer.Ordinal);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Options_page_has_the_known_sections()
    {
        var page = ManualLibrary.FindPage("settings/options");
        Assert.NotNull(page);
        Assert.Equal("설정", page.Title);
        foreach (var heading in new[] { "탭 목록", "일반", "실행" })
        {
            var section = ManualLibrary.FindSection("settings/options", heading);
            Assert.NotNull(section);
            Assert.Equal(OrandaManual.BaseUrl + "/settings/options/#" + OrandaManual.Anchor(heading), section.Url);
        }

        Assert.Equal(3, ManualLibrary.FindSection("settings/options", "일반")!.Level);
        Assert.Equal(2, ManualLibrary.FindSection("settings/options", "탭 목록")!.Level);
        Assert.Contains("### 일반", ManualLibrary.FindSection("settings/options", "탭 목록")!.Text);
    }

    [Fact]
    public void Missing_page_or_section_gives_null()
    {
        Assert.Null(ManualLibrary.FindPage("nope/none"));
        Assert.Null(ManualLibrary.FindSection("settings/options", "없는 절"));
    }

    [Fact]
    public void Index_pages_use_their_folder_as_page_key()
    {
        Assert.NotNull(ManualLibrary.FindPage("manual"));
    }

    [Fact]
    public void Heading_inside_a_code_block_is_not_a_section()
    {
        var page = ManualLibrary.Parse("a/b", "---\ntitle: 제목\ndescription: 설명\n---\n\n소개\n\n## 진짜\n\n````markdown\n## x\n```sql\n## y\n```\n````\n\n## 다음\n끝\n");

        Assert.Equal(["제목", "진짜", "다음"], page.Sections.Select(s => s.Heading));
        Assert.Contains("## x", page.Sections[1].Text);
    }

    [Fact]
    public void Intro_front_matter_and_images_are_handled()
    {
        var page = ManualLibrary.Parse("a/b", "---\ntitle: '제목'\ndescription: 설명\nsidebar:\n  order: 1\n---\n\n앞글\n\n![그림](../../../assets/x.png)\n\n## 절\n본문\n");

        var intro = page.Sections[0];
        Assert.Equal(("제목", 1, OrandaManual.BaseUrl + "/a/b/"), (intro.Heading, intro.Level, intro.Url));
        Assert.Equal("앞글", intro.Text);
        Assert.DoesNotContain("![", page.Sections[1].Text);
        Assert.DoesNotContain("title:", intro.Text);
        Assert.Equal("설명", page.Description);
    }

    [Fact]
    public void Relative_links_become_public_urls()
    {
        var page = ManualLibrary.Parse("settings/options", "---\ntitle: t\n---\n\n## 절\n[단축키](../shortcuts/) 와 [절](../layout/#배치) 와 [밖](https://example.com/x) 와 [위](#위)\n");

        var text = page.Sections[0].Text;
        Assert.Contains("[단축키](https://jongik-sv.github.io/oranda/settings/shortcuts/)", text);
        Assert.Contains("(https://jongik-sv.github.io/oranda/settings/layout/#배치)", text);
        Assert.Contains("(https://example.com/x)", text);
        Assert.Contains("(#위)", text);
    }

    [Fact]
    public void H2_text_includes_h3_text_and_h3_has_its_own()
    {
        var page = ManualLibrary.Parse("a", "---\ntitle: t\n---\n## 큰\n앞\n### 작은\n안\n## 다른\n뒤\n");

        var big = page.Sections.Single(s => s.Heading == "큰");
        var small = page.Sections.Single(s => s.Heading == "작은");
        Assert.Contains("안", big.Text);
        Assert.Equal(3, small.Level);
        Assert.Equal("안", small.Text);
        Assert.DoesNotContain("뒤", big.Text);
    }

    [Fact]
    public void Real_manual_sections_can_be_searched()
    {
        var index = new TextSearchIndex<ManualSection>(ManualLibrary.Pages.SelectMany(p => p.Sections)
            .Select(s => new SearchDocument<ManualSection>(s, [s.Heading, s.PageTitle], [], s.Text)));

        var hits = index.Search("글자 크기 바꾸기", 5);

        Assert.Contains(hits, h => h.Item.Page == "settings/options");
    }
}
