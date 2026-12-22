using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text;
using Oranda.Core.Ai;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Protocol;
using Oranda.Core.Ai.Setup;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Composition;
using Oranda.Core.Settings;
using Oranda.Core.Storage;
using Oranda.Platform.Ai.Bridge;
using Oranda.Platform.Ai.Cli;

namespace Oranda.Platform.Ai.Wiki;

/// <summary>
/// 위키 폴더에서 Claude Code(<c>claude -p</c>)를 띄워 위키 쪽 방식(스킬 또는 index.md)으로 SQL 을 만들게 한다(설계 2026-12-10-llm-wiki-connection §6).
/// 위키 실행에는 Oranda DB 도구가 없다. 대화에서 보낸 위키 차례(<see cref="WikiRunRequest.AppSession"/>)만 일반 대화와 같은 앱 도구를 붙인다(설계 2026-12-18 wiki-app-tools §B):
/// 다리가 열려 있고 orandactl 이 있으면 실행 토큰을 발급해 orandactl 하나만 든 mcp-config 를 쓰고, 끝나면 토큰을 폐기하고 그 실행 폴더를 지운다. 조건이 안 되면 빈 mcp-config 로 돈다.
/// 작업 폴더는 위키 폴더이고, 환경은 시스템 CLI 구독 경로(부모 환경 그대로)이며, 모델·노력은 설정의 시스템 CLI 값을 쓴다.
/// 시작 직후 <c>system/init</c> 의 도구가 방식이 켜는 도구 안에 있는지 확인하고, 어긋나면 곧바로 끝낸다(닫는 쪽으로 실패).
/// </summary>
[OrandaService(typeof(IWikiAgentRunner))]
internal sealed class WikiClaudeRunner : IWikiAgentRunner, IWikiRunEnvironment
{
    private const int MaxArgumentSummaryChars = 4000;

    private readonly ISettingsStore _settings;
    private readonly IClaudeProcessLauncher _launcher;
    private readonly string _runsDirectory;
    private readonly Func<string?> _pathVariable;
    private readonly Func<string, bool> _fileExists;
    private readonly SystemCliRunner? _appTools;

    public WikiClaudeRunner(ISettingsStore settings, IAppDataPaths paths, IAgentRunTokens tokens, IAgentGate gate, IAgentBridgeEndpoint bridge)
        : this(
            settings,
            paths,
            new SystemClaudeProcessLauncher(),
            LoginShellPath.Current,
            File.Exists,
            new SystemCliRunner(tokens, gate, bridge, paths, CliDriver.OrandactlPath(AppContext.BaseDirectory, File.Exists), File.Exists))
    {
    }

    /// <summary>시험용: 프로세스 실행·경로 찾기를 바꿔 넣는다.</summary>
    /// <param name="appTools">대화 위키 차례에 앱 도구를 붙이는 골격(실행 토큰·다리·orandactl). null 이면 앱 도구를 붙이지 않는다.</param>
    internal WikiClaudeRunner(
        ISettingsStore settings,
        IAppDataPaths paths,
        IClaudeProcessLauncher launcher,
        Func<string?> pathVariable,
        Func<string, bool> fileExists,
        SystemCliRunner? appTools = null)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        ArgumentNullException.ThrowIfNull(paths);
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _pathVariable = pathVariable ?? throw new ArgumentNullException(nameof(pathVariable));
        _fileExists = fileExists ?? throw new ArgumentNullException(nameof(fileExists));
        _appTools = appTools;
        _runsDirectory = Path.Combine(paths.DataDirectory, "ai", "wiki-runs");
    }

    public async IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Timeout != Timeout.InfiniteTimeSpan && request.Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "시간 제한은 0 보다 커야 합니다.");
        }

        ct.ThrowIfCancellationRequested();
        if (request.Agent != WikiAgentKind.ClaudeCode)
        {
            yield return new AiError($"{request.Agent} 로는 아직 위키를 실행할 수 없습니다. Claude Code 만 지원합니다.", "wiki_agent_unsupported");
            yield break;
        }

        if (string.IsNullOrWhiteSpace(request.Folder) || !Directory.Exists(request.Folder))
        {
            yield return new AiError($"위키 폴더를 찾지 못했습니다: {request.Folder}", "wiki_folder_missing");
            yield break;
        }

        if ((ClaudeStreamInput.Validate(request.Prompt, request.Images) ?? ValidateFiles(request.Files)) is { } promptError)
        {
            yield return promptError;
            yield break;
        }

        var (settingsError, executable, settings) = await CheckExecutableAsync(ct).ConfigureAwait(false);
        if (settingsError is not null)
        {
            yield return settingsError;
            yield break;
        }

        var runDirectory = Path.Combine(_runsDirectory, Guid.NewGuid().ToString("N"));
        IClaudeProcess? process = null;
        SystemCliRun? appRun = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationTokenRegistration killOnCancel = default;
        try
        {
            // 앱 도구: 대화 위키 차례이고 일반 대화와 같은 조건(실행 범위·다리·orandactl)이 될 때만 붙인다. 안 되면 오류 없이 빈 mcp-config 로 돈다.
            if (request.AppSession is { } appSession && _appTools?.CheckPreconditions(appSession) is { Error: null, PipeName: { } pipeName })
            {
                appRun = _appTools.Begin(appSession, pipeName, ct);
            }

            var (prepared, prepareError) = SystemCliRun.Prepare(() =>
            {
                PrepareRunDirectory(runDirectory);

                // 토큰이 든 mcp-config 는 앱 도구 실행 폴더(소유자 전용, 파일 0600)에 쓴다. 토큰은 인자·자식 환경에 넣지 않는다.
                var config = appRun is null ? WriteEmptyMcpConfig(runDirectory) : McpConfigWriter.Write(appRun.RunDirectory, appRun.OrandactlPath, appRun.PipeName, appRun.Token);
                return (config, WriteFiles(runDirectory, request.Files));
            });
            if (prepareError is not null)
            {
                yield return prepareError;
                yield break;
            }

            var (configPath, attached) = prepared;
            // 이 실행에만 고른 모델이면 설정의 노력은 쓰지 않는다(그 모델이 모르는 값일 수 있다).
            var ownModel = AiModelName.Clean(request.Model) is { } chosen && !string.Equals(chosen, settings!.Model, StringComparison.OrdinalIgnoreCase) ? chosen : null;
            var invocation = new WikiCliInvocation(
                configPath, request.Mode, ownModel ?? settings!.Model, ownModel is null ? settings!.Effort : null, request.ResumeId, attached?.Directory, request.Profile, request.ReadDirectories,
                AppTools: appRun is not null);
            var prompt = attached is null ? request.Prompt : request.Prompt.TrimEnd() + "\n\n" + FilesSection(request.Files!, attached.Paths);
            var launch = new ClaudeLaunch(
                executable!,
                WikiCliArguments.Build(invocation),
                request.Folder,
                // 이미지는 일반 대화와 같은 이미지 블록으로 싣되 글 블록 앞에 둔다: 글이 마지막 블록이어야 첫머리의 /스킬 이 펼쳐진다(2026-12-11 실측). 이어 실행도 같다.
                ClaudeStreamInput.Build(prompt, request.Images, imagesFirst: true),

                // 구독 경로: 부모 환경을 그대로 쓴다. 지울 것만 지운다(ChildEnvironment).
                ChildEnvironment(),
                Secret: null,
                IsolateEnvironment: false,
                PathVariable: _pathVariable()); // 로그인 셸 PATH: 위키 스킬이 부르는 python3·graphify 를 터미널과 같은 순서로 찾는다

            if (appRun is not null && launch.Arguments.Any(a => a.Contains(appRun.Token, StringComparison.Ordinal)))
            {
                // 토큰은 프로세스 목록에 보이는 인자에 들어가면 안 된다(일반 대화의 SystemCliRun.Start 와 같은 막이다).
                yield return new AiError("claude 의 명령줄 인자에 실행 토큰이 들어 있어 시작하지 않았습니다.", "cli_start_failed");
                yield break;
            }

            AiError? startError = null;
            try
            {
                process = _launcher.Start(launch);
            }
            catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                startError = new AiError($"claude 를 시작하지 못했습니다: {ex.Message}", "cli_start_failed");
            }

            if (process is null)
            {
                yield return startError ?? new AiError("claude 를 시작하지 못했습니다.", "cli_start_failed");
                yield break;
            }

            // 문제 보고서의 「실행 환경」 용: 자식에게 실제로 넘긴 PATH(실행 환경에 PATH 를 따로 넣었으면 그 값, 아니면 물려받은 이 프로세스의 PATH).
            LastChildPath = ChildPath(launch);

            // 읽기 취소가 늦게 반영되는 경우에도 취소·시간 제한이 오면 곧바로 프로세스 트리를 끝낸다.
            var started = process;
            killOnCancel = timeout.Token.Register(started.Kill);
            if (request.Timeout != Timeout.InfiniteTimeSpan)
            {
                timeout.CancelAfter(request.Timeout);
            }

            var allowed = WikiCliArguments.ToolsFor(request.Mode, request.Profile);
            var toolNames = new Dictionary<string, string>(StringComparer.Ordinal); // 도구 결과에 이름을 붙이려고 부른 도구를 기억한다
            var appCalls = new HashSet<string>(StringComparer.Ordinal); // orandactl 도구 호출(결과에 게이트 판단을 옮긴다)
            var parser = new ClaudeStreamParser();
            var finished = false;
            var validated = false;
            var lines = started.ReadLinesAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            try
            {
                while (true)
                {
                    string line;
                    try
                    {
                        if (!await lines.MoveNextAsync().ConfigureAwait(false))
                        {
                            break;
                        }

                        line = lines.Current;
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
                    {
                        break; // 시간 제한: 아래에서 wiki_timeout 으로 닫는다.
                    }

                    foreach (var streamEvent in parser.Parse(line))
                    {
                        if (streamEvent is ClaudeSessionStarted init)
                        {
                            if (ValidateInit(init, allowed, appTools: appRun is not null) is { } problem)
                            {
                                started.Kill();
                                yield return problem;
                                yield break;
                            }

                            validated = true;
                        }
                        else if (!validated && streamEvent is ClaudeToolUse or ClaudeResult { IsError: false })
                        {
                            // 시작 정보 없이 도구 호출이나 결과가 먼저 오면 무엇이 붙었는지 확인하지 못한 것이다. 닫는 쪽으로 실패한다.
                            started.Kill();
                            yield return new AiError("claude 가 시작 정보를 보내기 전에 도구를 부르거나 결과를 냈습니다.", "init_missing");
                            yield break;
                        }
                        else if (streamEvent is ClaudeToolUse use && !use.Orandactl && !allowed.Contains(use.ToolName, StringComparer.Ordinal))
                        {
                            // 시작 검증을 지났어도 켜지 않은 도구가 불리면 곧바로 끝낸다. orandactl 도구는 끊지 않는다: 붙인 실행이면 게이트가 판단하고,
                            // 붙이지 않은 실행(앞 차례엔 있던 이어 실행)이면 서버가 없어 CLI 가 「없는 도구」 로 답한다.
                            started.Kill();
                            yield return ToolsMismatch(request.Mode, use.ToolName);
                            yield break;
                        }

                        if (streamEvent is ClaudeToolUse named)
                        {
                            toolNames[named.CallId] = named.ToolName;
                            if (named.Orandactl)
                            {
                                appCalls.Add(named.CallId);
                            }
                        }

                        if (Translate(streamEvent, toolNames) is { } translated)
                        {
                            var aiEvent = translated;
                            if (aiEvent is AiToolResult toolResult && appRun is not null && appCalls.Contains(toolResult.CallId)
                                && appRun.Judgements.TryTake(toolResult.ToolName, out var judged))
                            {
                                // 게이트를 거친 앱 도구: 일반 대화와 같이 게이트의 판단(허용·거부·확인 대기)을 도구 카드에 옮긴다.
                                aiEvent = toolResult with { Size = judged.Size, Judgement = judged.Judgement, Note = judged.Note };
                            }

                            finished |= aiEvent is AiFinal or AiError;
                            if (aiEvent is AiFinal && Usage(streamEvent) is { } usage)
                            {
                                yield return usage;
                            }

                            yield return aiEvent;
                        }
                    }
                }
            }
            finally
            {
                await lines.DisposeAsync().ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            if (timeout.IsCancellationRequested)
            {
                // 프로세스를 끝내면 표준 출력이 닫혀 읽기가 예외 없이 끝날 수도 있다. 어느 쪽이든 시간 제한으로 닫는다.
                started.Kill();
                if (!finished)
                {
                    yield return new AiError($"위키 실행이 제한 시간({request.Timeout.TotalSeconds:0}초) 안에 끝나지 않아 중단했습니다.", "wiki_timeout");
                }

                yield break;
            }

            if (finished)
            {
                yield break;
            }

            int exitCode;
            var waitTimedOut = false;
            try
            {
                exitCode = await started.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeout.IsCancellationRequested)
            {
                exitCode = -1;
                waitTimedOut = true;
            }

            if (waitTimedOut)
            {
                started.Kill();
                yield return new AiError($"위키 실행이 제한 시간({request.Timeout.TotalSeconds:0}초) 안에 끝나지 않아 중단했습니다.", "wiki_timeout");
                yield break;
            }

            var detail = started.StandardErrorTail.Trim();
            yield return new AiError(
                detail.Length == 0 ? $"claude 가 결과 없이 끝났습니다(종료 코드 {exitCode})." : $"claude 가 결과 없이 끝났습니다(종료 코드 {exitCode}): {detail}",
                "cli_failed");
        }
        finally
        {
            await killOnCancel.DisposeAsync().ConfigureAwait(false);
            if (process is not null)
            {
                try
                {
                    process.Kill();
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or IOException or UnauthorizedAccessException or AggregateException)
                {
                    // 종료가 실패해도 정리는 이어 간다.
                }
                finally
                {
                    await process.DisposeAsync().ConfigureAwait(false);
                }
            }

            try
            {
                // 앱 도구 실행: 판단 구독 해제·토큰 폐기·토큰이 든 실행 폴더 삭제(프로세스는 위에서 끝냈다, 실행은 프로세스를 들고 있지 않다).
                if (appRun is not null)
                {
                    await appRun.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                SystemCliRun.DeleteQuietly(runDirectory);
            }
        }
    }

    /// <summary>
    /// claude 가 실제로 붙인 것을 확인한다. 도구는 방식이 켜는 도구나 Claude Code 자체 도구(<see cref="ClaudeStreamParser.HarnessTools"/>) 안에 있어야 한다.
    /// 앱 도구를 붙이지 않은 실행은 MCP 서버가 하나도 없어야 하고(빈 mcp-config + strict), 붙인 실행은 MCP 서버가 연결된 orandactl 하나뿐이어야 하며 <c>mcp__orandactl__*</c> 도구를 더 받는다.
    /// Claude Code 가 MCP 도구를 ToolSearch 로 늦게 실을 수 있어 orandactl 도구가 시작 정보에 없어도 받아들인다.
    /// 어긋나면(CLI 업데이트로 도구가 늘었거나 설정이 무시됐다) 위키 쪽 코드가 의도보다 넓은 권한으로 돌게 되므로 닫는다.
    /// </summary>
    /// <param name="appTools">이 실행에 앱 도구(orandactl)를 붙였다.</param>
    internal static AiError? ValidateInit(ClaudeSessionStarted init, IReadOnlyList<string> allowed, bool appTools = false)
    {
        ArgumentNullException.ThrowIfNull(init);
        if (init.McpServers.FirstOrDefault(s => !appTools || s.Name != ClaudeCliArguments.McpServerName) is { } server)
        {
            return new AiError($"위키 실행에 예상하지 못한 MCP 서버가 붙었습니다: {server.Name}", "wiki_tools_mismatch");
        }

        if (appTools && (init.McpServers.Count != 1 || init.McpServers[0].Status != "connected"))
        {
            return new AiError("위키 실행의 Oranda 앱 도구 연결(orandactl)이 시작되지 않았습니다.", "wiki_tools_mismatch");
        }

        var unexpected = init.Tools.Where(t => !allowed.Contains(t, StringComparer.Ordinal) && !ClaudeStreamParser.HarnessTools.Contains(t)
            && !(appTools && t.StartsWith(ClaudeCliArguments.McpToolPrefix, StringComparison.Ordinal))).ToList();
        return unexpected.Count == 0
            ? null
            : new AiError($"위키 실행에 켜지 않은 도구가 열렸습니다: {string.Join(", ", unexpected)}", "wiki_tools_mismatch");
    }

    /// <inheritdoc />
    public string? LastChildPath { get; private set; }

    /// <summary><c>--add-dir</c> 폴더의 CLAUDE.md 를 읽게 하는 Claude Code 환경 변수. 물려받았더라도 자식에게서 지운다.</summary>
    internal const string AdditionalDirectoriesClaudeMd = "CLAUDE_CODE_ADDITIONAL_DIRECTORIES_CLAUDE_MD";

    /// <summary>
    /// 자식 환경에 덧씌울 값(null = 지움). 부모 환경은 그대로 물려주되 둘은 지운다:
    /// 실행 토큰(앱 도구를 붙인 차례도 토큰은 mcp-config 의 orandactl 환경으로만 간다. 스킬의 Bash 가 환경에서 읽지 못하게)과
    /// <see cref="AdditionalDirectoriesClaudeMd"/>(읽기로 더한 폴더의 CLAUDE.md 를 지시로 읽지 않게).
    /// Python 인코딩 변수(<see cref="WikiRunEncoding"/>)는 부모에 값이 없을 때만 더한다: 사용자가 정한 값은 덮지 않고 물려준다.
    /// </summary>
    internal static IReadOnlyDictionary<string, string?> ChildEnvironment() => ChildEnvironment(Environment.GetEnvironmentVariable);

    /// <summary><see cref="ChildEnvironment()"/> 의 부모 환경 조회를 바꿔 넣는 형태(시험용).</summary>
    internal static IReadOnlyDictionary<string, string?> ChildEnvironment(Func<string, string?> inherited)
    {
        var environment = new Dictionary<string, string?>
        {
            [AgentRunToken.EnvironmentVariable] = null,
            [AdditionalDirectoriesClaudeMd] = null,
        };
        foreach (var variable in WikiRunEncoding.Resolve(inherited).Where(v => !v.Inherited))
        {
            environment[variable.Name] = variable.Value;
        }

        return environment;
    }

    /// <summary>자식에게 넘기는 PATH: 자식 환경을 정하는 규칙(<see cref="SystemClaudeProcessLauncher.ApplyEnvironment"/>: 로그인 셸 PATH 기준값·실행 환경·실행 파일 폴더)을 이 프로세스 환경 사본에 그대로 적용한 값.</summary>
    internal static string? ChildPath(ClaudeLaunch launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        var environment = new Dictionary<string, string?>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            environment[(string)entry.Key] = entry.Value as string;
        }

        SystemClaudeProcessLauncher.ApplyEnvironment(environment, launch);
        return environment.TryGetValue("PATH", out var path) ? path : null;
    }

    private static AiError ToolsMismatch(WikiMode mode, string toolName)
        => new($"위키 실행({mode})에서 켜지 않은 도구를 불렀습니다: {toolName}", "wiki_tools_mismatch");

    // 도구 결과도 넘긴다: 넘기지 않으면 대화 창의 도구 카드가 끝나지 않은 채 남아 「!」(중단됨)로 보인다.
    private static AiEvent? Translate(ClaudeStreamEvent streamEvent, IReadOnlyDictionary<string, string> toolNames) => streamEvent switch
    {
        ClaudeToolResult result => new AiToolResult(
            result.CallId,
            toolNames.GetValueOrDefault(result.CallId, string.Empty),
            result.Size,
            result.IsError ? AiToolJudgement.Failed : AiToolJudgement.Allowed)
        {
            // 실패했거나 오류처럼 보이는 결과만 끝부분 발췌를 싣는다(화면 도구 카드·문제 보고서용, 사용자 문제 제보 2026-12-11).
            Output = result.IsError || AiToolOutput.LooksLikeError(result.Output) ? result.Output : null,
        },
        ClaudeSessionStarted started => new AiStarted(started.SessionId),
        ClaudeText text => new AiTextDelta(text.Text),
        ClaudeToolUse use => new AiToolCall(use.CallId, use.ToolName, Summarize(use.InputJson)),

        // 로그인 안 됨은 따로 알린다: 화면이 「로그인」 안내와 AI 연결 도우미를 보일 수 있게.
        ClaudeResult { IsError: true } result => new AiError(
            string.IsNullOrWhiteSpace(result.Text) ? "claude 실행 오류" : result.Text,
            result.NotLoggedIn ? AiSetupErrorCodes.CliNotLoggedIn : "cli_error"),
        ClaudeResult result => new AiFinal(result.Text ?? string.Empty, null, result.SessionId),
        _ => null,
    };

    /// <summary>성공 결과의 사용량. 시스템 CLI 구독 경로라 CLI 가 낸 비용을 그대로 싣는다(일반 대화의 구독 경로와 같다).</summary>
    private static AiUsage? Usage(ClaudeStreamEvent streamEvent)
        => streamEvent is ClaudeResult { IsError: false } result ? new AiUsage(result.InputTokens, result.OutputTokens, result.CostUsd) : null;

    private static string Summarize(string inputJson)
        => inputJson.Length <= MaxArgumentSummaryChars ? inputJson : inputJson[..MaxArgumentSummaryChars] + "…";

    /// <summary>이 실행 전용 폴더(소유자 전용)를 만들고 오래된 실행 폴더를 정리한다. 위키 폴더에는 아무것도 쓰지 않는다.</summary>
    private void PrepareRunDirectory(string runDirectory)
    {
        PrivateDirectory.Ensure(_runsDirectory);
        SystemCliRun.DeleteStaleRuns(_runsDirectory, SystemCliRunner.StaleRunAge);
        PrivateDirectory.Ensure(runDirectory);
    }

    /// <summary>이 실행 전용 폴더(<see cref="PrepareRunDirectory"/>)에 빈 mcp-config 를 쓴다.</summary>
    private static string WriteEmptyMcpConfig(string runDirectory)
    {
        var path = Path.Combine(runDirectory, "mcp.json");
        File.WriteAllText(path, EmptyMcpConfig, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    internal const string EmptyMcpConfig = """{"mcpServers":{}}""";

    /// <summary>프롬프트 끝에 붙이는 첨부 파일 절의 머리.</summary>
    internal const string FilesHeading = "[첨부 파일]";

    /// <summary>첨부 파일을 쓴 폴더와 파일마다의 절대 경로(요청 순서).</summary>
    private sealed record AttachedFiles(string Directory, IReadOnlyList<string> Paths);

    private static AiError? ValidateFiles(IReadOnlyList<AiFileAttachment>? files)
    {
        foreach (var file in files ?? [])
        {
            if (file is null || string.IsNullOrWhiteSpace(SafeName(file.Name))
                || (file.Kind == AiFileKind.Text ? file.Text is null : file.Data is not { Length: > 0 }))
            {
                return new AiError("비어 있거나 이름이 없는 첨부 파일은 보낼 수 없습니다.", "file_invalid");
            }
        }

        return null;
    }

    /// <summary>
    /// 첨부 파일을 이 실행 전용 폴더(<c>files/1/이름</c>, 소유자 전용)에 쓴다. 이름이 겹쳐도 덮어쓰지 않게 차례 번호 폴더를 둔다.
    /// 글 파일은 읽어 낸 글을 UTF-8 로(원래 CP949 여도 Read 가 바로 읽게), PDF 는 원본 바이트 그대로 쓴다. 원래 경로는 쓰지 않는다. 첨부가 없으면 null.
    /// </summary>
    private static AttachedFiles? WriteFiles(string runDirectory, IReadOnlyList<AiFileAttachment>? files)
    {
        if (files is not { Count: > 0 })
        {
            return null;
        }

        var directory = Path.Combine(runDirectory, "files");
        PrivateDirectory.Ensure(directory);
        var paths = new List<string>();
        foreach (var file in files)
        {
            var folder = Path.Combine(directory, (paths.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
            PrivateDirectory.Ensure(folder);
            var path = Path.Combine(folder, SafeName(file.Name));
            if (file.Kind == AiFileKind.Text)
            {
                File.WriteAllText(path, file.Text ?? string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            else
            {
                File.WriteAllBytes(path, file.Data!);
            }

            paths.Add(path);
        }

        return new AttachedFiles(directory, paths);
    }

    /// <summary>경로 없는 파일 이름(경로 구분자·상위 폴더를 떼고 쓸 수 없는 글자는 「_」).</summary>
    private static string SafeName(string? name)
    {
        var bare = Path.GetFileName((name ?? string.Empty).Replace('\\', '/').Split('/').LastOrDefault() ?? string.Empty).Trim();
        if (bare is "." or "..")
        {
            return string.Empty;
        }

        var invalid = Path.GetInvalidFileNameChars();
        return new string([.. bare.Select(c => invalid.Contains(c) ? '_' : c)]);
    }

    /// <summary>프롬프트 끝의 「[첨부 파일]」 절: 파일마다 「이름 (크기) — 절대 경로」 와 Read 로 읽으라는 말.</summary>
    internal static string FilesSection(IReadOnlyList<AiFileAttachment> files, IReadOnlyList<string> paths)
    {
        var text = new StringBuilder();
        text.Append(FilesHeading).Append('\n');
        for (var i = 0; i < files.Count && i < paths.Count; i++)
        {
            text.Append("- ").Append(files[i].Name).Append(" (").Append(SizeText(files[i].SizeBytes)).Append(files[i].Kind == AiFileKind.Pdf ? ", PDF" : string.Empty)
                .Append(") — ").Append(paths[i]).Append('\n');
        }

        text.Append("사용자가 붙인 파일이다. 위 경로를 Read 로 읽는다(이 실행 동안만 있다). 위키 파일이 아니므로 출처 주석의 경로로 쓰지 않는다.\n");
        return text.ToString();
    }

    private static string SizeText(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KB",
        _ => (bytes / (1024.0 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MB",
    };

    private async Task<(AiError? Error, string? Executable, AiSettings? Settings)> CheckExecutableAsync(CancellationToken ct)
    {
        AiSettings settings;
        try
        {
            settings = (await _settings.LoadAsync(ct).ConfigureAwait(false)).Value.Ai;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (new AiError($"설정을 읽지 못했습니다: {ex.Message}", "settings_unreadable"), null, null);
        }

        var executable = ClaudeExecutable.Find(settings.ExecutablePath, _pathVariable(), _fileExists);
        if (executable is null)
        {
            return (new AiError("claude 실행 파일을 찾지 못했습니다. 설정에서 경로를 지정하거나 Claude Code 를 설치하세요.", "cli_not_found"), null, null);
        }

        return ClaudeExecutable.IsBatchFile(executable)
            ? (new AiError("claude.cmd 같은 배치 파일은 인자가 깨져 지원하지 않습니다. 설정에서 claude.exe 경로를 지정하세요.", "cli_unsupported"), null, null)
            : (null, executable, settings);
    }
}
