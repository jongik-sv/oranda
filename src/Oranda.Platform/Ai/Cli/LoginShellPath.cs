using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Oranda.Platform.Ai.Cli;

/// <summary>
/// CLI 자식 프로세스에 줄 PATH(사용자 로그인 셸의 PATH). macOS 에서 Dock·Finder 로 띄운 앱의 PATH 는 launchd 기본값
/// (<c>/usr/bin:/bin:/usr/sbin:/sbin</c>)뿐이라 터미널에서 쓰는 도구(<c>~/.local/bin</c> 의 graphify, 사용자가 고른 python3 등)를
/// claude 가 찾지 못한다. 그래서 macOS·Linux 에서는 앱 실행마다 한 번 사용자 셸(<c>$SHELL -ilc</c>)로 PATH 를 읽어
/// 로그인 PATH 를 앞에, 현재 PATH 에만 있는 항목을 뒤에 둔다. 터미널에서 띄웠어도 같은 규칙으로 늘 읽는다(판별 규칙을 두지 않는다).
/// 셸을 못 띄우거나 3초 안에 답이 없으면 현재 PATH 를 그대로 쓴다. Windows 는 하지 않는다.
/// </summary>
public static class LoginShellPath
{
    /// <summary>로그인 셸 응답 상한.</summary>
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(3);

    private static readonly Lazy<Task<string?>> Shared = new(
        () => Task.Run(ResolveForThisProcessAsync),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// true 면 셸을 띄우지 않고 현재 PATH 를 그대로 쓴다. 시험 어셈블리가 모듈 초기화에서 켠다(기본 생성자로 만든 드라이버가 시험 중에 실제 셸을 띄우지 않게).
    /// 첫 읽기 전에 정해야 한다(결과는 실행 동안 캐시된다).
    /// </summary>
    internal static bool Disabled { get; set; }

    private static async Task<string?> ResolveForThisProcessAsync()
    {
        var current = Environment.GetEnvironmentVariable("PATH");
        if (Disabled)
        {
            return current;
        }

        try
        {
            return await ResolveAsync(
                current,
                DefaultShell(Environment.GetEnvironmentVariable("SHELL"), File.Exists),
                new SystemLoginShellRunner(),
                DefaultTimeout,
                line => Trace.TraceInformation("{0}", line)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // 예상 밖 실패도 CLI 실행을 막지 않는다: 현재 PATH 로 돌아간다.
            Trace.TraceInformation("[cli] login PATH unavailable ({0}), using the app PATH", ex.GetType().Name);
            return current;
        }
    }

    /// <summary>앱 시작 때 불러 미리 읽어 둔다(스레드 풀, 결과는 캐시). Windows 는 아무 일도 하지 않는다.</summary>
    public static void Prefetch()
    {
        if (!OperatingSystem.IsWindows())
        {
            _ = Shared.Value;
        }
    }

    /// <summary>
    /// 자식 PATH. 처음 부르면 읽기가 끝날 때까지(최대 <see cref="DefaultTimeout"/>) 기다리고, 그 뒤에는 캐시를 돌려준다.
    /// Windows 는 현재 PATH 그대로다.
    /// </summary>
    internal static string? Current() =>
        OperatingSystem.IsWindows() ? Environment.GetEnvironmentVariable("PATH") : Shared.Value.GetAwaiter().GetResult();

    /// <summary>쓸 셸: <c>$SHELL</c> 이 있는 절대 경로면 그것, 아니면 macOS 는 /bin/zsh, 그 밖은 /bin/bash.</summary>
    internal static string DefaultShell(string? shellVariable, Func<string, bool> fileExists)
    {
        if (!string.IsNullOrWhiteSpace(shellVariable) && Path.IsPathRooted(shellVariable) && fileExists(shellVariable))
        {
            return shellVariable;
        }

        return OperatingSystem.IsMacOS() ? "/bin/zsh" : "/bin/bash";
    }

    /// <summary>
    /// 로그인 셸로 PATH 를 읽어 현재 PATH 와 합친다. 실패(셸 없음·시간 초과·표지 없음·예외)면 <paramref name="currentPath"/> 를 그대로 돌려준다.
    /// 로그에는 항목 수와 걸린 시간 또는 실패 이유만 남긴다(PATH 내용은 남기지 않는다).
    /// </summary>
    internal static async Task<string?> ResolveAsync(string? currentPath, string shell, ILoginShellRunner runner, TimeSpan timeout, Action<string> log)
    {
        var stopwatch = Stopwatch.StartNew();
        var marker = "__ORANDA_PATH_" + Guid.NewGuid().ToString("N");
        var begin = marker + "_BEGIN__";
        var end = marker + "_END__";

        // rc 파일이 무엇을 찍어도 표지 사이만 읽는다. printenv 는 zsh·bash·fish 모두에서 콜론으로 이은 PATH 를 준다.
        var script = $"echo '{begin}'; printenv PATH; echo '{end}'";
        string? output;
        string? failure = null;
        using (var limit = new CancellationTokenSource(timeout))
        {
            try
            {
                output = await runner.RunAsync(shell, ["-ilc", script], end, limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                output = null;
                failure = $"timeout after {(int)timeout.TotalMilliseconds} ms";
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                output = null;
                failure = ex.GetType().Name;
            }
        }

        var login = output is null ? null : Extract(output, begin, end);
        if (login is null)
        {
            log($"[cli] login PATH unavailable ({failure ?? "no PATH in shell output"}, {stopwatch.ElapsedMilliseconds} ms), using the app PATH");
            return currentPath;
        }

        var merged = Merge(login, currentPath);
        log($"[cli] login PATH: {Split(login).Count} entries ({stopwatch.ElapsedMilliseconds} ms)");
        return merged;
    }

    /// <summary>셸 출력에서 표지 줄 사이의 PATH 를 꺼낸다. 표지가 없거나 사이가 비었으면 null.</summary>
    internal static string? Extract(string output, string beginMarker, string endMarker)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var start = lines.FindIndex(l => l.Trim() == beginMarker);
        if (start < 0)
        {
            return null;
        }

        var stop = lines.FindIndex(start + 1, l => l.Trim() == endMarker);
        if (stop < 0)
        {
            return null;
        }

        var value = string.Join(string.Empty, lines.Skip(start + 1).Take(stop - start - 1)).Trim();
        return value.Length == 0 ? null : value;
    }

    /// <summary>로그인 PATH 항목을 앞에, 현재 PATH 에만 있는 항목을 뒤에 둔다(빈 항목은 버리고, 같은 항목은 처음 것만).</summary>
    internal static string Merge(string? loginPath, string? currentPath)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = Split(loginPath).Concat(Split(currentPath)).Where(seen.Add);
        return string.Join(Path.PathSeparator, entries);
    }

    /// <summary>
    /// 실행 파일 폴더가 PATH 에 없으면 맨 뒤에 붙인다(npm 설치의 claude 가 옆의 node 를 찾게). 앞에 두지 않는 까닭: 폴더(예: /opt/homebrew/bin)가
    /// 사용자 PATH 순서를 앞질러 python3 같은 다른 도구까지 바꿔 버린다. 이미 있으면 그대로 둔다.
    /// </summary>
    internal static string AppendDirectory(string? path, string directory)
    {
        if (string.IsNullOrEmpty(path))
        {
            return directory;
        }

        return path.Split(Path.PathSeparator).Contains(directory, StringComparer.Ordinal) ? path : path + Path.PathSeparator + directory;
    }

    private static List<string> Split(string? path) =>
        (path ?? string.Empty).Split(Path.PathSeparator).Select(e => e.Trim()).Where(e => e.Length > 0).ToList();
}

/// <summary>로그인 셸 실행기. 시험은 가짜로 바꾼다.</summary>
internal interface ILoginShellRunner
{
    /// <summary>
    /// <paramref name="shell"/> 을 <paramref name="arguments"/> 로 띄워 표준 출력을 <paramref name="endMarker"/> 가 든 줄까지 모아 돌려준다.
    /// 취소(시간 초과)면 프로세스 트리를 끝내고 <see cref="OperationCanceledException"/> 을 낸다.
    /// </summary>
    Task<string?> RunAsync(string shell, IReadOnlyList<string> arguments, string endMarker, CancellationToken ct);
}

/// <summary>
/// 실제 셸 실행. 표준 입력은 곧바로 닫고(대화형 셸이 입력을 기다리지 않게) 표준 오류는 버린다(-i 를 터미널 없이 띄우면 경고가 나온다).
/// 끝 표지를 읽으면 기다리지 않고 프로세스 트리를 끝낸다: rc 파일이 띄운 에이전트가 파이프를 쥐고 있으면 출력 끝(EOF)이 오지 않는다.
/// </summary>
internal sealed class SystemLoginShellRunner : ILoginShellRunner
{
    public async Task<string?> RunAsync(string shell, IReadOnlyList<string> arguments, string endMarker, CancellationToken ct)
    {
        if (!File.Exists(shell))
        {
            throw new FileNotFoundException("shell not found");
        }

        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var info = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        foreach (var argument in arguments)
        {
            info.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = info };
        process.Start();
        try
        {
            process.StandardInput.Close();
            _ = process.StandardError.ReadToEndAsync(CancellationToken.None);
            var output = new StringBuilder();
            while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                output.Append(line).Append('\n');
                if (line.Contains(endMarker, StringComparison.Ordinal))
                {
                    break;
                }
            }

            return output.ToString();
        }
        finally
        {
            Kill(process);
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // 이미 끝났거나 끝나는 중이다.
        }
    }
}
