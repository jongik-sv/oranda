using Oranda.Platform.Ai.Cli;

namespace Oranda.Platform.Tests.Ai.Cli;

/// <summary>로그인 셸 PATH 읽기·합치기와 자식 PATH 조합. 실제 셸은 띄우지 않는다(가짜 실행기).</summary>
public sealed class LoginShellPathTests
{
    private static readonly char Sep = Path.PathSeparator;

    // 실행 파일 폴더 기대값은 실제 코드와 같은 API 로 만든다(Windows 의 GetDirectoryName 은 구분자를 바꾼다).
    private static readonly string Claude = "/opt/homebrew/bin/claude";
    private static readonly string ClaudeDir = Path.GetDirectoryName(Claude)!;

    private static string Join(params string[] entries) => string.Join(Sep, entries);

    // ---- 합치기

    [Fact]
    public void Merge_puts_login_entries_first_then_only_the_missing_current_entries()
    {
        var login = Join("/Users/u/.local/bin", "/Users/u/bin", "/usr/local/bin", "/usr/bin", "/bin", "/opt/homebrew/bin");
        var current = Join("/usr/bin", "/bin", "/usr/sbin", "/sbin");

        Assert.Equal(
            Join("/Users/u/.local/bin", "/Users/u/bin", "/usr/local/bin", "/usr/bin", "/bin", "/opt/homebrew/bin", "/usr/sbin", "/sbin"),
            LoginShellPath.Merge(login, current));
    }

    [Fact]
    public void Merge_drops_empty_entries_and_duplicates_inside_either_side()
    {
        var login = "/a" + Sep + Sep + "/b" + Sep + "/a" + Sep;
        var current = Sep + "/b" + Sep + "/c" + Sep + "/c";

        Assert.Equal(Join("/a", "/b", "/c"), LoginShellPath.Merge(login, current));
        Assert.Equal("/x", LoginShellPath.Merge(null, "/x"));
        Assert.Equal(string.Empty, LoginShellPath.Merge(null, null));
    }

    // ---- 표지 사이 꺼내기

    [Fact]
    public void Extract_reads_between_the_markers_ignoring_rc_noise_before_and_after()
    {
        var output = "Last login: today\r\nwelcome to zsh\nB\n/usr/local/bin:/usr/bin\r\nE\nmotd after\n";

        Assert.Equal("/usr/local/bin:/usr/bin", LoginShellPath.Extract(output, "B", "E"));
    }

    [Fact]
    public void Extract_returns_null_without_both_markers_or_with_nothing_between_them()
    {
        Assert.Null(LoginShellPath.Extract("noise\nB\n/usr/bin\n", "B", "E")); // 끝 표지 없음(중간에 끊김)
        Assert.Null(LoginShellPath.Extract("noise\n/usr/bin\nE\n", "B", "E"));
        Assert.Null(LoginShellPath.Extract("B\n\nE\n", "B", "E"));
        Assert.Null(LoginShellPath.Extract("echo 'B'; printenv PATH; echo 'E'\n", "B", "E")); // 명령 메아리는 표지 줄이 아니다
    }

    // ---- 읽기 전체(가짜 실행기)

    [Fact]
    public async Task Resolve_runs_the_shell_as_an_interactive_login_shell_and_merges_the_printed_path()
    {
        var runner = new FakeShellRunner((arguments, begin, end) => $"zsh noise\n{begin}\n{Join("/home/u/.local/bin", "/usr/bin")}\n{end}\n");
        var log = new List<string>();

        var path = await LoginShellPath.ResolveAsync(Join("/usr/bin", "/bin"), "/bin/zsh", runner, TimeSpan.FromSeconds(3), log.Add);

        Assert.Equal(Join("/home/u/.local/bin", "/usr/bin", "/bin"), path);
        Assert.Equal("/bin/zsh", runner.Shell);
        Assert.Equal("-ilc", runner.Arguments![0]);
        Assert.Contains("printenv PATH", runner.Arguments[1], StringComparison.Ordinal);
        var line = Assert.Single(log);
        Assert.StartsWith("[cli] login PATH: 2 entries (", line, StringComparison.Ordinal);
        Assert.DoesNotContain("/home/u", line, StringComparison.Ordinal); // PATH 내용은 로그에 남기지 않는다
    }

    [Fact]
    public async Task Resolve_falls_back_to_the_current_path_when_the_shell_does_not_answer_in_time()
    {
        var runner = new FakeShellRunner(hang: true);
        var log = new List<string>();

        var path = await LoginShellPath.ResolveAsync("/usr/bin", "/bin/zsh", runner, TimeSpan.FromMilliseconds(50), log.Add);

        Assert.Equal("/usr/bin", path);
        Assert.Contains("timeout", Assert.Single(log), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_falls_back_to_the_current_path_when_the_shell_fails_or_prints_no_path()
    {
        var log = new List<string>();

        var missing = await LoginShellPath.ResolveAsync("/usr/bin", "/no/shell", new FakeShellRunner(error: new FileNotFoundException("shell not found")), TimeSpan.FromSeconds(3), log.Add);
        var silent = await LoginShellPath.ResolveAsync("/usr/bin", "/bin/zsh", new FakeShellRunner((_, _, _) => "only noise\n"), TimeSpan.FromSeconds(3), log.Add);

        Assert.Equal(("/usr/bin", "/usr/bin"), (missing, silent));
        Assert.Contains("FileNotFoundException", log[0], StringComparison.Ordinal);
        Assert.Contains("no PATH in shell output", log[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Default_shell_uses_an_existing_absolute_shell_variable_and_otherwise_the_platform_shell()
    {
        var fallback = OperatingSystem.IsMacOS() ? "/bin/zsh" : "/bin/bash";

        Assert.Equal("/usr/local/bin/fish", LoginShellPath.DefaultShell("/usr/local/bin/fish", _ => true));
        Assert.Equal(fallback, LoginShellPath.DefaultShell("/usr/local/bin/fish", _ => false));
        Assert.Equal(fallback, LoginShellPath.DefaultShell("zsh", _ => true));
        Assert.Equal(fallback, LoginShellPath.DefaultShell(null, _ => true));
    }

    // ---- 실행 파일 폴더 붙이기

    [Fact]
    public void Append_directory_adds_the_folder_at_the_end_only_when_missing()
    {
        Assert.Equal(Join("/usr/bin", "/bin", "/opt/homebrew/bin"), LoginShellPath.AppendDirectory(Join("/usr/bin", "/bin"), "/opt/homebrew/bin"));
        Assert.Equal(Join("/opt/homebrew/bin", "/usr/bin"), LoginShellPath.AppendDirectory(Join("/opt/homebrew/bin", "/usr/bin"), "/opt/homebrew/bin"));
        Assert.Equal("/opt/homebrew/bin", LoginShellPath.AppendDirectory(null, "/opt/homebrew/bin"));
    }

    [Fact]
    public void Child_environment_uses_the_given_path_and_appends_the_executable_folder()
    {
        // 신고된 상황: 앱 PATH 는 launchd 기본값, claude 는 Homebrew 폴더. 예전에는 그 폴더를 앞에 둬 Homebrew python3 가 이겼다.
        var resolved = Join("/Users/u/.local/bin", "/usr/local/bin", "/usr/bin", "/bin", "/usr/sbin", "/sbin");
        var child = new Dictionary<string, string?> { ["PATH"] = Join("/usr/bin", "/bin", "/usr/sbin", "/sbin") };

        SystemClaudeProcessLauncher.ApplyEnvironment(child, new ClaudeLaunch(Claude, ["-p"], "/tmp", string.Empty, PathVariable: resolved));

        Assert.Equal(resolved + Sep + ClaudeDir, child["PATH"]);
    }

    [Fact]
    public void Child_environment_keeps_the_inherited_path_without_a_given_path_and_does_not_repeat_a_present_folder()
    {
        var inherited = Join(ClaudeDir, "/usr/bin");
        var child = new Dictionary<string, string?> { ["PATH"] = inherited };

        SystemClaudeProcessLauncher.ApplyEnvironment(child, new ClaudeLaunch(Claude, ["-p"], "/tmp", string.Empty));

        Assert.Equal(inherited, child["PATH"]);
    }

    [Fact]
    public void Child_environment_lets_an_explicit_path_variable_win_over_the_given_path()
    {
        var child = new Dictionary<string, string?> { ["PATH"] = "/parent" };
        var launch = new ClaudeLaunch(
            "/opt/tool/bin/tool",
            [],
            "/tmp",
            string.Empty,
            new Dictionary<string, string?> { ["PATH"] = "/explicit" },
            PathVariable: "/login");

        SystemClaudeProcessLauncher.ApplyEnvironment(child, launch);

        Assert.Equal(Join("/explicit", Path.GetDirectoryName("/opt/tool/bin/tool")!), child["PATH"]);
    }

    private sealed class FakeShellRunner(Func<IReadOnlyList<string>, string, string, string?>? answer = null, bool hang = false, Exception? error = null) : ILoginShellRunner
    {
        public string? Shell { get; private set; }

        public IReadOnlyList<string>? Arguments { get; private set; }

        public async Task<string?> RunAsync(string shell, IReadOnlyList<string> arguments, string endMarker, CancellationToken ct)
        {
            (Shell, Arguments) = (shell, arguments);
            if (error is not null)
            {
                throw error;
            }

            if (hang)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            var begin = endMarker.Replace("_END__", "_BEGIN__", StringComparison.Ordinal);
            return answer?.Invoke(arguments, begin, endMarker);
        }
    }
}
