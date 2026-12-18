using System.Text.Json;
using System.Text.RegularExpressions;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Ai.Setup;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>위키 실행에서 찾은 문제의 갈래.</summary>
public enum WikiProblemKind
{
    /// <summary>Python 패키지가 없다(<c>ModuleNotFoundError: No module named 'X'</c>).</summary>
    PythonModule,

    /// <summary>명령을 찾지 못했다(<c>command not found</c>·셸의 <c>No such file or directory</c>, PATH 문제).</summary>
    CommandNotFound,

    /// <summary>권한이 없어 실행하지 못했다(<c>Permission denied</c>).</summary>
    PermissionDenied,

    /// <summary>위키 실행이 시간 제한을 넘었다(<c>wiki_timeout</c>).</summary>
    Timeout,

    /// <summary>Claude Code 에 로그인되어 있지 않다.</summary>
    NotLoggedIn,

    /// <summary>모르는 실패: 마지막으로 실패한 도구의 오류 줄(또는 실행 오류 글)을 그대로 보인다.</summary>
    Unknown,
}

/// <summary>위키 실행에서 찾은 문제 하나(받은 그대로의 글: 가리는 대화면 자리표시가 남아 있다).</summary>
/// <param name="Kind">갈래.</param>
/// <param name="Subject">무엇이 없거나 막혔나(패키지·명령·경로). 시간 초과·로그인·모르는 실패면 빈 글.</param>
/// <param name="ErrorLine">오류 줄 그대로(무엇).</param>
/// <param name="Where">어디서: 위키 도구 단계·명령 또는 위키 답·위키 실행.</param>
/// <param name="PythonPath">python3 경로(발췌·명령에 보였을 때만). 없으면 null.</param>
public sealed record WikiProblem(WikiProblemKind Kind, string Subject, string ErrorLine, string Where, string? PythonPath = null);

/// <summary>위키 차례의 도구 부름 하나(진단 재료).</summary>
/// <param name="Step">이 차례에서 몇 번째 부름인가(1 부터).</param>
/// <param name="Name">도구 이름(Bash·Read 등).</param>
/// <param name="Arguments">인자 요약(받은 그대로, 보통 JSON).</param>
/// <param name="Result">결과 판단. 결과가 오지 않았으면 null.</param>
/// <param name="Output">결과 글의 끝부분 발췌(<see cref="AiToolResult.Output"/>). 없으면 null.</param>
/// <param name="CallId">호출 id(결과를 부름에 맞춘다). 모르면 null.</param>
public sealed record WikiToolTrace(int Step, string Name, string Arguments, AiToolJudgement? Result, string? Output, string? CallId = null);

/// <summary>
/// 위키 차례가 SQL 없이(답 종류 NoSql·Question) 또는 오류로 끝났을 때 도구 발췌·답·오류에서 알려진 실행 환경 실패를 찾는다(사용자 요청 2026-12-11:
/// 「사람들에게 정확하게 문제에 대해서 알려줘야해」). 찾은 문제마다 무엇(오류 줄)·어디서(도구 단계·명령)·누가 고칠 수 있나를 카드에 보인다.
/// 알려진 문제가 없으면 마지막으로 실패한 도구의 오류 줄을 모르는 실패로 낸다. 실패가 전혀 없으면 빈 목록(예전 「SQL 블록이 없어」 안내를 그대로 쓴다).
/// </summary>
public static partial class WikiRunDiagnosis
{
    /// <summary>카드 하나에 보이는 문제 수.</summary>
    public const int MaxProblems = 3;

    /// <summary>
    /// 이 이름이 앱 도구(orandactl)인가(설계 2026-12-18 wiki-app-tools §B). 위키 실행기는 일반 대화처럼 <c>mcp__orandactl__</c> 접두사를 뗀 이름을 넘기므로
    /// 앱 도구 목록(<see cref="AssistantTools"/>)과 견주고, 접두사가 붙은 채 온 이름도 앱 도구로 본다.
    /// </summary>
    public static bool IsAppTool(string name) =>
        name is not null && (AssistantTools.Find(name) is not null || name.StartsWith("mcp__orandactl__", StringComparison.Ordinal));

    /// <summary>어디서 줄에 넣는 명령의 최대 길이.</summary>
    public const int MaxCommandLength = 160;

    /// <summary>
    /// 문제를 찾는다. 도구 발췌(실패한 도구 전부, 실패로 표시되지 않은 Bash 결과)를 먼저, 그다음 답 글, 그다음 실행 오류(시간 초과·로그인)를 본다.
    /// 같은 갈래·같은 대상은 한 번만, 많아야 <see cref="MaxProblems"/> 개. 앱 도구(<see cref="IsAppTool"/>)의 결과는 보지 않는다: 앱 도구의 실패는 위키 문제가 아니다
    /// (이어 실행에 서버가 없어 「없는 도구」 를 받은 것 등, 리드 결정 2026-12-18).
    /// </summary>
    public static IReadOnlyList<WikiProblem> Diagnose(IReadOnlyList<WikiToolTrace> tools, string? answer, AiError? error)
    {
        ArgumentNullException.ThrowIfNull(tools);
        tools = [.. tools.Where(t => !IsAppTool(t.Name))];
        var problems = new List<WikiProblem>();
        foreach (var tool in tools)
        {
            if (tool.Output is not { Length: > 0 } output || !(tool.Result == AiToolJudgement.Failed || IsShell(tool.Name)))
            {
                continue;
            }

            foreach (var problem in Scan(output, WhereTool(tool), tool.Arguments))
            {
                Add(problems, problem);
            }
        }

        if (!string.IsNullOrWhiteSpace(answer))
        {
            foreach (var problem in Scan(answer, WikiDiagnosisText.L(WikiDiagnosisText.WhereAnswer), null))
            {
                Add(problems, problem);
            }
        }

        if (error is not null)
        {
            var where = WikiDiagnosisText.L(WikiDiagnosisText.WhereRun);
            if (error.Code == "wiki_timeout")
            {
                Add(problems, new WikiProblem(WikiProblemKind.Timeout, string.Empty, error.Message, where));
            }
            else if (error.Code == "cli_not_found")
            {
                // claude 실행 파일 자체를 찾지 못했다: 이것도 PATH(이 PC 설정) 문제다.
                Add(problems, new WikiProblem(WikiProblemKind.CommandNotFound, "claude", FirstLine(error.Message), where));
            }
            else if (error.Code == AiSetupErrorCodes.CliNotLoggedIn || NotLoggedIn().IsMatch(error.Message ?? string.Empty))
            {
                Add(problems, new WikiProblem(WikiProblemKind.NotLoggedIn, string.Empty, FirstLine(error.Message), where));
            }
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        // 알려진 문제가 없다: 마지막으로 실패한 도구의 오류 줄, 없으면 실행 오류 글.
        if (tools.LastOrDefault(t => t.Result == AiToolJudgement.Failed && !string.IsNullOrWhiteSpace(t.Output)) is { } failed)
        {
            return [new WikiProblem(WikiProblemKind.Unknown, string.Empty, ErrorLine(failed.Output)!, WhereTool(failed))];
        }

        return error is { Message: { Length: > 0 } message }
            ? [new WikiProblem(WikiProblemKind.Unknown, string.Empty, FirstLine(message), WikiDiagnosisText.L(WikiDiagnosisText.WhereRun))]
            : [];
    }

    /// <summary>
    /// 발췌에서 오류를 가장 잘 보이는 한 줄: 알려진 실패 줄, 아니면 오류처럼 보이는 마지막 줄, 아니면 마지막 빈 줄 아닌 줄. 글이 없으면 null.
    /// </summary>
    public static string? ErrorLine(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var lines = output.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && l != AiToolOutput.CutMark).ToList();
        return lines.LastOrDefault(l => KnownLine().IsMatch(l))
            ?? lines.LastOrDefault(l => AiToolOutput.LooksLikeError(l) || ErrorWord().IsMatch(l))
            ?? lines.LastOrDefault();
    }

    /// <summary>Bash 인자(JSON 의 <c>command</c>)의 첫 줄을 <see cref="MaxCommandLength"/> 자까지. 명령이 없으면 인자 요약 한 줄.</summary>
    public static string CommandOf(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return string.Empty;
        }

        var text = arguments;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                text = string.Empty; // 아는 칸이 없는 JSON 이면 명령을 보이지 않는다
                foreach (var key in (string[])["command", "file_path", "path", "pattern"])
                {
                    if (document.RootElement.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } found)
                    {
                        text = found;
                        break;
                    }
                }
            }
        }
        catch (JsonException)
        {
            // JSON 이 아니면(잘린 요약 등) 받은 글 그대로 줄인다.
        }

        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= MaxCommandLength ? line : line[..MaxCommandLength] + "…";
    }

    /// <summary>어디서: 「위키 도구 2번째 단계 · Bash · python3 x.py」(명령이 없으면 도구 이름까지).</summary>
    private static string WhereTool(WikiToolTrace tool) => CommandOf(tool.Arguments) is { Length: > 0 } command
        ? WikiDiagnosisText.F(WikiDiagnosisText.WhereTool, tool.Step, tool.Name, command)
        : WikiDiagnosisText.F(WikiDiagnosisText.WhereToolOnly, tool.Step, tool.Name);

    private static bool IsShell(string name) => name is "Bash" or "PowerShell" or "Shell";

    private static void Add(List<WikiProblem> problems, WikiProblem problem)
    {
        if (problems.Count < MaxProblems && !problems.Any(p => p.Kind == problem.Kind && string.Equals(p.Subject, problem.Subject, StringComparison.Ordinal)))
        {
            problems.Add(problem);
        }
    }

    private static IEnumerable<WikiProblem> Scan(string text, string where, string? arguments)
    {
        foreach (var raw in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (PythonModule().Match(line) is { Success: true } module)
            {
                yield return new WikiProblem(WikiProblemKind.PythonModule, module.Groups["name"].Value, line, where, PythonPath(text) ?? PythonPath(arguments));
            }
            else if (CommandNotFound().Match(line) is { Success: true } command)
            {
                yield return new WikiProblem(WikiProblemKind.CommandNotFound, command.Groups["name"].Value, line, where);
            }
            else if (WindowsNotRecognized().Match(line) is { Success: true } windows)
            {
                yield return new WikiProblem(WikiProblemKind.CommandNotFound, windows.Groups["name"].Value, line, where);
            }
            else if (ShellNoSuchFile().Match(line) is { Success: true } missing)
            {
                yield return new WikiProblem(WikiProblemKind.CommandNotFound, missing.Groups["name"].Value, line, where);
            }
            else if (PermissionDenied().Match(line) is { Success: true } denied)
            {
                yield return new WikiProblem(WikiProblemKind.PermissionDenied, denied.Groups["name"].Value, line, where);
            }
        }
    }

    private static string? PythonPath(string? text) =>
        string.IsNullOrEmpty(text) ? null : PythonExecutable().Match(text) is { Success: true } match ? match.Value : null;

    private static string FirstLine(string? text) =>
        (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? string.Empty;

    /// <summary>파이썬: <c>ModuleNotFoundError: No module named 'sqlglot'</c>(점 이름도), 옛 <c>ImportError: No module named X</c>.</summary>
    [GeneratedRegex(@"(?:ModuleNotFoundError|ImportError): No module named ['""]?(?<name>[\w.\-]+)['""]?", RegexOptions.CultureInvariant)]
    private static partial Regex PythonModule();

    /// <summary>zsh <c>zsh: command not found: graphify</c>, bash <c>bash: line 1: graphify: command not found</c>, sh <c>/bin/sh: graphify: command not found</c>.</summary>
    [GeneratedRegex(@"command not found: (?<name>[^\s:]+)|(?:^|:\s)(?<name>[^\s:]+): command not found\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex CommandNotFound();

    /// <summary>Windows: <c>'graphify' is not recognized as an internal or external command</c>.</summary>
    [GeneratedRegex(@"'(?<name>[^']+)' is not recognized as an internal or external command", RegexOptions.CultureInvariant)]
    private static partial Regex WindowsNotRecognized();

    /// <summary>셸이 실행 파일을 찾지 못했다: <c>bash: line 1: /opt/x/bin/tool: No such file or directory</c>(cat 같은 명령의 파일 없음은 아니다).</summary>
    [GeneratedRegex(@"^(?:\S*/)?(?:ba|z|da|k)?sh: (?:line \d+: )?(?<name>[^\s:]+): No such file or directory", RegexOptions.CultureInvariant)]
    private static partial Regex ShellNoSuchFile();

    /// <summary><c>…: /path/to/tool: Permission denied</c> 또는 <c>PermissionError: [Errno 13] Permission denied: '/path'</c>.</summary>
    [GeneratedRegex(@"(?:^|:\s)(?<name>[^\s:]+): Permission denied|Permission denied: ['""]?(?<name>[^'""\s]+)", RegexOptions.CultureInvariant)]
    private static partial Regex PermissionDenied();

    /// <summary>python 실행 파일 경로(<c>/opt/homebrew/bin/python3</c>, <c>/usr/bin/python3.12</c>).</summary>
    [GeneratedRegex(@"(?:[A-Za-z]:)?[\w.~\-/\\]*[/\\]python3?(?:\.\d+)?(?:\.exe)?(?![\w./\\])", RegexOptions.CultureInvariant)]
    private static partial Regex PythonExecutable();

    [GeneratedRegex(@"No module named|command not found|is not recognized as an internal or external command|No such file or directory|Permission denied", RegexOptions.CultureInvariant)]
    private static partial Regex KnownLine();

    [GeneratedRegex(@"\b(?:error|failed|fatal|exception)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorWord();

    [GeneratedRegex(@"Not logged in|Please run /login|authentication_failed|Invalid API key|OAuth token has expired", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotLoggedIn();
}
