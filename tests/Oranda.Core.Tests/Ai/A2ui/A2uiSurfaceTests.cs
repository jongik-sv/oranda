using System.Text.Json.Nodes;
using Oranda.Core.Ai.A2ui;

namespace Oranda.Core.Tests.Ai.A2ui;

/// <summary>화면 상태·값 계산·보내는 메시지·글로 풀기.</summary>
public sealed class A2uiSurfaceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 30, 0, TimeSpan.FromHours(9));

    private static A2uiScope Scope(string data) => new(new A2uiSurface("s", JsonNode.Parse(data)));

    private static string Format(string template, string data = "{}") =>
        Scope(data).Text(new JsonObject { ["@call"] = "formatString", ["args"] = new JsonObject { ["value"] = template } });

    private static JsonNode? Call(string json, string data = "{}") => Scope(data).Evaluate(JsonNode.Parse(json));

    [Theory]
    [InlineData("/", "a/b", "/a/b")]
    [InlineData("/items/2", "name", "/items/2/name")]
    [InlineData("/items/2", "/top", "/top")]
    [InlineData("/items/2", ".", "/items/2")]
    [InlineData("/items/2", "", "/items/2")]
    [InlineData("/", "//user//name/", "/user/name")]
    public void Paths_resolve_from_the_scope(string scope, string path, string expected) =>
        Assert.Equal(expected, A2uiPointer.Resolve(scope, path));

    [Fact]
    public void Writing_creates_the_missing_places_and_null_removes()
    {
        var surface = new A2uiSurface("s");
        Assert.True(surface.Set("/form/rows/1/name", "b"));
        Assert.Equal("""{"form":{"rows":[null,{"name":"b"}]}}""", surface.Data!.Write());
        Assert.True(surface.Set("/form/rows/1/name", null));
        Assert.True(surface.Set("/none/at/all", null));
        Assert.Equal("""{"form":{"rows":[null,{}]}}""", surface.Data!.Write());
        Assert.True(surface.Set("/a~1b", 1));
        Assert.Equal("1", surface.Get("/a~1b").ToDisplay());
        Assert.False(surface.Set("/a~1b/deeper", 2)); // 수 아래에는 쓸 수 없다
        Assert.False(surface.Set("/form/rows/99999999/x", 2)); // 큰 자리로 메모리를 늘리지 못한다
        Assert.True(surface.Set("/", JsonNode.Parse("""{"x":1}""")));
        Assert.Equal("""{"x":1}""", surface.Data!.Write());
    }

    [Theory]
    [InlineData("안녕 ${/user/name}님", "안녕 김철수님")]
    [InlineData("${user/name}", "김철수")]
    [InlineData("\\${/user/name} ${/none}|", "${/user/name} |")]
    [InlineData("${formatNumber(value:${/n}, decimals:1)}", "1,234.5")]
    [InlineData("${formatNumber(value: /n, grouping: false, decimals: 0)}", "1235")]
    [InlineData("${pluralize(value:1, one:'한 건', other:'여러 건')}", "한 건")]
    [InlineData("${formatDate(value:${/d}, format:'yyyy년 M월 d일 (E)')}", "2026년 3월 5일 (목)")]
    [InlineData("${runSql(value:'x')} 끝", "${runSql(value:'x')} 끝")]
    [InlineData("값 ${/user", "값 ${/user")]
    [InlineData("${/user}", "{\"name\":\"김철수\"}")]
    [InlineData("비용 $5 {x}", "비용 $5 {x}")]
    public void Format_string_fills_the_places(string template, string expected)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("ko-KR");
        try
        {
            Assert.Equal(expected, Format(template, """{"user":{"name":"김철수"},"n":1234.5,"d":"2026-03-05"}"""));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Theory]
    [InlineData("""{"@call":"required","args":{"value":{"@path":"/empty"}}}""", false)]
    [InlineData("""{"@call":"required","args":{"value":{"@path":"/list"}}}""", false)]
    [InlineData("""{"@call":"required","args":{"value":{"@path":"/name"}}}""", true)]
    [InlineData("""{"@call":"regex","args":{"value":{"@path":"/name"},"pattern":"^[A-Z]+$"}}""", true)]
    [InlineData("""{"@call":"regex","args":{"value":"abc","pattern":"^[A-Z]+$"}}""", false)]
    [InlineData("""{"@call":"length","args":{"value":{"@path":"/name"},"min":2,"max":4}}""", true)]
    [InlineData("""{"@call":"length","args":{"value":{"@path":"/name"},"max":2}}""", false)]
    [InlineData("""{"@call":"numeric","args":{"value":"12","min":1,"max":12}}""", true)]
    [InlineData("""{"@call":"numeric","args":{"value":"x","min":1}}""", false)]
    [InlineData("""{"@call":"email","args":{"value":"a@example.com"}}""", true)]
    [InlineData("""{"@call":"email","args":{"value":"a@b"}}""", false)]
    [InlineData("""{"@call":"and","args":{"values":[true,{"@call":"required","args":{"value":{"@path":"/name"}}}]}}""", true)]
    [InlineData("""{"@call":"or","args":{"values":[false,{"@path":"/empty"}]}}""", false)]
    [InlineData("""{"@call":"not","args":{"value":{"@path":"/none"}}}""", true)]
    public void Checks_and_logic_give_booleans(string call, bool expected) =>
        Assert.Equal(expected, Call(call, """{"empty":"","list":[],"name":"KING"}""").ToBoolean());

    [Fact]
    public void A_pattern_that_backtracks_forever_gives_up()
    {
        var value = new string('a', 40) + "!";
        var started = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(Call("""{"@call":"regex","args":{"value":"VALUE","pattern":"^(a+)+$"}}""".Replace("VALUE", value, StringComparison.Ordinal)).ToBoolean());
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(20), started.Elapsed.ToString());
    }

    [Theory]
    [InlineData("""{"@call":"formatCurrency","args":{"value":1234.5,"currency":"KRW"}}""", "₩1,235")]
    [InlineData("""{"@call":"formatCurrency","args":{"value":-5,"currency":"usd"}}""", "-$5.00")]
    [InlineData("""{"@call":"formatDate","args":{"value":"2026-12-16T14:05:09","format":"yyyy-MM-dd HH:mm:ss 'at'"}}""", "2026-12-16 14:05:09 at")]
    [InlineData("""{"@call":"formatDate","args":{"value":"아무 날","format":"yyyy"}}""", "아무 날")]
    [InlineData("""{"@call":"pluralize","args":{"value":3,"one":"a","other":"b"}}""", "b")]
    [InlineData("""{"@call":"@index"}""", "")]
    public void Formats(string call, string expected)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(expected, Call(call).ToDisplay());
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Failed_checks_carry_their_message()
    {
        var component = new A2uiComponent("f", "TextField", (JsonObject)JsonNode.Parse("""
            {"@checks":[
              {"condition":{"@call":"required","args":{"value":{"@path":"/v"}}},"message":"꼭 적어 주세요"},
              {"condition":{"@call":"email","args":{"value":{"@path":"/v"}}}},
              {"condition":{"@path":"/state"},"message":"예비"},
              {"condition":{"@call":"not","args":{"value":false}}}
            ]}
            """)!);

        Assert.Equal(
            [new A2uiCheckFailure("required", "꼭 적어 주세요"), new A2uiCheckFailure("email", null), new A2uiCheckFailure("", "만료됨", false)],
            Scope("""{"v":"","state":{"valid":false,"message":"만료됨","severity":"warning"}}""").FailedChecks(component));
    }

    [Fact]
    public void A_later_block_changes_the_same_panel_and_a_new_one_with_the_same_id_closes_it()
    {
        var conversation = new A2uiConversation();
        var first = conversation.Apply("""
            [{"version":"1.0","createSurface":{"surfaceId":"main","components":[{"id":"root","component":"Text","text":{"@path":"/t"}}],"dataModel":{"t":"하나"}}}]
            """);
        var panel = Assert.Single(first.Created);
        var changes = new List<A2uiChange>();
        panel.Changed += changes.Add;

        var second = conversation.Apply("""[{"version":"1.0","updateDataModel":{"surfaceId":"main","path":"/t","value":"둘"}}]""");
        Assert.Empty(second.Created);
        Assert.Same(panel, Assert.Single(second.Updated));
        Assert.Equal("둘", A2uiPlainText.Render(panel));

        var third = conversation.Apply("""[{"version":"1.0","createSurface":{"surfaceId":"main","components":[{"id":"root","component":"Divider"}]}}]""");
        Assert.NotSame(panel, Assert.Single(third.Created));
        Assert.True(panel.IsClosed);
        Assert.Equal([A2uiChange.Data, A2uiChange.Closed], changes);

        conversation.CloseAll();
        Assert.True(third.Created[0].IsClosed);
        Assert.Null(conversation.Find("main"));
    }

    [Fact]
    public void A_block_with_an_error_changes_nothing()
    {
        var conversation = new A2uiConversation();
        var block = conversation.Apply("""
            [{"version":"1.0","createSurface":{"surfaceId":"a","components":[{"id":"root","component":"Divider"}]}},
             {"version":"1.0","updateComponents":{"surfaceId":"a","components":[{"id":"x","component":"Nope"}]}}]
            """);

        Assert.NotNull(block.Error);
        Assert.Empty(block.Created);
        Assert.Null(conversation.Find("a"));
    }

    [Fact]
    public void An_update_for_a_panel_that_was_never_created_creates_it()
    {
        var block = new A2uiConversation().Apply("""[{"version":"1.0","updateComponents":{"surfaceId":"a","components":[{"id":"root","component":"Text","text":"x"}]}}]""");

        Assert.Equal("x", A2uiPlainText.Render(Assert.Single(block.Created)));
    }

    [Fact]
    public void The_press_sends_the_values_of_that_moment()
    {
        var surface = Assert.Single(new A2uiConversation().Apply("""
            [{"version":"1.0","createSurface":{"surfaceId":"main","dataModel":{"rows":[{"id":7,"name":"SMITH"},{"id":8,"name":"KING"}],"tags":["a","b"]},"components":[
              {"id":"root","component":"List","children":{"componentId":"pick","path":"/rows"}},
              {"id":"pick","component":"Button","child":"label","action":{"event":{"name":"pick_row","context":{"id":{"@path":"id"},"no":{"@call":"@index","args":{"offset":1}},"tags":{"@path":"/tags"},"kind":"emp"}}}},
              {"id":"label","component":"Text","text":{"@path":"name"}}]}}]
            """).Created);
        surface.Set("/rows/1/id", 9);

        var sent = A2uiOutbound.Action(surface.Find("pick")!, new A2uiScope(surface).Item("/rows", 1), "KING", Now)!;

        Assert.Equal("KING\nid: 9\nno: 2\ntags: a, b\nkind: emp", sent.Display);
        Assert.Equal(
            sent.Display + "\n\n<a2ui-event>\n"
            + """{"version":"1.0","action":{"name":"pick_row","surfaceId":"main","sourceComponentId":"pick","timestamp":"2026-12-16T00:30:00Z","context":{"id":9,"no":2,"tags":["a","b"],"kind":"emp"}}}"""
            + "\n</a2ui-event>",
            sent.Text);
    }

    [Fact]
    public void An_input_without_a_binding_still_reaches_the_ai()
    {
        var surface = Assert.Single(new A2uiConversation().Apply("""
            [{"version":"1.0","createSurface":{"surfaceId":"main","components":[
              {"id":"root","component":"Column","children":["name","send"]},
              {"id":"name","component":"TextField","label":"이름","value":"처음"},
              {"id":"send","component":"Button","child":"label","action":{"event":{"name":"go","userMessage":"보냅니다"}}},
              {"id":"label","component":"Text","text":"보내기"}]}}]
            """).Created);
        Assert.Equal("이름: 처음\n[보내기]", A2uiPlainText.Render(surface));
        var scope = new A2uiScope(surface);
        Assert.True(surface.Set(scope.BoundPath(surface.Find("name")!["value"])!, "홍길동"));

        var sent = A2uiOutbound.Action(surface.Find("send")!, scope, "보내기", Now)!;

        Assert.Equal("보냅니다\nname: 홍길동", sent.Display);
        Assert.Contains("""{"version":"1.0","surfaces":{"main":{"name":"홍길동"}}}""", sent.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_block_goes_back_with_its_reason()
    {
        var sent = A2uiOutbound.Error(new A2uiError("VALIDATION_FAILED", "Text.text is required.", "main", "/0/createSurface/components/0/text"), "화면을 고쳐 주세요");

        Assert.Equal("화면을 고쳐 주세요", sent.Display);
        Assert.EndsWith(
            """{"version":"1.0","error":{"code":"VALIDATION_FAILED","surfaceId":"main","path":"/0/createSurface/components/0/text","message":"Text.text is required."}}""" + "\n</a2ui-event>",
            sent.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Plain_text_replaces_only_the_blocks()
    {
        const string Answer = """
            고르세요.
            <a2ui-json>[{"version":"1.0","createSurface":{"surfaceId":"m","dataModel":{"on":true,"pick":["b"]},"components":[
              {"id":"root","component":"Card","child":"col"},
              {"id":"col","component":"Column","children":["row","on","pick","tabs"]},
              {"id":"row","component":"Row","children":["a","b"]},
              {"id":"a","component":"Text","text":"왼쪽"},{"id":"b","component":"Text","text":"오른쪽"},
              {"id":"on","component":"CheckBox","label":"켬","value":{"@path":"/on"}},
              {"id":"pick","component":"ChoicePicker","variant":"multipleSelection","options":[{"label":"가","value":"a"},{"label":"나","value":"b"}],"value":{"@path":"/pick"}},
              {"id":"tabs","component":"Tabs","tabs":[{"title":"표","child":"a"},{"title":"없음","child":"missing"}]}]}}]</a2ui-json>
            끝.
            """;

        Assert.Equal("고르세요.\n\n왼쪽  오른쪽\n[x] 켬\n  [ ] 가\n  [x] 나\n[표]\n  왼쪽\n[없음]\n\n끝.", A2uiPlainText.Flatten(Answer));
        Assert.Equal("글 [깨짐]".Replace(" ", "\n\n", StringComparison.Ordinal), A2uiPlainText.Flatten("글\n<a2ui-json>[{]</a2ui-json>", "[깨짐]"));
        Assert.Equal(" 그대로 \n", A2uiPlainText.Flatten(" 그대로 \n"));
    }

    [Fact]
    public void Components_that_point_at_each_other_do_not_loop()
    {
        var surface = Assert.Single(new A2uiConversation().Apply("""
            [{"version":"1.0","createSurface":{"surfaceId":"m","components":[
              {"id":"root","component":"Column","children":["a","a","a","a"]},
              {"id":"a","component":"Column","children":["root","root","t"]},
              {"id":"t","component":"Text","text":"x"}]}}]
            """).Created);

        Assert.True(A2uiPlainText.Render(surface).Length <= A2uiLimits.RenderedComponents * 2);
    }
}
