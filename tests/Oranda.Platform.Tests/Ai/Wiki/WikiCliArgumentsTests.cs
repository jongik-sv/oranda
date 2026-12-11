using Oranda.Core.Ai.Wiki;
using Oranda.Platform.Ai.Wiki;

namespace Oranda.Platform.Tests.Ai.Wiki;

public class WikiCliArgumentsTests
{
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
}
