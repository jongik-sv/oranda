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
        Assert.Contains("(" + page.Url + "#위)", text); // 답에 옮겨 적어도 열린다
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

    private const string Repeated = "---\ntitle: t\n---\n## 여는 곳\n가\n## 세션\n### 여는 곳\n나\n#### 여는 곳\n다\n```md\n## 여는 곳\n```\n## 락\n### 여는 곳\n라\n### 닫는 곳\n마\n";

    /// <summary>사이트(github-slugger)는 쪽의 모든 제목을 순서대로 세어 되풀이되는 앵커에 -1, -2 를 붙인다. h4 도 세고 코드 블록 안은 세지 않는다.</summary>
    [Fact]
    public void Repeated_headings_get_the_anchors_of_the_site()
    {
        var page = ManualLibrary.Parse("a/b", Repeated);

        Assert.Equal(["여는-곳", "세션", "여는-곳-1", "락", "여는-곳-3", "닫는-곳"], page.Sections.Select(s => s.Anchor));
        Assert.Equal(OrandaManual.BaseUrl + "/a/b/#여는-곳-3", page.Sections[4].Url);
        Assert.Equal([null, null, "세션", null, "락", "락"], page.Sections.Select(s => s.Parent));
    }

    /// <summary>번호를 붙인 글이 이미 있는 제목과 같으면 다음 번호로 간다(github-slugger 와 같다).</summary>
    [Fact]
    public void A_numbered_anchor_skips_a_heading_that_already_has_it()
    {
        var page = ManualLibrary.Parse("a/b", "---\ntitle: t\n---\n## 절\n가\n## 절 1\n나\n## 절\n다\n## 절 1\n라\n");

        Assert.Equal(["절", "절-1", "절-2", "절-1-1"], page.Sections.Select(s => s.Anchor));
    }

    [Fact]
    public void Every_section_has_its_own_anchor_and_its_own_name()
    {
        foreach (var page in ManualLibrary.Pages)
        {
            var sections = page.Sections.Where(s => s.Level > 1).ToList();
            Assert.Equal(sections.Count, sections.Select(s => s.Anchor).Distinct(StringComparer.Ordinal).Count());
            foreach (var section in sections)
            {
                Assert.Same(section, Assert.Single(ManualLibrary.FindSections(page, ManualLibrary.NameOf(page, section))));
                Assert.Same(section, Assert.Single(ManualLibrary.FindSections(page, "#" + section.Anchor)));
            }
        }
    }

    [Fact]
    public void A_title_finds_every_section_that_has_it_and_a_name_or_an_anchor_finds_one()
    {
        var page = ManualLibrary.Parse("a/b", Repeated);

        Assert.Equal(["가", "나", "라"], ManualLibrary.FindSections(page, " 여는 곳 ").Select(s => s.Text[..1]));
        Assert.Equal("#여는-곳", ManualLibrary.NameOf(page, page.Sections[0]));
        Assert.Equal("세션 > 여는 곳", ManualLibrary.NameOf(page, page.Sections[2]));
        Assert.Equal("닫는 곳", ManualLibrary.NameOf(page, page.Sections[5])); // 하나뿐인 제목은 제목 그대로
        Assert.Same(page.Sections[4], Assert.Single(ManualLibrary.FindSections(page, "락 > 여는 곳")));
        Assert.Same(page.Sections[2], Assert.Single(ManualLibrary.FindSections(page, "여는-곳-1")));
        Assert.Same(page.Sections[0], Assert.Single(ManualLibrary.FindSections(page, "#여는-곳")));
        Assert.Empty(ManualLibrary.FindSections(page, "없는 절"));
        Assert.Empty(ManualLibrary.FindSections(page, "#"));
    }

    [Fact]
    public void Only_mdx_statements_are_dropped_not_prose_that_starts_with_import_or_export()
    {
        var page = ManualLibrary.Parse("a", "---\ntitle: t\n---\n## 절\nimport X from '../x.astro'\nimport { A, B } from \"y\";\nimport 'z.css'\nexport const meta = 1;\nexport default Foo;\nimport 하면 데이터가 들어온다\nexport 버튼은 오른쪽에 있다\nimport data from the file is fine\n```js\nimport X from 'x'\n```\n");

        var text = page.Sections[0].Text;
        Assert.DoesNotContain("astro", text);
        Assert.DoesNotContain("z.css", text);
        Assert.DoesNotContain("meta", text);
        Assert.DoesNotContain("Foo", text);
        Assert.Contains("import 하면 데이터가 들어온다", text);
        Assert.Contains("export 버튼은 오른쪽에 있다", text);
        Assert.Contains("import data from the file is fine", text);
        Assert.Contains("import X from 'x'", text);
    }

    [Fact]
    public void Wrapper_component_tags_are_dropped_and_the_markdown_they_wrap_is_kept()
    {
        var page = ManualLibrary.Parse("a", "---\ntitle: t\n---\n<WikiFlow>\n<Band hero>\n\n첫 글\n\n<Figure name=\"ask\">\n\n그림 설명\n\n</Figure>\n</Band>\n## 절\n<Three>\n<Col tone=\"teal\">\n\n- 항목\n\n</Col>\n</Three>\n<Card title=\"x\">글이 같은 줄에 있다</Card>\n<Ctrl> 를 누른다\n</WikiFlow>\n");

        var all = string.Join("\n", page.Sections.Select(s => s.Text));
        Assert.DoesNotContain("Band", all);
        Assert.DoesNotContain("Figure", all);
        Assert.DoesNotContain("Col", all);
        Assert.DoesNotContain("WikiFlow", all);
        Assert.Contains("첫 글", all);
        Assert.Contains("그림 설명", all);
        Assert.Contains("- 항목", all);
        Assert.Contains("<Card title=\"x\">글이 같은 줄에 있다</Card>", all);
        Assert.Contains("<Ctrl> 를 누른다", all);
    }

    [Fact]
    public void No_published_page_leaves_a_component_tag_line_in_the_text_for_the_assistant()
    {
        var leaks = ManualLibrary.Pages
            .SelectMany(p => p.Sections.SelectMany(s => s.Text.Split('\n').Select(line => (p.Page, line))))
            .Where(x => System.Text.RegularExpressions.Regex.IsMatch(x.line, @"^\s*</?[A-Z][\w.]*(?:\s[^>]*)?/?>\s*$"))
            .Select(x => $"{x.Page}: {x.line}")
            .ToList();

        Assert.True(leaks.Count == 0, string.Join(Environment.NewLine, leaks));
    }

    [Fact]
    public void A_relative_link_keeps_its_escapes_and_its_korean()
    {
        var page = ManualLibrary.Parse("settings/options", "---\ntitle: t\n---\n## 절\n[a](../my%20page/#배치-1) [b](../한글/쪽/) [c](x.png?a=1&b=2)\n");

        var text = page.Sections[0].Text;
        Assert.Contains("(https://jongik-sv.github.io/oranda/settings/my%20page/#배치-1)", text);
        Assert.Contains("(https://jongik-sv.github.io/oranda/settings/한글/쪽/)", text);
        Assert.Contains("?a=1&b=2)", text);
    }

    [Fact]
    public void An_inline_picture_keeps_only_its_text_and_is_not_rewritten_as_a_link()
    {
        var page = ManualLibrary.Parse("a/b", "---\ntitle: t\n---\n## 절\n앞 ![설명](rel.png) 뒤\n앞 ![](rel2.png) 뒤 [링크](../c/)\n");

        var text = page.Sections[0].Text;
        Assert.Contains("앞 설명 뒤", text);
        Assert.Contains("앞  뒤 [링크](https://jongik-sv.github.io/oranda/a/c/)", text);
        Assert.DoesNotContain("rel", text);
        Assert.DoesNotContain("![", text);
    }

    [Theory]
    [InlineData("글자 크기 바꾸기", "settings/options", "테마와 글자 크기 바꾸기")]
    [InlineData("단축키 바꾸기", "settings/shortcuts", "단축키 바꾸기")]
    [InlineData("Lock 모니터", "tools/monitor", "Lock 모니터")]
    [InlineData("AI가 만든 화면에서 단추 누르기", "ai/chat", "AI가 만든 화면")]
    [InlineData("AI 가 창의 단추를 대신 눌러 주나요", "ai/chat", "창의 단추를 눌러 달라고 하기")]
    [InlineData("AI가 화면을 그리게 하기 끄기", "ai/models", "그 밖의 항목")]
    public void Real_questions_find_their_page_and_section_first(string question, string page, string heading)
    {
        var index = new TextSearchIndex<ManualSection>(ManualLibrary.Pages.SelectMany(p => p.Sections)
            .Select(s => new SearchDocument<ManualSection>(s, [s.Heading, s.PageTitle], [], s.Text)));

        var top = index.Search(question, 5)[0].Item;

        Assert.Equal((page, heading), (top.Page, top.Heading));
    }
}
