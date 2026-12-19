using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Wiki.Register;

namespace Oranda.Core.Ai.Wiki;

/// <summary>위키에서 SQL 을 만드는 방식(설계 2026-12-10-llm-wiki-connection §3).</summary>
public enum WikiMode
{
    /// <summary>① 위키 주인이 만든 SQL 스킬을 <c>/&lt;스킬&gt; 질문</c> 으로 부른다.</summary>
    Skill,

    /// <summary>② 스킬 없이 Karpathy 식 <c>index.md</c> 를 따라 Oranda 기본 지시문으로 푼다.</summary>
    Index,
}

/// <summary>위키를 실행할 에이전트. 스킬 폴더 위치로도 정해진다(<c>.claude/skills</c> = Claude Code, <c>.agents/skills</c> = Codex).</summary>
public enum WikiAgentKind
{
    ClaudeCode,
    Codex,
}

/// <summary>위키 폴더에서 찾은 스킬 하나.</summary>
/// <param name="Name">스킬 이름(frontmatter <c>name</c>, 없으면 폴더 이름). <c>/&lt;Name&gt;</c> 으로 부른다.</param>
/// <param name="Description">frontmatter <c>description</c>. 없으면 빈 글.</param>
/// <param name="SkillFilePath">SKILL.md 의 절대 경로.</param>
/// <param name="Agent">스킬이 놓인 폴더가 정하는 에이전트.</param>
/// <param name="AllowedTools">frontmatter <c>allowed-tools</c> 를 나눈 목록. 없으면 빈 목록.</param>
/// <param name="ContentHash">SKILL.md 내용의 SHA-256(소문자 16진). 확인을 이 값에 묶어, 파일이 바뀌면 다시 묻는다.</param>
public sealed record WikiSkill(string Name, string Description, string SkillFilePath, WikiAgentKind Agent, IReadOnlyList<string> AllowedTools, string ContentHash);

/// <summary>위키 폴더를 살핀 결과.</summary>
/// <param name="Folder">살핀 폴더(정규화한 절대 경로).</param>
/// <param name="Skills">찾은 스킬. SQL 쪽 스킬(이름·설명에 sql·쿼리·query 가 든 것)이 앞에 온다.</param>
/// <param name="IndexFiles">
/// 찾은 <c>index.md</c>(대소문자 무시)의 위키 폴더 기준 상대 경로(<c>/</c> 로 나눔). 맨 위의 것이 먼저, 그다음 두 단계 아래까지의 것을 경로 순으로
/// (예: <c>index.md</c>, <c>modules/a/index.md</c>). 숨은 폴더(<c>.git</c> 등)·<c>node_modules</c> 는 보지 않는다.
/// </param>
public sealed record WikiFolderScan(string Folder, IReadOnlyList<WikiSkill> Skills, IReadOnlyList<string> IndexFiles)
{
    /// <summary>index.md 가 하나라도 있다.</summary>
    public bool HasIndex => IndexFiles.Count > 0;

    /// <summary>Claude Code 스킬(지금 고를 수 있는 스킬)이 있다.</summary>
    public bool HasClaudeSkill => Skills.Any(s => s.Agent == WikiAgentKind.ClaudeCode);

    /// <summary>스킬이나 index.md 중 하나라도 있어 붙일 수 있다.</summary>
    public bool CanAttach => Skills.Count > 0 || HasIndex;

    /// <summary>기본 방식: 스킬이 있으면 ①, 없고 index.md 가 있으면 ②. 둘 다 없으면 null.</summary>
    public WikiMode? DefaultMode => Skills.Count > 0 ? WikiMode.Skill : HasIndex ? WikiMode.Index : null;

    /// <summary>
    /// 고른 index 파일을 이 결과에서 찾는다. <paramref name="indexPath"/> 가 null 이면(옛 항목) 맨 위 index.md.
    /// 같은 글을 먼저, 없으면 대소문자만 다른 것을 찾는다. 없으면 null.
    /// </summary>
    public string? FindIndex(string? indexPath)
    {
        if (indexPath is null)
        {
            return IndexFiles.FirstOrDefault(WikiIndexPath.IsTopLevel);
        }

        return IndexFiles.FirstOrDefault(f => string.Equals(f, indexPath, StringComparison.Ordinal))
            ?? IndexFiles.FirstOrDefault(f => string.Equals(f, indexPath, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>② 방식에서 고른 index 파일의 상대 경로 규칙.</summary>
public static class WikiIndexPath
{
    /// <summary>
    /// 설정에서 읽은 경로를 정리한다. <c>\</c> 는 <c>/</c> 로 바꾼다. 비었거나, 절대 경로(<c>/</c>·<c>\</c> 로 시작, 드라이브 글자)이거나,
    /// 빈 마디·<c>.</c>·<c>..</c> 마디가 있으면 null(위키 밖을 가리키지 못하게).
    /// </summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var text = path.Trim().Replace('\\', '/');
        if (text.StartsWith('/') || text.Contains(':', StringComparison.Ordinal))
        {
            return null;
        }

        var segments = text.Split('/');
        return segments.Any(s => s.Length == 0 || s == "." || s == "..") ? null : text;
    }

    /// <summary>위키 맨 위의 파일이다(폴더 마디가 없다).</summary>
    public static bool IsTopLevel(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return !path.Contains('/', StringComparison.Ordinal);
    }
}

/// <summary>위키 폴더를 살핀다. 시험은 가짜로 바꾼다.</summary>
public interface IWikiFolderScanner
{
    /// <summary>폴더를 살핀다. 폴더가 없거나 읽을 수 없으면 스킬 없음·index 없음으로 돌려준다(예외를 내지 않는다).</summary>
    WikiFolderScan Scan(string folder);
}

/// <summary>위키 에이전트 한 번의 실행.</summary>
/// <param name="Folder">작업 폴더 = 위키 폴더.</param>
/// <param name="Mode">방식. ① 은 Read·Grep·Glob·Bash·Write, ② 는 Read·Grep·Glob 만 켠다.</param>
/// <param name="Prompt"><c>WikiPrompt.Build</c> 가 만든 글(① 이면 첫 줄이 <c>/&lt;스킬&gt;</c>). 되묻기에 답할 때는 사용자가 쓴 답 글.</param>
/// <param name="ResumeId">되묻기에 답해 이어 실행할 세션 id. 새 실행이면 null.</param>
/// <param name="Timeout">시간 제한. 넘으면 프로세스 트리를 끝내고 <c>wiki_timeout</c> 오류를 낸다.</param>
/// <param name="Agent">실행할 에이전트. 1단계는 <see cref="WikiAgentKind.ClaudeCode"/> 만.</param>
/// <param name="Images">
/// 함께 보낼 이미지(사용자 요청 2026-12-11: 위키에도 이미지). 일반 대화와 같이 표준 입력 한 줄(stream-json)의 이미지 블록으로 싣는다(파일로 쓰지 않는다). 없으면 null.
/// </param>
/// <param name="Files">
/// 함께 보낼 파일(사용자 요청 2026-12-11: 파일 첨부). 실행기가 이 실행 전용 임시 폴더(앱 데이터 폴더 아래, 위키 폴더 밖)에 원래 이름으로 쓰고 <c>--add-dir</c> 로 열어,
/// 프롬프트 끝에 「[첨부 파일]」 줄(이름·크기·임시 경로, Read 로 읽는다)을 붙인다. 실행이 끝나면 폴더째 지운다. 없으면 null.
/// </param>
/// <param name="Profile">도구 묶음. 기본은 방식이 정한 도구.</param>
/// <param name="ReadDirectories">읽기만 더 여는 폴더(<c>--add-dir</c>, 다른 위키 등). 없으면 null.</param>
/// <param name="Model">이 실행에만 쓸 모델 이름. null 이면 설정의 모델과 노력. 설정과 다른 모델이면 노력은 그 모델의 기본값이다(가벼운 일 모델과 같다).</param>
/// <param name="AppSession">
/// 앱 도구(orandactl)를 붙일 실행 범위(설계 2026-12-18 wiki-app-tools §B). 대화에서 보낸 위키 차례만 채운다: 허용 수준 「끔」 이라 DB 도구는 없고 앱 도구만 있다.
/// 실행기는 다리가 열려 있고 orandactl 이 있을 때만 실행 토큰을 발급해 붙이고, 아니면 앱 도구 없이 돈다. null(위키 등록·점검·팀 공유)이면 붙이지 않는다.
/// 실행 범위를 만든 쪽이 실행이 끝나면 폐기한다.
/// </param>
public sealed record WikiRunRequest(
    string Folder,
    WikiMode Mode,
    string Prompt,
    string? ResumeId,
    TimeSpan Timeout,
    WikiAgentKind Agent = WikiAgentKind.ClaudeCode,
    IReadOnlyList<AiImageAttachment>? Images = null,
    IReadOnlyList<AiFileAttachment>? Files = null,
    WikiToolProfile Profile = WikiToolProfile.FromMode,
    IReadOnlyList<string>? ReadDirectories = null,
    string? Model = null,
    AgentSession? AppSession = null);

/// <summary>위키 실행이 켜는 도구 묶음. <see cref="FromMode"/> 는 방식(<see cref="WikiMode"/>)이 정한 기존 묶음.</summary>
public enum WikiToolProfile
{
    /// <summary>방식이 정한 도구(① 스킬, ② index.md). 기존 호출의 기본값.</summary>
    FromMode,

    /// <summary>위키에 글을 넣는다: Read·Grep·Glob·Edit·Write. Bash·웹은 막는다.</summary>
    Ingest,

    /// <summary>읽기만: Read·Grep·Glob.</summary>
    ReadOnly,
}

/// <summary>
/// 위키 폴더에서 에이전트를 띄워 실행한다. 일반 대화의 드라이버(<c>IAiDriver</c>)와 다른 길이다: Oranda MCP(orandactl)는 대화 위키 차례(<see cref="WikiRunRequest.AppSession"/>)에만 앱 도구로 붙이고,
/// 작업 폴더가 위키 폴더이며, 위키의 프로젝트 설정을 읽는다. 일반 대화의 실행 인자는 바꾸지 않는다.
/// 사건: <see cref="AiStarted"/>(세션 id) · <see cref="AiTextDelta"/> · <see cref="AiToolCall"/> · <see cref="AiUsage"/> · 끝에 <see cref="AiFinal"/>(답 전체 글, 세션 id) 또는 <see cref="AiError"/>.
/// 취소하면 프로세스 트리를 끝내고 <see cref="OperationCanceledException"/> 으로 끝난다.
/// </summary>
public interface IWikiAgentRunner
{
    IAsyncEnumerable<AiEvent> RunAsync(WikiRunRequest request, CancellationToken ct);
}

/// <summary>
/// 위키 실행기가 마지막으로 띄운 자식 프로세스(claude)에 넘긴 PATH(문제 보고서의 「실행 환경」 용, 읽기 전용).
/// 실행기가 이 인터페이스도 구현하면 화면이 <c>as</c> 로 꺼내 쓴다.
/// </summary>
public interface IWikiRunEnvironment
{
    /// <summary>마지막 실행의 자식 PATH. 아직 실행하지 않았으면 null.</summary>
    string? LastChildPath { get; }
}

/// <summary>등록한 위키 하나(설정 <c>ai.wiki.entries</c>).</summary>
/// <param name="Id">id.</param>
/// <param name="Name">칩·목록에 보일 이름(기본은 폴더 이름).</param>
/// <param name="Folder">위키 폴더 절대 경로.</param>
/// <param name="Mode">고른 방식.</param>
/// <param name="SkillName">① 일 때 고른 스킬 이름. ② 면 null.</param>
/// <param name="Agent">실행할 에이전트.</param>
/// <param name="ConsentHash">
/// 사용자가 확인한 내용의 지문(폴더 + 방식 + 스킬 이름 + SKILL.md 해시, ② 면 index 파일). 지금 살핀 값과 다르면 다시 확인한다.
/// null 이면 아직 확인하지 않았다.
/// </param>
/// <param name="IndexPath">
/// ② 일 때 시작할 index 파일(위키 폴더 기준 상대 경로, 예: <c>modules/a/index.md</c>). null 이면 맨 위 index.md(옛 항목). ① 이면 null.
/// </param>
public sealed record AiWikiEntry(Guid Id, string Name, string Folder, WikiMode Mode, string? SkillName, WikiAgentKind Agent, string? ConsentHash, string? IndexPath = null);

/// <summary>위키 연결 설정(<c>ai.wiki</c>). 키가 없는 옛 파일 = 기본값.</summary>
public sealed record AiWikiSettings
{
    /// <summary>
    /// 시간 제한 기본값(초, 설계 결정 4). 3분(180초)이던 것을 사용자 제보(2026-12-11: nl2sql DML 실행이 180초에 끊김)로 10분(600초)으로 올렸다.
    /// 옛 기본값 180 이 적힌 파일은 새 기본값으로 읽는다(<see cref="TolerantAiWikiSettingsConverter"/> 의 옮기기).
    /// </summary>
    public const int DefaultTimeoutSeconds = 600;

    /// <summary>옛 기본값(초). 판독기가 옮기기 표시가 없는 파일의 이 값을 <see cref="DefaultTimeoutSeconds"/> 로 읽는다.</summary>
    public const int LegacyDefaultTimeoutSeconds = 180;

    /// <summary>시간 제한 하한(초).</summary>
    public const int MinTimeoutSeconds = 30;

    /// <summary>시간 제한 상한(초, 30분).</summary>
    public const int MaxTimeoutSeconds = 1800;

    /// <summary>
    /// 「시간 늘려 다시 보내기」 가 쓸 새 제한(초): 지금 값의 두 배, 적어도 10분, 많아야 30분(<see cref="MaxTimeoutSeconds"/>).
    /// </summary>
    public static int Doubled(int seconds) => Math.Clamp(Math.Max(seconds * 2, DefaultTimeoutSeconds), MinTimeoutSeconds, MaxTimeoutSeconds);

    /// <summary>위키 AI 실행에 쓸 제한(초): 정해 둔 값이 0 보다 크면 그 값, 아니면 <see cref="DefaultTimeoutSeconds"/>.</summary>
    public static int TimeoutOrDefault(int seconds) => seconds > 0 ? seconds : DefaultTimeoutSeconds;

    /// <summary>등록한 위키.</summary>
    public IReadOnlyList<AiWikiEntry> Entries { get => _entries; init => _entries = value is null ? [] : [.. value.Where(e => e is not null)]; }

    private readonly IReadOnlyList<AiWikiEntry> _entries = [];

    /// <summary>
    /// 접속 없이 대화할 때 켜진 위키. null = 위키 없이(일반 대화). 접속이 있으면 <see cref="ByConnection"/> 을 본다(접속마다 위키를 고른다).
    /// </summary>
    public Guid? ActiveId { get; init; }

    /// <summary>
    /// 접속마다 고른 위키(접속 id → 위키 id). 표에 없는 접속은 위키 없이(일반 대화). 칩에서 고르면 지금 접속의 칸만 바뀐다.
    /// </summary>
    public IReadOnlyDictionary<Guid, Guid> ByConnection { get => _byConnection; init => _byConnection = value is null ? new Dictionary<Guid, Guid>() : new Dictionary<Guid, Guid>(value); }

    private readonly IReadOnlyDictionary<Guid, Guid> _byConnection = new Dictionary<Guid, Guid>();

    /// <summary>쿼리를 모아 두는 업무(개인 SQL 위키). null 은 빈 목록, null 항목은 버린다.</summary>
    public IReadOnlyList<SqlWikiArea> Areas { get => _areas; init => _areas = value is null ? [] : [.. value.Where(a => a is not null)]; }

    private readonly IReadOnlyList<SqlWikiArea> _areas = [];

    /// <summary>접속마다 고른 업무(접속 id → 업무 id).</summary>
    public IReadOnlyDictionary<Guid, Guid> AreaByConnection { get => _areaByConnection; init => _areaByConnection = value is null ? new Dictionary<Guid, Guid>() : new Dictionary<Guid, Guid>(value); }

    private readonly IReadOnlyDictionary<Guid, Guid> _areaByConnection = new Dictionary<Guid, Guid>();

    /// <summary>마지막으로 고른 업무. 접속 칸이 없을 때의 기본.</summary>
    public Guid? LastAreaId { get; init; }

    /// <summary>한 접속에서 한꺼번에 켤 수 있는 참고 위키 수.</summary>
    public const int MaxReferencesOn = 3;

    /// <summary>읽기만 하는 참고 위키. null 은 빈 목록, null 항목은 버린다.</summary>
    public IReadOnlyList<ReferenceWiki> References { get => _references; init => _references = value is null ? [] : [.. value.Where(r => r is not null)]; }

    private readonly IReadOnlyList<ReferenceWiki> _references = [];

    /// <summary>접속마다 기본 업무 밖에 켠 업무 id. 접속 없음은 키 <see cref="Guid.Empty"/>.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> AreasOnByConnection { get => _areasOn; init => _areasOn = CopyIds(value); }

    private readonly IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> _areasOn = new Dictionary<Guid, IReadOnlyList<Guid>>();

    /// <summary>접속마다 켠 참고 위키 id. 접속 없음은 키 <see cref="Guid.Empty"/>.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> ReferencesOnByConnection { get => _referencesOn; init => _referencesOn = CopyIds(value); }

    private readonly IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> _referencesOn = new Dictionary<Guid, IReadOnlyList<Guid>>();

    private static Dictionary<Guid, IReadOnlyList<Guid>> CopyIds(IReadOnlyDictionary<Guid, IReadOnlyList<Guid>>? value) =>
        value is null ? [] : value.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => (IReadOnlyList<Guid>)[.. p.Value.Distinct()]);

    private static Guid Key(Guid? connectionId) => connectionId ?? Guid.Empty;

    /// <summary>한 번 실행의 시간 제한(초).</summary>
    public int TimeoutSeconds { get; init; } = DefaultTimeoutSeconds;

    /// <summary>쿼리 등록(채우기·다시 생성·정리)에 쓸 모델 이름. null 이면 설정의 AI 모델. 쓸 수 없는 이름(<see cref="AiModelName"/>)은 버린다.</summary>
    public string? RegisterModel { get => _registerModel; init => _registerModel = AiModelName.Clean(value); }

    private readonly string? _registerModel;

    /// <summary>접속 없이 대화할 때 켜진 위키. <see cref="ActiveId"/> 가 목록에 없으면 null. 접속이 있으면 <see cref="ActiveFor"/> 를 쓴다.</summary>
    public AiWikiEntry? Active => Find(ActiveId);

    /// <summary>이 접속에서 켜진 위키. <paramref name="connectionId"/> 가 null·빈 값이면 접속 없음(<see cref="Active"/>). 고른 위키가 목록에 없으면 null.</summary>
    public AiWikiEntry? ActiveFor(Guid? connectionId) =>
        connectionId is { } id && id != Guid.Empty
            ? ByConnection.TryGetValue(id, out var wikiId) ? Find(wikiId) : null
            : Active;

    /// <summary>이 접속(null = 접속 없음)의 위키를 바꾼 사본. <paramref name="wikiId"/> 가 null 이면 위키 없이.</summary>
    public AiWikiSettings WithActive(Guid? connectionId, Guid? wikiId)
    {
        if (connectionId is not { } id || id == Guid.Empty)
        {
            return this with { ActiveId = wikiId };
        }

        var map = new Dictionary<Guid, Guid>(ByConnection);
        if (wikiId is { } wiki)
        {
            map[id] = wiki;
        }
        else
        {
            map.Remove(id);
        }

        return this with { ByConnection = map };
    }

    /// <summary>위키 하나를 지운 사본. 그 위키를 고른 접속·접속 없음 칸도 비운다.</summary>
    public AiWikiSettings WithoutEntry(Guid wikiId) => this with
    {
        Entries = [.. Entries.Where(e => e.Id != wikiId)],
        ActiveId = ActiveId == wikiId ? null : ActiveId,
        ByConnection = ByConnection.Where(p => p.Value != wikiId).ToDictionary(p => p.Key, p => p.Value),
    };

    /// <summary>
    /// 업무 하나를 지운 사본. 그 업무 SQL 폴더의 위키 항목(<see cref="WithoutEntry"/> 와 같은 정리)과 접속별 업무 칸·켬·마지막 업무에서도 지운다.
    /// </summary>
    public AiWikiSettings WithoutArea(Guid areaId)
    {
        var area = Areas.FirstOrDefault(a => a.Id == areaId);
        var next = this;
        if (area is not null)
        {
            foreach (var entry in Entries.Where(e => WikiNames.SameFolder(e.Folder, area.SqlFolder)).ToList())
            {
                next = next.WithoutEntry(entry.Id);
            }
        }

        return next with
        {
            Areas = [.. Areas.Where(a => a.Id != areaId)],
            AreaByConnection = AreaByConnection.Where(p => p.Value != areaId).ToDictionary(p => p.Key, p => p.Value),
            AreasOnByConnection = AreasOnByConnection
                .Select(p => (p.Key, Ids: (IReadOnlyList<Guid>)[.. p.Value.Where(i => i != areaId)]))
                .Where(p => p.Ids.Count > 0)
                .ToDictionary(p => p.Key, p => p.Ids),
            LastAreaId = LastAreaId == areaId ? null : LastAreaId,
        };
    }

    /// <summary>
    /// 같은 id 업무의 이름·홈을 바꾼 사본(없는 id 면 그대로). 그 업무 위키 항목(폴더가 옛 SQL 폴더인 것)은
    /// 홈이 바뀌면 <c>Folder</c> 를 새 SQL 폴더로(동의 해시는 지워 다시 묻는다), 이름이 바뀌면 이름이 옛 「&lt;이름&gt; · SQL」 일 때만 새 이름으로 바꾼다(사용자가 고친 이름은 둔다).
    /// </summary>
    public AiWikiSettings WithAreaChanged(SqlWikiArea area)
    {
        ArgumentNullException.ThrowIfNull(area);
        var old = Areas.FirstOrDefault(a => a.Id == area.Id);
        if (old is null)
        {
            return this;
        }

        var folderChanged = !WikiNames.SameFolder(old.SqlFolder, area.SqlFolder);
        var oldEntryName = old.Name + " · SQL";
        var entries = Entries.Select(e =>
        {
            if (!WikiNames.SameFolder(e.Folder, old.SqlFolder))
            {
                return e;
            }

            var name = e.Name == oldEntryName && old.Name != area.Name ? area.Name + " · SQL" : e.Name;
            return folderChanged ? e with { Name = name, Folder = area.SqlFolder, ConsentHash = null } : e with { Name = name };
        }).ToList();
        return WithArea(area) with { Entries = entries };
    }

    /// <summary>이 접속의 업무. 접속 칸이 있으면 그 업무, 없으면 <see cref="LastAreaId"/> 업무. 목록에 없으면 null.</summary>
    public SqlWikiArea? AreaFor(Guid? connectionId)
    {
        Guid? areaId = connectionId is { } id && id != Guid.Empty && AreaByConnection.TryGetValue(id, out var mapped) ? mapped : LastAreaId;
        return areaId is { } wanted ? Areas.FirstOrDefault(a => a.Id == wanted) : null;
    }

    /// <summary>
    /// 이 접속(null·빈 값 = 접속 없음, 키 <see cref="Guid.Empty"/>)에 사용자가 정해 둔 기본 업무. 접속 칸만 보고 <see cref="LastAreaId"/> 로 대신하지 않는다.
    /// AI 질문 범위(<see cref="AreasOnFor"/>·질문 범위 계산·칩 메뉴·위키 점검)는 이것을 쓴다: 다른 접속에서 등록한 업무가 이 접속의 질문 범위로 새지 않게.
    /// 등록할 곳 고르기는 <see cref="AreaFor"/>(마지막 업무로 대신함)를 쓴다. 목록에 없으면 null.
    /// </summary>
    public SqlWikiArea? ExplicitAreaFor(Guid? connectionId) =>
        AreaByConnection.TryGetValue(Key(connectionId), out var areaId) ? Areas.FirstOrDefault(a => a.Id == areaId) : null;

    /// <summary>업무 하나를 넣은 사본. 같은 id 는 바꾸고 없으면 붙인다.</summary>
    public AiWikiSettings WithArea(SqlWikiArea area)
    {
        ArgumentNullException.ThrowIfNull(area);
        var list = Areas.ToList();
        var index = list.FindIndex(a => a.Id == area.Id);
        if (index >= 0)
        {
            list[index] = area;
        }
        else
        {
            list.Add(area);
        }

        return this with { Areas = list };
    }

    /// <summary>이 접속의 업무 칸(접속 없음은 키 <see cref="Guid.Empty"/>)을 적고, 언제나 마지막 업무를 바꾼 사본.</summary>
    public AiWikiSettings WithAreaFor(Guid? connectionId, Guid areaId) =>
        this with { AreaByConnection = new Dictionary<Guid, Guid>(AreaByConnection) { [Key(connectionId)] = areaId }, LastAreaId = areaId };

    /// <summary>
    /// 이 접속에서 켜진 업무: 기본 업무(<see cref="ExplicitAreaFor"/>, 있을 때만)를 맨 앞에, 그 뒤 켠 업무를 <see cref="Areas"/> 순서로. 없는 id 는 빼고 중복은 없다.
    /// </summary>
    public IReadOnlyList<SqlWikiArea> AreasOnFor(Guid? connectionId)
    {
        var result = new List<SqlWikiArea>();
        var primary = ExplicitAreaFor(connectionId);
        if (primary is not null)
        {
            result.Add(primary);
        }

        if (AreasOnByConnection.TryGetValue(Key(connectionId), out var ids))
        {
            result.AddRange(Areas.Where(a => ids.Contains(a.Id) && a.Id != primary?.Id));
        }

        return result;
    }

    /// <summary>
    /// 이 접속에서 업무를 켜거나 끈 사본. 기본 업무를 끄는 호출·목록에 없는 업무를 켜는 호출은 아무것도 바꾸지 않는다.
    /// </summary>
    public AiWikiSettings WithAreaOn(Guid? connectionId, Guid areaId, bool on)
    {
        if (on ? Areas.All(a => a.Id != areaId) : ExplicitAreaFor(connectionId)?.Id == areaId)
        {
            return this;
        }

        var key = Key(connectionId);
        var current = AreasOnByConnection.TryGetValue(key, out var ids) ? ids : [];
        if (current.Contains(areaId) == on)
        {
            return this;
        }

        return this with { AreasOnByConnection = WithIds(AreasOnByConnection, key, on ? [.. current, areaId] : [.. current.Where(i => i != areaId)]) };
    }

    /// <summary>이 접속에서 켜진 참고 위키(<see cref="References"/> 순서, 없는 id 는 뺀다).</summary>
    public IReadOnlyList<ReferenceWiki> ReferencesOnFor(Guid? connectionId) =>
        ReferencesOnByConnection.TryGetValue(Key(connectionId), out var ids) ? [.. References.Where(r => ids.Contains(r.Id))] : [];

    /// <summary>이 접속에서 참고 위키를 켜거나 끈 사본. 이미 <see cref="MaxReferencesOn"/> 개가 켜져 있으면 켜기는 바꾸지 않는다(같은 인스턴스).</summary>
    public AiWikiSettings WithReferenceOn(Guid? connectionId, Guid referenceId, bool on)
    {
        var key = Key(connectionId);
        var current = ReferencesOnByConnection.TryGetValue(key, out var ids) ? ids : [];
        if (current.Contains(referenceId) == on || (on && (References.All(r => r.Id != referenceId) || current.Count >= MaxReferencesOn)))
        {
            return this;
        }

        return this with { ReferencesOnByConnection = WithIds(ReferencesOnByConnection, key, on ? [.. current, referenceId] : [.. current.Where(i => i != referenceId)]) };
    }

    /// <summary>참고 위키 하나를 넣은 사본. 같은 id 는 바꿔 끼운다.</summary>
    public AiWikiSettings WithReference(ReferenceWiki reference)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var list = References.ToList();
        var index = list.FindIndex(r => r.Id == reference.Id);
        if (index >= 0)
        {
            list[index] = reference;
        }
        else
        {
            list.Add(reference);
        }

        return this with { References = list };
    }

    /// <summary>참고 위키 하나를 지운 사본. 모든 접속의 켬에서도 지운다.</summary>
    public AiWikiSettings WithoutReference(Guid id) => this with
    {
        References = [.. References.Where(r => r.Id != id)],
        ReferencesOnByConnection = ReferencesOnByConnection
            .Select(p => (p.Key, Ids: (IReadOnlyList<Guid>)[.. p.Value.Where(i => i != id)]))
            .Where(p => p.Ids.Count > 0)
            .ToDictionary(p => p.Key, p => p.Ids),
    };

    private static Dictionary<Guid, IReadOnlyList<Guid>> WithIds(IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> map, Guid key, List<Guid> ids)
    {
        var copy = new Dictionary<Guid, IReadOnlyList<Guid>>(map);
        if (ids.Count > 0)
        {
            copy[key] = ids;
        }
        else
        {
            copy.Remove(key);
        }

        return copy;
    }

    private static bool SameIds(IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> a, IReadOnlyDictionary<Guid, IReadOnlyList<Guid>> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var v) && p.Value.SequenceEqual(v));

    private AiWikiEntry? Find(Guid? wikiId) => wikiId is { } id ? Entries.FirstOrDefault(e => e.Id == id) : null;

    public bool Equals(AiWikiSettings? other) =>
        other is not null
        && ActiveId == other.ActiveId
        && TimeoutSeconds == other.TimeoutSeconds
        && RegisterModel == other.RegisterModel
        && Entries.SequenceEqual(other.Entries)
        && ByConnection.Count == other.ByConnection.Count
        && ByConnection.All(p => other.ByConnection.TryGetValue(p.Key, out var v) && v == p.Value)
        && LastAreaId == other.LastAreaId
        && Areas.SequenceEqual(other.Areas)
        && AreaByConnection.Count == other.AreaByConnection.Count
        && AreaByConnection.All(p => other.AreaByConnection.TryGetValue(p.Key, out var v) && v == p.Value)
        && References.SequenceEqual(other.References)
        && SameIds(AreasOnByConnection, other.AreasOnByConnection)
        && SameIds(ReferencesOnByConnection, other.ReferencesOnByConnection);

    public override int GetHashCode() => HashCode.Combine(ActiveId, TimeoutSeconds, Entries.Count, Areas.Count, References.Count);
}

/// <summary>
/// 위키 확인의 지문(설계 §4 3단계). 폴더·방식·스킬 이름·SKILL.md 해시, ② 면 고른 index 파일 중 하나라도 바뀌면 값이 달라져 다시 묻는다.
/// ② 의 맨 위 index.md(또는 null = 옛 항목)는 index 파일을 넣기 전과 같은 값이 나와, 이미 확인한 위키를 다시 묻지 않는다.
/// </summary>
public static class WikiConsent
{
    public static string Fingerprint(string folder, WikiMode mode, WikiSkill? skill, string? indexPath = null)
    {
        ArgumentNullException.ThrowIfNull(folder);
        var text = string.Join('\n', folder, mode.ToString(), skill?.Name ?? string.Empty, skill?.ContentHash ?? string.Empty, skill?.Agent.ToString() ?? string.Empty);
        if (mode == WikiMode.Index && indexPath is not null && !WikiIndexPath.IsTopLevel(indexPath))
        {
            text += "\nindex:" + indexPath;
        }

        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text));
        return Convert.ToHexStringLower(hash);
    }
}
