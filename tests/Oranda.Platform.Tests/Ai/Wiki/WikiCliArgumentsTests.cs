using Oranda.Core.Ai.Wiki;
using Oranda.Platform.Ai.Wiki;

namespace Oranda.Platform.Tests.Ai.Wiki;

public class WikiCliArgumentsTests
{
    public static TheoryData<WikiMode, WikiToolProfile> ModesAndProfiles()
    {
        var data = new TheoryData<WikiMode, WikiToolProfile>();
        foreach (var mode in Enum.GetValues<WikiMode>())
        {
            foreach (var profile in Enum.GetValues<WikiToolProfile>())
            {
                data.Add(mode, profile);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ModesAndProfiles))]
    public void Read_directories_never_come_with_the_skill_or_task_tools(WikiMode mode, WikiToolProfile profile)
    {
        // --add-dir 폴더의 스킬은 이름이 바뀌어 보이지만 Skill 도구(·하위 에이전트 Task)를 주지 않으므로 AI 가 부를 수 없다.
        var args = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", mode, Profile: profile, ReadDirectories: ["/w/personal", "/w/ref"])).ToList();

        foreach (var option in new[] { "--tools", "--allowedTools" })
        {
            var index = args.IndexOf(option);
            Assert.True(index >= 0, option);
            var tools = args[index + 1].Split(',');
            Assert.DoesNotContain("Skill", tools);
            Assert.DoesNotContain("Task", tools);
            Assert.DoesNotContain("Agent", tools);
        }

        Assert.Equal(2, args.Count(a => a == "--add-dir"));
    }

    [Fact]
    public void Skill_mode_turns_on_file_and_shell_tools_and_blocks_only_the_web()
    {
        var arguments = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Skill));

        Assert.Equal(
            [
                "-p", "--setting-sources", "project", "--mcp-config", "run/mcp.json", "--strict-mcp-config",
                "--tools", "Read,Grep,Glob,Bash,Write", "--allowedTools", "Read,Grep,Glob,Bash,Write",
                "--output-format", "stream-json", "--input-format", "stream-json", "--verbose",
                "--disallowedTools", "WebFetch", "WebSearch",
            ],
            arguments);
    }

    [Fact]
    public void An_attachment_folder_is_added_before_the_variadic_disallowed_list_without_new_tools()
    {
        var arguments = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Index, AddDirectory: "run/files"));

        var index = arguments.ToList().IndexOf("--add-dir");
        Assert.Equal("run/files", arguments[index + 1]);
        Assert.True(index < arguments.ToList().IndexOf("--disallowedTools"));
        Assert.Contains("Read,Grep,Glob", arguments);
        Assert.DoesNotContain("--add-dir", WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Index)));
    }

    [Fact]
    public void Index_mode_reads_only()
    {
        var arguments = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Index));

        Assert.Equal(
            [
                "-p", "--setting-sources", "project", "--mcp-config", "run/mcp.json", "--strict-mcp-config",
                "--tools", "Read,Grep,Glob", "--allowedTools", "Read,Grep,Glob",
                "--output-format", "stream-json", "--input-format", "stream-json", "--verbose",
                "--disallowedTools", "Bash", "Write", "Edit", "WebFetch", "WebSearch",
            ],
            arguments);
    }

    [Fact]
    public void Model_effort_and_resume_come_before_the_variadic_disallowed_list()
    {
        var arguments = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Index, "sonnet", "HIGH", "sid-1"));

        var tail = arguments.SkipWhile(a => a != "--verbose").ToList();
        Assert.Equal(
            ["--verbose", "--model", "sonnet", "--effort", "high", "--resume", "sid-1", "--disallowedTools", "Bash", "Write", "Edit", "WebFetch", "WebSearch"],
            tail);
    }

    [Theory]
    [InlineData("")]
    [InlineData("turbo")]
    public void Unknown_effort_and_blank_model_are_left_to_the_cli_default(string value)
    {
        var arguments = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Skill, Model: value, Effort: value));

        Assert.DoesNotContain("--effort", arguments);
        if (value.Length == 0)
        {
            Assert.DoesNotContain("--model", arguments);
        }

        Assert.DoesNotContain("--resume", arguments);
    }

    [Fact]
    public void Skill_and_index_arguments_unchanged()
    {
        // Task 6 이전 Build 출력(글자 그대로).
        Assert.Equal(
            [
                "-p", "--setting-sources", "project", "--mcp-config", "run/mcp.json", "--strict-mcp-config",
                "--tools", "Read,Grep,Glob,Bash,Write", "--allowedTools", "Read,Grep,Glob,Bash,Write",
                "--output-format", "stream-json", "--input-format", "stream-json", "--verbose",
                "--disallowedTools", "WebFetch", "WebSearch",
            ],
            WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Skill, Profile: WikiToolProfile.FromMode)));
        Assert.Equal(
            [
                "-p", "--setting-sources", "project", "--mcp-config", "run/mcp.json", "--strict-mcp-config",
                "--tools", "Read,Grep,Glob", "--allowedTools", "Read,Grep,Glob",
                "--output-format", "stream-json", "--input-format", "stream-json", "--verbose",
                "--disallowedTools", "Bash", "Write", "Edit", "WebFetch", "WebSearch",
            ],
            WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Index)));
    }

    [Fact]
    public void Ingest_profile_tools()
    {
        var arguments = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Index, Profile: WikiToolProfile.Ingest)).ToList();

        Assert.Equal("Read,Grep,Glob,Edit,Write", arguments[arguments.IndexOf("--tools") + 1]);
        Assert.Equal("Read,Grep,Glob,Edit,Write", arguments[arguments.IndexOf("--allowedTools") + 1]);
        Assert.Equal(["--disallowedTools", "Bash", "WebFetch", "WebSearch"], arguments.SkipWhile(a => a != "--disallowedTools"));
    }

    [Fact]
    public void ReadOnly_profile_tools()
    {
        var arguments = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", WikiMode.Skill, Profile: WikiToolProfile.ReadOnly)).ToList();

        Assert.Equal("Read,Grep,Glob", arguments[arguments.IndexOf("--tools") + 1]);
        var disallowed = arguments.SkipWhile(a => a != "--disallowedTools").ToList();
        Assert.Contains("Write", disallowed);
        Assert.Contains("Edit", disallowed);
        Assert.Contains("Bash", disallowed);
    }

    /// <summary>앱 도구를 붙인 대화 위키 차례(설계 2026-12-18 §B): 허락 목록에만 orandactl 을 더한다. --tools 는 내장 도구만이라 그대로다.</summary>
    [Theory]
    [InlineData(WikiMode.Skill, "Read,Grep,Glob,Bash,Write")]
    [InlineData(WikiMode.Index, "Read,Grep,Glob")]
    public void App_tools_add_orandactl_to_the_allowed_list_only(WikiMode mode, string tools)
    {
        var withApp = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", mode, AppTools: true)).ToList();
        var without = WikiCliArguments.Build(new WikiCliInvocation("run/mcp.json", mode)).ToList();

        Assert.Equal(tools, withApp[withApp.IndexOf("--tools") + 1]);
        Assert.Equal(tools + ",mcp__orandactl", withApp[withApp.IndexOf("--allowedTools") + 1]);
        Assert.Equal(tools, without[without.IndexOf("--allowedTools") + 1]);
        Assert.DoesNotContain(without, a => a.Contains("orandactl", StringComparison.Ordinal));
        Assert.Equal(without.SkipWhile(a => a != "--disallowedTools"), withApp.SkipWhile(a => a != "--disallowedTools"));
        Assert.Contains("--strict-mcp-config", withApp);
    }

    [Fact]
    public void Read_directories_add_dirs_before_disallowed()
    {
        var arguments = WikiCliArguments.Build(new WikiCliInvocation(
            "run/mcp.json", WikiMode.Index, AddDirectory: "run/files", Profile: WikiToolProfile.ReadOnly, ReadDirectories: ["/w/team", "/w/my ref/한글"])).ToList();

        var first = arguments.IndexOf("--add-dir");
        Assert.Equal(["--add-dir", "run/files", "--add-dir", "/w/team", "--add-dir", "/w/my ref/한글"], arguments.Skip(first).Take(6));
        Assert.True(arguments.LastIndexOf("--add-dir") < arguments.IndexOf("--disallowedTools"));
    }
}
