using Oranda.Core.Ai.A2ui;

namespace Oranda.Core.Tests.Ai.A2ui;

/// <summary>블록 JSON 읽기와 검사: 맞으면 메시지, 틀리면 AI 에게 돌려보낼 자리(path)와 까닭.</summary>
public sealed class A2uiReaderTests
{
    private static string Create(string component) =>
        "[{\"version\":\"1.0\",\"createSurface\":{\"surfaceId\":\"s\",\"components\":[" + component + "]}}]";

    [Fact]
    public void Every_message_kind_is_read()
    {
        var read = A2uiReader.Read("""
            [
              {"version":"1.0","createSurface":{"surfaceId":"s","catalogId":"x","sendDataModel":true,"dataModel":{"a":1},"components":[{"id":"root","component":"Text","text":"hi"}]}},
              {"version":"1.0","updateComponents":{"surfaceId":"s","components":[{"id":"root","component":"Divider"}]}},
              {"version":"1.0","updateDataModel":{"surfaceId":"s","path":"/a","value":null}},
              {"version":"1.0","deleteSurface":{"surfaceId":"s"}},
            ]
            """);

        Assert.Null(read.Error);
        var create = Assert.IsType<A2uiCreateSurface>(read.Messages[0]);
        Assert.True(create.SendDataModel);
        Assert.Equal("Text", Assert.Single(create.Components).Type);
        Assert.Equal("Divider", Assert.Single(Assert.IsType<A2uiUpdateComponents>(read.Messages[1]).Components).Type);
        Assert.Equal(new A2uiUpdateDataModel("s", "/a", null), read.Messages[2]);
        Assert.Equal(new A2uiDeleteSurface("s"), read.Messages[3]);
    }

    [Fact]
    public void A_single_message_needs_no_array() =>
        Assert.IsType<A2uiDeleteSurface>(Assert.Single(A2uiReader.Read("""{"deleteSurface":{"surfaceId":"s"}}""").Messages));

    [Theory]
    [InlineData("[{\"version\":", A2uiError.InvalidJson, null)]
    [InlineData("[{\"deleteSurface\":{\"surfaceId\":\"a\",\"surfaceId\":\"b\"}}]", A2uiError.InvalidJson, null)]
    [InlineData("[]", A2uiError.ValidationFailed, "/")]
    [InlineData("[1]", A2uiError.ValidationFailed, "/0")]
    [InlineData("[{\"version\":\"0.9\",\"deleteSurface\":{\"surfaceId\":\"s\"}}]", A2uiError.ValidationFailed, "/0/version")]
    [InlineData("[{\"version\":\"1.0\"}]", A2uiError.ValidationFailed, "/0")]
    [InlineData("[{\"version\":\"1.0\",\"deleteSurface\":{}}]", A2uiError.ValidationFailed, "/0/deleteSurface/surfaceId")]
    [InlineData("[{\"version\":\"1.0\",\"updateDataModel\":{\"surfaceId\":\"s\"}}]", A2uiError.ValidationFailed, "/0/updateDataModel/value")]
    [InlineData("[{\"version\":\"1.0\",\"updateComponents\":{\"surfaceId\":\"s\",\"components\":[]}}]", A2uiError.ValidationFailed, "/0/updateComponents/components")]
    [InlineData("[{\"version\":\"1.0\",\"callRendererFunction\":{\"functionCallId\":\"1\"}}]", A2uiError.ValidationFailed, "/0/callRendererFunction")]
    public void A_wrong_message_is_refused_with_its_place(string json, string code, string? path)
    {
        var read = A2uiReader.Read(json);

        Assert.Empty(read.Messages);
        Assert.Equal((code, path), (read.Error!.Code, read.Error.Path));
    }

    [Theory]
    [InlineData("{\"component\":\"Text\",\"text\":\"a\"}", "id")]
    [InlineData("{\"id\":\"root\",\"component\":\"Surface\"}", "component")]
    [InlineData("{\"id\":\"root\",\"component\":\"Chart\"}", "component")]
    [InlineData("{\"id\":\"root\",\"component\":\"Text\"}", "text")]
    [InlineData("{\"id\":\"root\",\"component\":\"Text\",\"text\":{\"path\":\"/a\"}}", "text")]
    [InlineData("{\"id\":\"root\",\"component\":\"Row\",\"children\":\"a\"}", "children")]
    [InlineData("{\"id\":\"root\",\"component\":\"Card\",\"child\":[\"a\"]}", "child")]
    [InlineData("{\"id\":\"root\",\"component\":\"Tabs\",\"tabs\":[]}", "tabs")]
    [InlineData("{\"id\":\"root\",\"component\":\"Button\",\"child\":\"a\",\"action\":{\"name\":\"go\"}}", "action")]
    [InlineData("{\"id\":\"root\",\"component\":\"Button\",\"child\":\"a\",\"action\":{\"functionCall\":{\"@call\":\"required\",\"args\":{\"value\":1}}}}", "action")]
    [InlineData("{\"id\":\"root\",\"component\":\"ChoicePicker\",\"options\":[\"a\"],\"value\":[]}", "options")]
    [InlineData("{\"id\":\"root\",\"component\":\"Slider\",\"value\":1}", "max")]
    [InlineData("{\"id\":\"root\",\"component\":\"TextField\",\"label\":\"비밀번호\",\"value\":\"\",\"variant\":\"obscured\"}", "variant")]
    [InlineData("{\"id\":\"root\",\"component\":\"TextField\",\"label\":\"a\",\"@checks\":[{\"message\":\"x\"}]}", "@checks")]
    public void A_wrong_component_is_refused_with_its_property(string component, string property)
    {
        var error = A2uiReader.Read(Create(component)).Error;

        Assert.Equal(A2uiError.ValidationFailed, error!.Code);
        Assert.Equal("/0/createSurface/components/0/" + property, error.Path);
    }

    [Theory]
    [InlineData("{\"@call\":\"runSql\",\"args\":{}}", "Unknown function")]
    [InlineData("{\"@call\":\"openUrl\",\"args\":{\"url\":\"https://example.com\"}}", "Button action")]
    [InlineData("{\"@call\":\"formatDate\",\"args\":{\"value\":\"2026-01-01\"}}", "args.format")]
    [InlineData("{\"@call\":\"regex\",\"args\":{\"value\":\"a\",\"pattern\":\"(a)\\\\1\"}}", "regex pattern")]
    [InlineData("{\"@call\":\"regex\",\"args\":{\"value\":\"a\",\"pattern\":\"(\"}}", "regex pattern")]
    public void A_wrong_function_call_is_refused(string call, string reason)
    {
        var error = A2uiReader.Read(Create("{\"id\":\"root\",\"component\":\"Text\",\"text\":" + call + "}")).Error;

        Assert.Contains(reason, error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_hint_or_property_does_not_stop_the_panel()
    {
        var read = A2uiReader.Read(Create("{\"id\":\"root\",\"component\":\"Column\",\"children\":[],\"justify\":\"wide\",\"color\":\"red\"}"));

        Assert.Null(read.Error);
    }

    [Fact]
    public void Limits_are_kept()
    {
        var many = string.Join(',', Enumerable.Range(0, A2uiLimits.Components + 1).Select(i => "{\"id\":\"c" + i + "\",\"component\":\"Divider\"}"));
        Assert.Equal(A2uiError.LimitExceeded, A2uiReader.Read(Create(many)).Error!.Code);
        Assert.Equal(A2uiError.LimitExceeded, A2uiReader.Read(new string(' ', A2uiLimits.BlockCharacters + 1)).Error!.Code);
        Assert.Equal(A2uiError.InvalidJson, A2uiReader.Read(new string('[', 5_000)).Error!.Code); // 깊이 한도
    }

    [Fact]
    public void The_prompt_names_every_component_and_function_and_its_example_is_valid()
    {
        foreach (var name in A2uiCatalog.ComponentNames)
        {
            Assert.Contains(name + "{", A2uiPrompt.Rules, StringComparison.Ordinal);
        }

        foreach (var name in A2uiCatalog.FunctionNames)
        {
            Assert.Contains(name, A2uiPrompt.Rules, StringComparison.Ordinal);
        }

        var example = A2uiPrompt.Rules[A2uiPrompt.Rules.IndexOf("Example:", StringComparison.Ordinal)..];
        var block = Assert.Single(A2uiSplitter.Split(example), p => p.IsBlock);
        var applied = new A2uiConversation().Apply(block.Json!);
        Assert.Null(applied.Error);
        Assert.Equal(
            "부서\n  (•) 영업\n  ( ) 연구\n입사일부터: 2026-01-01\n[이 조건으로 SQL 만들기]",
            A2uiPlainText.Render(Assert.Single(applied.Created)));
    }
}
