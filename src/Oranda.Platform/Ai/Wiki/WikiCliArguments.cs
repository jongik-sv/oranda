using Oranda.Core.Ai.Wiki;
using Oranda.Core.Settings;

namespace Oranda.Platform.Ai.Wiki;

/// <summary>위키 폴더에서 claude -p 한 번의 실행에 필요한 값. 계약(<see cref="WikiRunRequest"/>)과 무관한 내부 형태다.</summary>
/// <param name="McpConfigPath">이 실행 전용 빈 mcp-config(<c>{"mcpServers":{}}</c>) 파일 경로.</param>
/// <param name="Mode">방식. 켤 도구를 정한다(<see cref="WikiCliArguments.ToolsFor"/>).</param>
/// <param name="Model">모델 이름이나 별칭. null 이면 claude 기본값.</param>
/// <param name="Effort">추론 노력. null 이나 모르는 값이면 claude 기본값.</param>
/// <param name="ResumeId">되묻기에 답해 이어 실행할 세션 id. 새 실행이면 null.</param>
/// <param name="AddDirectory">첨부 파일을 쓴 이 실행 전용 폴더(<c>--add-dir</c>, 사용자 요청 2026-12-11). 첨부가 없으면 null.</param>
/// <param name="Profile">도구 묶음. <see cref="WikiToolProfile.FromMode"/> 면 방식이 정한다.</param>
/// <param name="ReadDirectories">읽기용으로 더 여는 폴더들(폴더마다 <c>--add-dir</c> 한 쌍). 없으면 null.</param>
internal sealed record WikiCliInvocation(string McpConfigPath, WikiMode Mode, string? Model = null, string? Effort = null, string? ResumeId = null, string? AddDirectory = null, WikiToolProfile Profile = WikiToolProfile.FromMode, IReadOnlyList<string>? ReadDirectories = null);

/// <summary>
/// 위키 실행의 claude -p 인자 목록(설계 2026-12-10-llm-wiki-connection §3·§6·§8, 2026-12-10 실측 탐침으로 확인한 조합).
/// 일반 대화의 <c>ClaudeCliArguments</c> 와 다른 길이다: 위키 폴더의 프로젝트 설정(스킬·CLAUDE.md)을 읽고, 방식에 따라 파일 도구를 켠다.
/// 빈 mcp-config + <c>--strict-mcp-config</c> 로 orandactl 도 위키의 MCP 서버도 붙지 않는다. 프롬프트는 인자로 싣지 않고 표준 입력으로 넘긴다.
/// </summary>
internal static class WikiCliArguments
{
    /// <summary>① 스킬: 스킬이 스크립트를 돌리고 임시 파일을 쓴다.</summary>
    internal static readonly IReadOnlyList<string> SkillTools = ["Read", "Grep", "Glob", "Bash", "Write"];

    /// <summary>② index.md: 읽기만 한다.</summary>
    internal static readonly IReadOnlyList<string> IndexTools = ["Read", "Grep", "Glob"];

    private static readonly IReadOnlyList<string> SkillDisallowed = ["WebFetch", "WebSearch"];

    /// <summary>넣기(ingest): 위키 글을 고친다. 셸·웹은 막는다.</summary>
    internal static readonly IReadOnlyList<string> IngestTools = ["Read", "Grep", "Glob", "Edit", "Write"];

    private static readonly IReadOnlyList<string> IngestDisallowed = ["Bash", "WebFetch", "WebSearch"];

    private static readonly IReadOnlyList<string> IndexDisallowed = ["Bash", "Write", "Edit", "WebFetch", "WebSearch"];

    /// <summary>방식이 켜는 도구. 인자(<c>--tools</c>·<c>--allowedTools</c>)와 시작 검증·도중 감시가 모두 이 목록 하나를 쓴다.</summary>
    public static IReadOnlyList<string> ToolsFor(WikiMode mode) => ToolsFor(mode, WikiToolProfile.FromMode);

    /// <summary>방식과 도구 묶음이 켜는 도구. <see cref="WikiToolProfile.FromMode"/> 가 아니면 방식은 무시한다.</summary>
    public static IReadOnlyList<string> ToolsFor(WikiMode mode, WikiToolProfile profile) => profile switch
    {
        WikiToolProfile.Ingest => IngestTools,
        WikiToolProfile.ReadOnly => IndexTools,
        _ => mode == WikiMode.Skill ? SkillTools : IndexTools,
    };

    /// <summary>방식이 막는 도구(<c>--disallowedTools</c>).</summary>
    public static IReadOnlyList<string> DisallowedFor(WikiMode mode) => DisallowedFor(mode, WikiToolProfile.FromMode);

    /// <summary>방식과 도구 묶음이 막는 도구.</summary>
    public static IReadOnlyList<string> DisallowedFor(WikiMode mode, WikiToolProfile profile) => profile switch
    {
        WikiToolProfile.Ingest => IngestDisallowed,
        WikiToolProfile.ReadOnly => IndexDisallowed,
        _ => mode == WikiMode.Skill ? SkillDisallowed : IndexDisallowed,
    };

    public static IReadOnlyList<string> Build(WikiCliInvocation invocation)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        var tools = string.Join(',', ToolsFor(invocation.Mode, invocation.Profile));
        var arguments = new List<string>
        {
            "-p",
            "--setting-sources", "project",

            // 빈 mcp-config + strict: 사용자·위키의 MCP 서버와 claude.ai 커넥터가 붙지 않는다(이어 실행 때도 다시 준다).
            "--mcp-config", invocation.McpConfigPath,
            "--strict-mcp-config",
            "--tools", tools,
            "--allowedTools", tools,
            "--output-format", "stream-json",
            "--input-format", "stream-json",
            "--verbose",
        };

        if (invocation.Model?.Trim() is { Length: > 0 } model)
        {
            arguments.Add("--model");
            arguments.Add(model);
        }

        if (invocation.Effort?.Trim().ToLowerInvariant() is { } effort && AiSettings.EffortLevels.Contains(effort))
        {
            arguments.Add("--effort");
            arguments.Add(effort);
        }

        if (invocation.ResumeId is { Length: > 0 } resumeId)
        {
            arguments.Add("--resume");
            arguments.Add(resumeId);
        }

        // 첨부 파일 폴더: 위키 폴더 밖이라 Read 가 읽을 수 있게 작업 폴더로 더한다(도구는 늘리지 않는다).
        if (invocation.AddDirectory is { Length: > 0 } addDirectory)
        {
            arguments.Add("--add-dir");
            arguments.Add(addDirectory);
        }

        // 읽기 폴더(다른 위키 등): 폴더마다 한 쌍. 공백·한글 경로도 한 인자로 넘긴다.
        foreach (var directory in invocation.ReadDirectories ?? [])
        {
            arguments.Add("--add-dir");
            arguments.Add(directory);
        }

        // 가변 인자 옵션이라 마지막에 둔다(뒤에 오는 값을 도구 이름으로 삼킨다).
        arguments.Add("--disallowedTools");
        arguments.AddRange(DisallowedFor(invocation.Mode, invocation.Profile));
        return arguments;
    }
}
