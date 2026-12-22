using System.IO;
using System.Text.RegularExpressions;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>
/// 문제 보고서의 「실행 환경」(사용자 문제 제보 2026-12-11: 위키 실행에서 python3 가 패키지 없는 Homebrew 판으로, graphify 가 PATH 에 없어 실패했다).
/// 위키·CLI 자식에게 넘긴 PATH 의 항목과, 그 PATH 로 python3·python·graphify·claude·node·uv 가 어디로 풀리는지(이 프로세스 안에서 PATH 를 훑는다,
/// 아무것도 실행하지 않는다), Oranda 를 어떻게 시작했는지(앱 폴더·터미널 여부)를 담는다.
/// </summary>
public sealed record ProblemReportRuntime
{
    /// <summary>위치를 찾아 보이는 명령.</summary>
    public static IReadOnlyList<string> ProbedCommands { get; } = ["python3", "python", "graphify", "claude", "node", "uv"];

    /// <summary>훑은 PATH(받은 그대로). 없으면 null.</summary>
    public string? Path { get; init; }

    /// <summary><see cref="Path"/> 가 위키 실행이 자식에게 넘긴 값이다(거짓이면 Oranda 프로세스의 PATH).</summary>
    public bool FromWikiRun { get; init; }

    /// <summary>PATH 항목과 그 폴더가 있는지(순서대로).</summary>
    public IReadOnlyList<(string Entry, bool Exists)> Entries { get; init; } = [];

    /// <summary>명령마다 PATH 로 풀린 경로(찾지 못했으면 null).</summary>
    public IReadOnlyList<(string Command, string? Resolved)> Commands { get; init; } = [];

    /// <summary>Oranda 실행 파일 폴더(<see cref="AppContext.BaseDirectory"/>). 모르면 null.</summary>
    public string? AppFolder { get; init; }

    /// <summary>시작 방식 짐작(앱 묶음·빌드 폴더 / 터미널 안·밖). 모르면 null.</summary>
    public string? LaunchHint { get; init; }

    /// <summary>위키 실행이 claude 에 넘기는 Python 인코딩 변수(<see cref="WikiRunEncoding"/>: 사용자 값 그대로 또는 Oranda 가 넣은 값).</summary>
    public IReadOnlyList<WikiRunVariable> PythonEncoding { get; init; } = [];

    /// <summary>
    /// 지금 이 PC 의 실행 환경을 모은다. <paramref name="childPath"/> 가 있으면 그 PATH(위키 실행이 넘긴 값), 없으면 이 프로세스의 PATH 를 훑는다.
    /// </summary>
    /// <param name="childPath">위키 실행이 자식에게 넘긴 PATH. 아직 실행하지 않았으면 null.</param>
    /// <param name="processPath">이 프로세스의 PATH(시험이 바꾼다). null 이면 환경 변수에서 읽는다.</param>
    /// <param name="isExecutable">파일이 실행 파일로 있는지(시험이 바꾼다).</param>
    /// <param name="directoryExists">폴더가 있는지(시험이 바꾼다).</param>
    /// <param name="appFolder">앱 폴더(시험이 바꾼다). null 이면 <see cref="AppContext.BaseDirectory"/>.</param>
    /// <param name="terminal">터미널에서 시작했는지(시험이 바꾼다). null 이면 TERM·TERM_PROGRAM 이 있는지로 본다.</param>
    /// <param name="variable">이 프로세스의 환경 변수 조회(시험이 바꾼다). null 이면 <see cref="Environment.GetEnvironmentVariable(string)"/>.
    /// 위키 실행기는 같은 규칙(<see cref="WikiRunEncoding.Resolve"/>)으로 이 프로세스 환경에서 값을 정하므로, 실행 전후 모두 claude 가 받는(받을) 값이다.</param>
    public static ProblemReportRuntime Capture(
        string? childPath,
        string? processPath = null,
        Func<string, bool>? isExecutable = null,
        Func<string, bool>? directoryExists = null,
        string? appFolder = null,
        bool? terminal = null,
        Func<string, string?>? variable = null)
    {
        var path = childPath ?? processPath ?? Environment.GetEnvironmentVariable("PATH");
        var exists = directoryExists ?? Directory.Exists;
        var executable = isExecutable ?? IsExecutable;
        var entries = SplitPath(path);
        var folder = appFolder ?? AppContext.BaseDirectory;
        var inTerminal = terminal
            ?? (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TERM_PROGRAM")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TERM")));
        return new ProblemReportRuntime
        {
            Path = path,
            FromWikiRun = childPath is not null,
            Entries = [.. entries.Select(e => (e, exists(e)))],
            Commands = [.. ProbedCommands.Select(c => (c, Resolve(c, entries, executable)))],
            AppFolder = string.IsNullOrEmpty(folder) ? null : folder,
            LaunchHint = LaunchHintOf(folder, inTerminal),
            PythonEncoding = WikiRunEncoding.Resolve(variable ?? Environment.GetEnvironmentVariable),
        };
    }

    /// <summary>PATH 를 항목으로 나눈다(빈 항목·따옴표를 뺀다).</summary>
    public static IReadOnlyList<string> SplitPath(string? path) =>
        string.IsNullOrEmpty(path)
            ? []
            : [.. path.Split(System.IO.Path.PathSeparator).Select(e => e.Trim().Trim('"')).Where(e => e.Length > 0)];

    /// <summary>
    /// <paramref name="name"/> 이 PATH 의 어느 파일로 풀리는지(셸처럼 앞 항목부터). Windows 는 PATHEXT 의 확장자도 붙여 본다. 찾지 못했으면 null.
    /// </summary>
    public static string? Resolve(string name, IReadOnlyList<string> entries, Func<string, bool> isExecutable)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(isExecutable);
        var names = OperatingSystem.IsWindows()
            ? [.. (Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD").Split(';', StringSplitOptions.RemoveEmptyEntries).Select(ext => name + ext.ToLowerInvariant()), name]
            : new[] { name };
        foreach (var entry in entries)
        {
            foreach (var candidate in names)
            {
                string full;
                try
                {
                    full = System.IO.Path.Combine(entry, candidate);
                }
                catch (ArgumentException)
                {
                    continue; // 경로로 쓸 수 없는 항목
                }

                if (isExecutable(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// 글 안의 홈 폴더를 <c>~</c> 로 바꾼다(경로 경계에서만: <c>/Users/a</c> 는 <c>/Users/ab</c> 에 걸리지 않는다). 홈을 모르거나 너무 짧으면 그대로.
    /// </summary>
    public static string Tilde(string? text, string? home)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(home))
        {
            return text ?? string.Empty;
        }

        var trimmed = home.TrimEnd('/', '\\');
        if (trimmed.Length < 2)
        {
            return text;
        }

        var options = RegexOptions.CultureInvariant | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
        return Regex.Replace(text, Regex.Escape(trimmed) + @"(?![\w.\-])", "~", options, TimeSpan.FromSeconds(2));
    }

    /// <summary>이 PC 사용자의 홈 폴더. 모르면 null.</summary>
    public static string? HomeFolder()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return string.IsNullOrEmpty(home) ? null : home;
    }

    private static string LaunchHintOf(string? folder, bool terminal)
    {
        var where = folder switch
        {
            null or "" => null,
            _ when folder.Contains(".app/Contents/", StringComparison.Ordinal) && folder.StartsWith("/Applications/", StringComparison.Ordinal) => ProblemReportText.LaunchApplications,
            _ when folder.Contains(".app/Contents/", StringComparison.Ordinal) => ProblemReportText.LaunchAppBundle,
            _ when folder.Contains("bin" + System.IO.Path.DirectorySeparatorChar + "Debug", StringComparison.Ordinal)
                || folder.Contains("bin" + System.IO.Path.DirectorySeparatorChar + "Release", StringComparison.Ordinal) => ProblemReportText.LaunchBuildFolder,
            _ => ProblemReportText.LaunchInstalled,
        };
        var shell = terminal ? ProblemReportText.LaunchTerminal : ProblemReportText.LaunchNoTerminal;
        return where is null ? ProblemReportText.L(shell) : ProblemReportText.L(where) + " · " + ProblemReportText.L(shell);
    }

    private static bool IsExecutable(string file)
    {
        try
        {
            if (!File.Exists(file))
            {
                return false;
            }

            if (OperatingSystem.IsWindows())
            {
                return true;
            }

            const UnixFileMode anyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            return (File.GetUnixFileMode(file) & anyExecute) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
