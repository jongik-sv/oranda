using System.Runtime.CompilerServices;
using System.Text.Json;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Profiles;
using Oranda.Core.Ai.Setup;
using Oranda.Core.Composition;
using Oranda.Core.Settings;
using Oranda.Core.Storage;
using Oranda.Platform.Ai.Bridge;
using Oranda.Platform.Ai.Profiles;

namespace Oranda.Platform.Ai.Cli;

/// <summary>
/// Claude Code CLI(<c>claude -p</c>)로 AI 요청 한 번을 실행하는 드라이버(설계 §2.3). 실행마다 새 실행 토큰을 발급해
/// <c>orandactl</c> 의 mcp-config 에 환경 변수로 넣고, 프로세스가 끝나거나 취소되면 토큰을 폐기하고 프로세스 트리를 끝낸다.
/// 도구 호출은 claude → orandactl → 파이프 → AgentGate 를 지나므로 이 드라이버는 화면에 보일 사건만 stream-json 에서 옮긴다.
/// <c>--resume</c> 때도 같은 옵션을 모두 다시 준다(<see cref="ClaudeCliArguments"/>). 시작 직후 <c>system/init</c> 으로
/// 실제 붙은 MCP 서버와 도구를 확인하고, orandactl 밖의 서버·도구가 있거나 orandactl 도구가 없으면 곧바로 끝낸다.
/// </summary>
[OrandaService(typeof(CliDriver))]
internal sealed class CliDriver : IAiDriver
{
    private const int MaxArgumentSummaryChars = 4000;


    private static readonly AiDriverCapabilities DriverCapabilities =
        new(Skills: false, Tools: true, Resume: true, LocalOnly: false, Streaming: false);

    private readonly SystemCliRunner _runner;
    private readonly ISettingsStore _settings;
    private readonly IClaudeProcessLauncher _launcher;
    private readonly Func<string?> _pathVariable;
    private readonly Func<string, bool> _fileExists;

    public CliDriver(IAgentRunTokens tokens, IAgentGate gate, IAgentBridgeEndpoint bridge, IAppDataPaths paths, ISettingsStore settings)
        : this(
            tokens,
            gate,
            bridge,
            paths,
            settings,
            new SystemClaudeProcessLauncher(),
            OrandactlPath(AppContext.BaseDirectory, File.Exists),
            LoginShellPath.Current,
            File.Exists)
    {
    }

    /// <summary>
    /// orandactl 경로. 빌드 출력에서는 <c>agent/</c> 폴더(앱 프로젝트가 복사), 게시본(설치판)에서는 앱과 같은 폴더다
    /// (앱의 자체 포함 런타임을 같이 쓴다). 앱 폴더의 orandactl 은 본체(<c>orandactl.dll</c>)가 옆에 있을 때만 쓴다:
    /// 빌드 출력의 앱 폴더에는 SDK 가 복사한 실행 파일만 있고 본체가 없다.
    /// </summary>
    internal static string OrandactlPath(string baseDirectory, Func<string, bool> fileExists)
    {
        var exe = OperatingSystem.IsWindows() ? "orandactl.exe" : "orandactl";
        var agent = Path.Combine(baseDirectory, "agent", exe);
        var beside = Path.Combine(baseDirectory, exe);
        return !fileExists(agent) && fileExists(beside) && fileExists(Path.Combine(baseDirectory, "orandactl.dll")) ? beside : agent;
    }

    /// <summary>시험용: 프로세스 실행·경로 찾기를 바꿔 넣는다.</summary>
    internal CliDriver(
        IAgentRunTokens tokens,
        IAgentGate gate,
        IAgentBridgeEndpoint bridge,
        IAppDataPaths paths,
        ISettingsStore settings,
        IClaudeProcessLauncher launcher,
        string orandactlPath,
        Func<string?> pathVariable,
        Func<string, bool> fileExists)
    {
        _runner = new SystemCliRunner(tokens, gate, bridge, paths, orandactlPath, fileExists);
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _launcher = launcher ?? throw new ArgumentNullException(nameof(launcher));
        _pathVariable = pathVariable;
        _fileExists = fileExists;
    }

    public AiDriverCapabilities Capabilities => DriverCapabilities;

    /// <summary>시스템 CLI 의 Claude Code 경로(구독 인증).</summary>
    public IAsyncEnumerable<AiEvent> RunAsync(AiRequest request, CancellationToken ct) => RunAsync(request, AiRoute.ClaudeCode, ct);

    /// <summary>
    /// 라우터가 고른 전송 대상으로 실행한다. 프로필 경로는 환경 변수(<see cref="ClaudeProfileEnvironment"/>)로 주소·키·최대 출력을 싣고,
    /// 모델은 프로필 모델만 쓴다. 키는 <paramref name="route"/> 에서만 받으며, 오류 글에는 키가 나가지 않게 가린다.
    /// </summary>
    internal async IAsyncEnumerable<AiEvent> RunAsync(AiRequest request, AiRoute route, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(route);

        // 표준 오류 끝부분·claude 결과 글·서버 오류를 되풀이한 글이 한 곳을 지나가게 해서 키가 사용자 화면으로 나가지 않게 한다.
        await foreach (var aiEvent in RunCoreAsync(request, route, ct).ConfigureAwait(false))
        {
            yield return route.ApiKey is { Length: > 0 } key ? RedactEvent(aiEvent, key) : aiEvent;
        }
    }

    private static AiEvent RedactEvent(AiEvent aiEvent, string key) => aiEvent switch
    {
        AiError error => error with { Message = SecretRedactor.Redact(error.Message, key) },
        AiTextDelta delta => delta with { Text = SecretRedactor.Redact(delta.Text, key) },
        AiFinal { Text: { } text } final => final with { Text = SecretRedactor.Redact(text, key) },
        AiToolCall call => call with { ArgumentsSummary = SecretRedactor.Redact(call.ArgumentsSummary, key) },
        _ => aiEvent,
    };

    private async IAsyncEnumerable<AiEvent> RunCoreAsync(AiRequest request, AiRoute route, [EnumeratorCancellation] CancellationToken ct)
    {
        var (variables, environmentError) = ClaudeProfileEnvironment.Resolve(route);
        if (environmentError is not null)
        {
            yield return environmentError;
            yield break;
        }

        if ((ClaudeStreamInput.Validate(request.Prompt, request.Images) ?? ClaudeStreamInput.ValidateFiles(request.Files)) is { } imageError)
        {
            yield return imageError;
            yield break;
        }

        var checkedRun = await CheckPreconditionsAsync(request, route.Profile is not null, ct).ConfigureAwait(false);
        if (checkedRun.Error is not null)
        {
            yield return checkedRun.Error;
            yield break;
        }

        var session = request.Session!;
        var aiDirectory = _runner.AiDirectory;

        // 다른 경로(다른 프로필·구독)가 만든 세션을 이어 말하면 claude 가 저장된 앞 대화를 지금 서버로 보낸다. 띄우기 전에 막는다.
        var owners = new ClaudeSessionOwners(Path.Combine(aiDirectory, "sessions"));
        // 소속 = 프로필 id + 정규화한 서버 주소: 같은 프로필의 주소를 바꾸면(사내 서버 → 외부 클라우드) 앞 대화가 새 서버로 가므로 다른 소속이다.
        var ownerId = route.Profile is { } ownerProfile ? $"{ownerProfile.Id:N}|{AiProfileUrl.CliBaseUrl(ownerProfile.BaseUrl)}" : null;
        if (request.ResumeId is { Length: > 0 } resumeId && owners.CheckResume(resumeId, ownerId) is { } resumeError)
        {
            yield return resumeError;
            yield break;
        }

        var run = _runner.Begin(session, checkedRun.PipeName!, ct);
        try
        {
            var (prepared, prepareError) = SystemCliRun.Prepare(() =>
            {
                var config = McpConfigWriter.Write(run.RunDirectory, run.OrandactlPath, run.PipeName, run.Token);
                var work = Path.Combine(aiDirectory, "work");
                Directory.CreateDirectory(work);
                return (config, work);
            });
            if (prepareError is not null)
            {
                yield return prepareError;
                yield break;
            }

            var (configPath, workDirectory) = prepared;

            // 스키마는 줄바꿈 없이 한 줄로 넘긴다(공백·줄바꿈이 든 원문은 일부 실행 경로에서 인자가 잘린다).
            var schema = request.OutputSchema is { } element ? JsonSerializer.Serialize(element) : null;

            // 프로필이면 프로필 모델만 쓴다. 요청·설정에 Claude Code 용 모델(opus 등)이 남아 있어도 프로필 서버로 나가면 안 된다.
            var model = route.Profile is { } profile ? profile.Model.Trim() : request.Model ?? checkedRun.Settings!.Model;
            var invocation = new ClaudeCliInvocation(configPath!, schema, model, request.ResumeId, request.Effort ?? checkedRun.Settings!.Effort);
            var launch = new ClaudeLaunch(
                checkedRun.Executable!,
                ClaudeCliArguments.Build(invocation),
                workDirectory!,
                ClaudeStreamInput.Build(request.Prompt, request.Images, files: request.Files), // PDF 첨부는 문서 블록으로(글 파일은 프롬프트에 이미 들어 있다)
                variables,
                route.ApiKey,
                IsolateEnvironment: route.Profile is not null,
                PathVariable: _pathVariable());

            var (started, startError) = run.Start(_launcher, launch, "claude");
            if (startError is not null)
            {
                yield return startError;
                yield break;
            }

            var parser = new ClaudeStreamParser();
            var toolNames = new Dictionary<string, string>(StringComparer.Ordinal);
            var finished = false;
            var validated = false;
            await foreach (var line in started!.ReadLinesAsync(ct).ConfigureAwait(false))
            {
                foreach (var streamEvent in parser.Parse(line))
                {
                    if (streamEvent is ClaudeSessionStarted init)
                    {
                        // 앱 도구를 켠 일반 대화는 「끔」 에서도 도구가 있어야 한다. 비었는데 넘어가면 하지 않은 일을 했다고 답할 수 있다.
                        if (ValidateInit(init, allowNoTools: session.Level == Oranda.Core.Ai.Access.AiAccessLevel.Off && !session.Run.Assistant) is { } problem)
                        {
                            yield return problem;
                            yield break;
                        }

                        validated = true;

                        // 기록은 앱에 세션 id 가 알려지기(AiStarted) 전에, 그리고 서버로 요청이 나가기 전에 남긴다. 남기지 못하면 구독 경로가 이 세션을
                        // 이어 말하게 될 수 있으므로 시작하지 않고 닫는다.
                        if (ownerId is not null && !owners.Record(init.SessionId, ownerId))
                        {
                            yield return new AiError("대화의 소속을 기록하지 못해 중단했습니다. 앱 데이터 폴더의 쓰기 권한을 확인하세요.", "session_record_failed");
                            yield break;
                        }
                    }
                    else if (!validated && streamEvent is ClaudeToolUse or ClaudeResult { IsError: false })
                    {
                        // 시작 정보(init) 없이 도구 호출이나 결과가 먼저 오면 무엇이 붙었는지 확인하지 못한 것이다. 닫는 쪽으로 실패한다.
                        yield return new AiError("claude 가 시작 정보를 보내기 전에 도구를 부르거나 결과를 냈습니다.", "init_missing");
                        yield break;
                    }

                    // 이어 말하기에서 결과의 세션 id 가 시작 때와 다르면 새 id 도 같은 소속으로 기록한다. 기록하지 못하면 앱이 그 id 로 이어 말하지 못하게 id 를 비운다.
                    var resumeRecorded = true;
                    if (ownerId is not null && streamEvent is ClaudeResult { IsError: false, SessionId: { Length: > 0 } finalSessionId })
                    {
                        resumeRecorded = owners.Record(finalSessionId, ownerId);
                    }

                    foreach (var aiEvent in Translate(streamEvent, toolNames, run.Judgements, includeCost: route.Profile is null))
                    {
                        finished |= aiEvent is AiFinal or AiError;
                        yield return !resumeRecorded && aiEvent is AiFinal final ? final with { ResumeId = null } : aiEvent;
                    }
                }
            }

            var exitCode = await started!.WaitForExitAsync(ct).ConfigureAwait(false);
            if (!finished)
            {
                var detail = started!.StandardErrorTail.Trim();
                yield return new AiError(
                    detail.Length == 0 ? $"claude 가 결과 없이 끝났습니다(종료 코드 {exitCode})." : $"claude 가 결과 없이 끝났습니다(종료 코드 {exitCode}): {detail}",
                    "cli_failed");
            }
        }
        finally
        {
            await run.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// claude 가 실제로 붙인 것을 확인한다. MCP 서버는 orandactl 하나뿐이고 연결돼 있어야 하며, 도구는 orandactl 도구 1개 이상과
    /// Claude Code 자체 도구(<see cref="ClaudeStreamParser.HarnessTools"/>: StructuredOutput·ToolSearch·Yield)뿐이어야 한다. 어긋나면 AI 가 도구 없이 지어낸 결과를 내거나 게이트를 건너뛰는 통로가 생긴다.
    /// </summary>
    /// <param name="init">claude 가 보낸 시작 정보.</param>
    /// <param name="allowNoTools">
    /// 이 실행의 허용 수준이 「끔」 이고 앱 도구도 켜지 않아(<see cref="AgentRunScope.Assistant"/>) 게이트가 도구를 하나도 내지 않는다: 도구 목록이 비어 있어도 오류로 보지 않는다.
    /// MCP 서버 연결과 낯선 도구 검사는 그대로 한다.
    /// </param>
    internal static AiError? ValidateInit(ClaudeSessionStarted init, bool allowNoTools = false)
    {
        var foreign = init.McpServers.FirstOrDefault(s => s.Name != ClaudeCliArguments.McpServerName);
        if (foreign is not null)
        {
            return new AiError($"예상하지 못한 MCP 서버가 붙었습니다: {foreign.Name}", "unexpected_mcp_server");
        }

        if (!init.McpServers.Any(s => s.Name == ClaudeCliArguments.McpServerName && s.Status == "connected"))
        {
            return new AiError("Oranda 도구 연결(orandactl)이 시작되지 않았습니다.", "bridge_unavailable");
        }

        var unexpectedTool = init.Tools.FirstOrDefault(t =>
            !t.StartsWith(ClaudeCliArguments.McpToolPrefix, StringComparison.Ordinal) && !ClaudeStreamParser.HarnessTools.Contains(t));
        if (unexpectedTool is not null)
        {
            return new AiError($"예상하지 못한 도구가 열렸습니다: {unexpectedTool}", "unexpected_tool");
        }

        return allowNoTools || init.Tools.Any(t => t.StartsWith(ClaudeCliArguments.McpToolPrefix, StringComparison.Ordinal))
            ? null
            : new AiError("Oranda 도구 목록이 비어 있습니다. 앱의 AI 연결 상태와 접속의 AI 허용 수준을 확인하세요.", "bridge_unavailable");
    }

    private static List<AiEvent> Translate(
        ClaudeStreamEvent streamEvent,
        Dictionary<string, string> toolNames,
        SystemCliJudgements judgements,
        bool includeCost)
    {
        var events = new List<AiEvent>();
        switch (streamEvent)
        {
            case ClaudeSessionStarted started:
                events.Add(new AiStarted(started.SessionId));
                break;

            case ClaudeText text:
                events.Add(new AiTextDelta(text.Text));
                break;

            case ClaudeToolUse use:
                toolNames[use.CallId] = use.ToolName;
                events.Add(new AiToolCall(use.CallId, use.ToolName, Summarize(use.InputJson)));
                break;

            case ClaudeToolResult result:
                var name = toolNames.GetValueOrDefault(result.CallId, string.Empty);
                if (judgements.TryTake(name, out var completed))
                {
                    events.Add(new AiToolResult(result.CallId, name, completed.Size, completed.Judgement, completed.Note));
                }
                else
                {
                    // 게이트를 거치지 않았다(권한 거부·연결 실패). 판단 기록이 없으면 오류 여부로만 알린다.
                    events.Add(new AiToolResult(result.CallId, name, result.Size, result.IsError ? AiToolJudgement.Failed : AiToolJudgement.Allowed));
                }

                break;

            case ClaudeResult result:
                if (result.IsError)
                {
                    // 로그인 안 됨은 따로 알린다: 화면이 「로그인」 안내와 AI 연결 도우미를 보일 수 있게.
                    events.Add(new AiError(string.IsNullOrWhiteSpace(result.Text) ? "claude 실행 오류" : result.Text, result.NotLoggedIn ? AiSetupErrorCodes.CliNotLoggedIn : "cli_error"));
                    break;
                }

                // 프로필이면 CLI 가 내는 비용은 실제 비용이 아니라(구독 기준 환산) 숨긴다.
                events.Add(new AiUsage(result.InputTokens, result.OutputTokens, includeCost ? result.CostUsd : null));
                events.Add(new AiFinal(result.StructuredOutput is null ? result.Text : null, result.StructuredOutput, result.SessionId));
                break;
        }

        return events;
    }

    private static string Summarize(string inputJson)
        => inputJson.Length <= MaxArgumentSummaryChars ? inputJson : inputJson[..MaxArgumentSummaryChars] + "…";

    private async Task<(AiError? Error, string? Executable, AiSettings? Settings, string? PipeName)> CheckPreconditionsAsync(AiRequest request, bool viaProfile, CancellationToken ct)
    {
        var (preconditionError, pipeName) = _runner.CheckPreconditions(request);
        if (preconditionError is not null)
        {
            return (preconditionError, null, null, null);
        }

        AiSettings settings;
        try
        {
            settings = (await _settings.LoadAsync(ct).ConfigureAwait(false)).Value.Ai;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (new AiError($"설정을 읽지 못했습니다: {ex.Message}", "settings_unreadable"), null, null, null);
        }

        var executable = ClaudeExecutable.Find(settings.ExecutablePath, _pathVariable(), _fileExists);
        if (executable is null)
        {
            var message = "claude 실행 파일을 찾지 못했습니다. 설정에서 경로를 지정하거나 Claude Code 를 설치하세요.";
            if (viaProfile)
            {
                message += " OpenAI 형식을 쓰면 claude 없이 연결할 수 있습니다.";
            }

            return (new AiError(message, "cli_not_found"), null, null, null);
        }

        return ClaudeExecutable.IsBatchFile(executable)
            ? (new AiError("claude.cmd 같은 배치 파일은 인자가 깨져 지원하지 않습니다. 설정에서 claude.exe 경로를 지정하세요.", "cli_unsupported"), null, null, null)
            : (null, executable, settings, pipeName);
    }
}
