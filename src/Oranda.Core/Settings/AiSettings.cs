using System.Text.Json.Serialization;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Setup;

namespace Oranda.Core.Settings;

/// <summary>AI 호출 방식(설계 §2). 새 값은 맨 끝에 추가한다.</summary>
public enum AiDriverKind
{
    /// <summary>선택 안 함. AI 단추는 설정을 안내한다.</summary>
    None,

    /// <summary>
    /// 시스템 CLI 의 Claude Code(<c>claude -p</c>). <see cref="AiSettings.ActiveProfileId"/> 가 있으면 그 프로필로 나간다.
    /// 프로필 종류는 이 enum 에 값을 더하지 않고 <see cref="AiSettings.Profiles"/> 로 표현한다:
    /// 옛 빌드가 모르는 enum 값을 읽으면 <c>JsonDocumentFile</c> 이 파일 전체를 손상으로 보고 모든 설정을 초기화하기 때문이다.
    /// </summary>
    ClaudeCode,
}

/// <summary>LLM 프로필의 제공자 종류(프리셋). 설정 파일에는 문자열로 저장된다. 모르는 값은 <see cref="Unknown"/> 으로 읽는다.</summary>
public enum AiProfilePreset
{
    /// <summary>이 빌드가 모르는 프리셋(다음 버전이 더한 값 등). 프로필 목록에는 남지만 실행할 수 없고(<c>profile_invalid</c>) 화면의 프리셋 목록에는 나오지 않는다.</summary>
    Unknown = -1,

    Anthropic,
    ZAi,
    Gemini,
    OpenAi,
    Ollama,
    LmStudio,

    /// <summary>직접 입력. <see cref="AiLlmProfile.Format"/> 을 사용자가 고른다.</summary>
    Custom,
}

/// <summary>프로필 서버의 API 형식. 형식이 실행 경로를 정한다(Anthropic = <c>claude</c> CLI, OpenAI = 앱 안 API 드라이버).</summary>
public enum AiApiFormat
{
    /// <summary>이 빌드가 모르는 형식. 실행할 수 없다(<c>profile_invalid</c>).</summary>
    Unknown = -1,

    Anthropic,
    OpenAi,
}

/// <summary>AI 가 쓰는 SQL 의 조인 문법. 파일에 키가 없으면 기본값 0 이 되므로 <see cref="Oracle"/> 을 0 으로 둔다.</summary>
public enum AiJoinSyntax
{
    /// <summary>쉼표로 나열한 FROM, WHERE 의 조인 조건, 외부 조인의 <c>(+)</c>.</summary>
    Oracle,

    /// <summary><c>JOIN … ON</c>, <c>LEFT OUTER JOIN</c> 등.</summary>
    Ansi,
}

/// <summary>
/// 사용자가 만든 LLM 접속 프로필. API 키는 이 레코드에 없고 <c>ICredentialStore</c> 의 <c>oranda:ai:{guid}</c> 키에 저장한다.
/// </summary>
public sealed record AiLlmProfile
{
    public const int DefaultMaxInputTokens = 200000;

    public const int DefaultMaxOutputTokens = 10000;

    // 손으로 고친 파일의 null·빠진 칸·0 이하 값이 그대로 들어오지 않게 칸마다 기본값으로 보정한다.
    // 배열 원소는 파일 병합(JsonDocumentFile.OverDefaults)이 기본값을 깔아 주지 않으므로 속성 쪽에서 막는다.
    private readonly string _name = "";
    private readonly string _baseUrl = "";
    private readonly string _model = "";
    private readonly int _maxInputTokens = DefaultMaxInputTokens;
    private readonly int _maxOutputTokens = DefaultMaxOutputTokens;

    public Guid Id { get; init; }

    public string Name { get => _name; init => _name = value ?? ""; }

    /// <summary>모르는 값은 <see cref="AiProfilePreset.Unknown"/> 으로 읽는다.</summary>
    [JsonConverter(typeof(TolerantEnumConverter<AiProfilePreset>))]
    public AiProfilePreset Preset { get; init; }

    /// <summary>모르는 값은 <see cref="AiApiFormat.Unknown"/> 으로 읽는다.</summary>
    [JsonConverter(typeof(TolerantEnumConverter<AiApiFormat>))]
    public AiApiFormat Format { get; init; }

    /// <summary>사용자가 입력한 그대로의 기준 URL. 요청마다 쓰는 형태는 <c>AiProfileUrl</c> 이 형식에 맞게 만든다.</summary>
    public string BaseUrl { get => _baseUrl; init => _baseUrl = value ?? ""; }

    public string Model { get => _model; init => _model = value ?? ""; }

    /// <summary>API 경로에서 보낸 입력 토큰이 이 값을 넘으면 이어 말하기를 막는다. CLI 경로는 쓰지 않는다. 0 이하는 기본값.</summary>
    public int MaxInputTokens { get => _maxInputTokens; init => _maxInputTokens = value > 0 ? value : DefaultMaxInputTokens; }

    /// <summary>API 경로는 <c>max_tokens</c>, CLI 경로는 <c>CLAUDE_CODE_MAX_OUTPUT_TOKENS</c> 로 넘긴다. 0 이하는 기본값.</summary>
    public int MaxOutputTokens { get => _maxOutputTokens; init => _maxOutputTokens = value > 0 ? value : DefaultMaxOutputTokens; }

    /// <summary>이미지 입력 지원. null = 모름(보내 보고 서버 오류를 보여 준다).</summary>
    public bool? SupportsImages { get; init; }

    /// <summary>
    /// 사용자가 「로컬 AI」 로 지정할 때의 서버 주소(D-045). 지금 <see cref="BaseUrl"/> 과 같을 때만 효력이 있어, 주소를 고치면 지정이 풀린다.
    /// 주소나 사설 대역으로 자동 판단하지 않는다. null = 지정하지 않음(기본).
    /// </summary>
    public string? LocalAiConfirmedUrl { get; init; }

    /// <summary>이 프로필이 지금 주소로 「로컬 AI」 로 지정되어 있다: 값을 가리지 않고 보낸다(<c>AiAccessPolicy.MaskLiterals</c>).</summary>
    [JsonIgnore]
    public bool IsLocalAi =>
        !string.IsNullOrWhiteSpace(LocalAiConfirmedUrl) && string.Equals(LocalAiConfirmedUrl.Trim(), BaseUrl.Trim(), StringComparison.Ordinal);
}

/// <summary>
/// 사용자가 이름과 실행 명령을 등록한 「기타 CLI」 한 줄. DB 도구와 실행 토큰 없이 글만 주고받는다.
/// 명령 문자열은 설정 파일에 평문으로 남으므로 비밀 값을 넣지 않도록 화면이 안내한다. 칸이 비었거나 읽을 수 없으면 빈 문자열이고, 빈 명령은 실행하지 않는다.
/// </summary>
public sealed record AiCustomCli
{
    private readonly string _id = "";
    private readonly string _name = "";
    private readonly string _command = "";

    /// <summary>안정 id. 이름·명령을 고쳐도 바뀌지 않는다. 선택은 <c>custom:</c> 접두어를 붙여 <see cref="AiSettings.SystemCliId"/> 에 저장한다.</summary>
    public string Id { get => _id; init => _id = value ?? ""; }

    /// <summary>화면에 보일 이름.</summary>
    public string Name { get => _name; init => _name = value ?? ""; }

    /// <summary>실행 명령 문자열(셸 없이 인자로 나눠 실행한다).</summary>
    public string Command { get => _command; init => _command = value ?? ""; }
}

/// <summary>
/// 「가벼운 일 모델」(설계 §1.2·§1.3). 칸의 뜻은 주 모델의 <see cref="AiSettings.ActiveProfileId"/>·<see cref="AiSettings.SystemCliId"/>·<see cref="AiSettings.Model"/>·<see cref="AiSettings.Effort"/> 와 같다
/// (프로필 id 가 있으면 프로필, 없으면 시스템 CLI, 그것도 없으면 Claude Code). 대상을 하나도 고르지 않았으면(<see cref="HasTarget"/> 이 거짓) 주 모델과 같다.
/// </summary>
public sealed record AiLightSettings
{
    /// <summary>쓰는 프로필 id. 목록에 없거나 읽을 수 없으면 <c>profile_missing</c> 으로 닫는다(주 모델로 넘기지 않는다).</summary>
    public Guid? ProfileId { get; init; }

    /// <summary>쓰는 시스템 CLI id(<c>codex-cli</c>·<c>custom:&lt;id&gt;</c>). null 이면 Claude Code. 프로필 id 가 있으면 보지 않는다.</summary>
    public string? SystemCliId { get; init; }

    /// <summary>Claude Code 모델 이름(<c>haiku</c> 등). null = CLI 기본.</summary>
    public string? Model { get; init; }

    /// <summary>Claude Code 추론 노력. null = CLI 기본(라우터가 가벼운 일은 <c>low</c> 로 고정한다).</summary>
    public string? Effort { get; init; }

    /// <summary>대상(프로필·시스템 CLI·Claude Code 모델)을 하나라도 골랐다. 노력만 있는 값은 대상을 고르지 않은 것으로 본다.</summary>
    [JsonIgnore]
    public bool HasTarget => ProfileId is not null || SystemCliId is not null || !string.IsNullOrWhiteSpace(Model);
}

/// <summary>설정 <c>ai</c> 섹션.</summary>
public sealed record AiSettings
{
    public AiDriverKind Driver { get; init; } = AiDriverKind.ClaudeCode;

    /// <summary>모델 이름(<c>claude --model</c> 값). null = CLI 기본.</summary>
    public string? Model { get; init; }

    /// <summary>추론 노력(<c>claude --effort</c> 값, <see cref="EffortLevels"/> 중 하나). null = CLI 기본.</summary>
    public string? Effort { get; init; }

    /// <summary>CLI 실행 파일 경로. null = PATH 에서 찾는다.</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>
    /// SQL 글의 리터럴 값을 <c>:v1</c> 로 바꿔 보낸다(연구서 §7.1). 운영 접속은 이 값과 관계없이 가리고, 「로컬 AI」 프로필로 보낼 때는 이 값과 운영 여부에 관계없이 가리지 않는다(<c>AiAccessPolicy.MaskLiterals</c>, D-045).
    /// </summary>
    public bool MaskLiterals { get; init; }

    /// <summary>
    /// 값을 가릴 때 주석(<c>--</c>·<c>/* */</c>)과 힌트(<c>/*+ */</c>)도 가린다(설정 「주석도 가리기」). 기본은 끔: 주석·힌트는 업무 설명이라 그대로 보낸다.
    /// 값을 가리는 대화(<see cref="MaskLiterals"/>·운영 접속)에만 의미가 있다. 키가 없거나 읽을 수 없는 값은 끔이다.
    /// </summary>
    [JsonConverter(typeof(TolerantFalseBoolConverter))]
    public bool MaskComments { get; init; }

    /// <summary>운영 벤치마크 제한 시간(초)의 기본값.</summary>
    public const int DefaultBenchmarkTimeoutSeconds = 30;

    /// <summary>운영 벤치마크 제한 시간(초)의 허용 범위 아래쪽 끝(0 은 제한 없음이라 따로 허용한다).</summary>
    public const int MinBenchmarkTimeoutSeconds = 5;

    /// <summary>운영 벤치마크 제한 시간(초)의 허용 범위 위쪽 끝.</summary>
    public const int MaxBenchmarkTimeoutSeconds = 3600;

    /// <summary>제한 시간(초)으로 쓸 수 있는 값인가: 0(제한 없음) 또는 5~3600.</summary>
    public static bool IsValidBenchmarkTimeout(int seconds) =>
        seconds == 0 || seconds is >= MinBenchmarkTimeoutSeconds and <= MaxBenchmarkTimeoutSeconds;

    /// <summary>범위 밖 값을 기본값(30초)으로 바꾼다. 제한 없음(0)은 명시한 값일 때만 남는다.</summary>
    public static int NormalizeBenchmarkTimeout(int seconds) => IsValidBenchmarkTimeout(seconds) ? seconds : DefaultBenchmarkTimeoutSeconds;

    /// <summary>
    /// 운영 접속의 벤치마크가 문장 하나(반복 전체)에 허용하는 시간(초). 튜닝 시작 창이 이번 실행에만 바꿀 수 있고, 그 값은 설정에 저장하지 않는다.
    /// 0 은 제한 없음(사용자가 중지할 때까지). 범위(0 또는 5~3600) 밖이거나 숫자가 아닌 값, 파일에 키가 없는 경우는 기본값 30 이다.
    /// 파일에서는 <see cref="BenchmarkTimeoutStored"/> 로 읽고 쓴다.
    /// </summary>
    [JsonIgnore]
    public int BenchmarkTimeoutSeconds
    {
        get => _benchmarkTimeoutSeconds ?? DefaultBenchmarkTimeoutSeconds;
        init => _benchmarkTimeoutSeconds = NormalizeBenchmarkTimeout(value);
    }

    /// <summary>
    /// 파일 칸(<c>benchmarkTimeoutSeconds</c>). 원본 생성 역직렬화는 파일에 없는 init 칸에도 <c>default</c> 를 넣으므로, <c>int</c> 로 받으면 키가 없는 옛 파일이
    /// 0(제한 없음)으로 읽힌다. 그래서 null 허용으로 받아 없음(null)을 30 으로 닫는다. 쓸 때는 항상 실제 값을 쓴다.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("benchmarkTimeoutSeconds")]
    [JsonConverter(typeof(TolerantBenchmarkTimeoutConverter))]
    internal int? BenchmarkTimeoutStored
    {
        get => BenchmarkTimeoutSeconds;
        init => _benchmarkTimeoutSeconds = value is { } seconds ? NormalizeBenchmarkTimeout(seconds) : null;
    }

    private readonly int? _benchmarkTimeoutSeconds;

    /// <summary>AI 튜닝의 재작성 제안과 오류 고치기가 쓸 조인 문법. 프롬프트 지시일 뿐이며 결과를 검사하거나 바꾸지 않는다. 키가 없거나 읽을 수 없는 값은 Oracle 이다.</summary>
    [JsonConverter(typeof(TolerantJoinSyntaxConverter))]
    public AiJoinSyntax JoinSyntax { get; init; }

    /// <summary>저장된 LLM 프로필 목록. 키가 없거나 null 인 파일은 빈 목록이다.</summary>
    public IReadOnlyList<AiLlmProfile> Profiles { get => _profiles; init => _profiles = value is null ? [] : [.. value.Where(p => p is not null)]; }

    // "profiles": null 이나 null 원소가 든 손으로 고친 파일도 받는다(빈 목록, null 원소 제거).
    private readonly IReadOnlyList<AiLlmProfile> _profiles = [];

    /// <summary>
    /// 쓰는 프로필 id. <see cref="Driver"/> 가 <see cref="AiDriverKind.ClaudeCode"/> 일 때 null 이면 시스템 CLI 의 Claude Code,
    /// 값이 있으면 그 프로필이다. 목록에 없으면 <c>profile_missing</c> 오류가 된다. 있는데 읽을 수 없는 값은 <see cref="Guid.Empty"/> 로 읽혀 같은 오류가 된다.
    /// </summary>
    [JsonConverter(typeof(TolerantActiveProfileIdConverter))]
    public Guid? ActiveProfileId { get; init; }

    /// <summary>
    /// 쓰는 시스템 CLI id(<c>codex-cli</c> 등). null 이면 Claude Code 다. <see cref="ActiveProfileId"/> 가 있으면 프로필이 우선이라 이 값은 보지 않는다.
    /// 읽을 수 없는 값(숫자·객체)은 <see cref="UnreadableSystemCliId"/> 로 읽혀 목록에 없는 id 가 되고, 라우터가 <c>system_cli_unavailable</c> 로 닫는다(조용히 Claude Code 로 바뀌지 않는다).
    /// <see cref="Model"/>·<see cref="Effort"/>·<see cref="ExecutablePath"/> 는 Claude Code 전용이다.
    /// </summary>
    [JsonConverter(typeof(TolerantSystemCliIdConverter))]
    public string? SystemCliId { get; init; }

    /// <summary>
    /// 사용자가 등록한 기타 CLI 목록. 키가 없거나 null 인 파일은 빈 목록이다. 객체가 아닌 원소는 건너뛰고, 칸이 깨진 원소는 그 칸만 비워(빈 명령 = 실행하지 않음) 설정 전체가 손상으로 취급되지 않게 한다.
    /// 선택은 <see cref="SystemCliId"/> 에 <c>custom:&lt;id&gt;</c> 로 저장한다: 이 목록을 모르는 옛 빌드는 목록에 없는 id 로 읽어 <c>system_cli_unavailable</c> 로 닫는다.
    /// </summary>
    [JsonConverter(typeof(TolerantCustomCliListConverter))]
    public IReadOnlyList<AiCustomCli> CustomClis { get => _customClis; init => _customClis = value is null ? [] : [.. value.Where(c => c is not null)]; }

    // "customClis": null 이나 null 원소가 든 손으로 고친 파일도 받는다(빈 목록, null 원소 제거).
    private readonly IReadOnlyList<AiCustomCli> _customClis = [];

    /// <summary>
    /// 가벼운 일 모델. null = 「주 모델과 같음」(옛 설정 그대로 동작). 새 섹션이라 스키마 버전은 그대로다.
    /// 객체가 아닌 값은 null 로, 깨진 칸은 그 칸만 읽을 수 없는 값으로 읽어 설정 파일 전체가 손상으로 취급되지 않게 한다.
    /// </summary>
    [JsonConverter(typeof(TolerantLightSettingsConverter))]
    public AiLightSettings? Light { get; init; }

    /// <summary>
    /// AI 연결 도우미의 기억(첫 실행 묻기 닫음·이어 하기). 키가 없는 옛 파일·null·객체가 아닌 값 = 기본값, 모르는 갈래·단계 = 없음(처음부터).
    /// </summary>
    [JsonConverter(typeof(TolerantAiSetupSettingsConverter))]
    public AiSetupSettings Setup { get => _setup; init => _setup = value ?? new(); }

    private readonly AiSetupSettings _setup = new();

    /// <summary>
    /// 일반 대화의 AI 에게 화면을 그릴 수 있다고 알린다(설정 「AI가 화면을 그리게 하기」, A2UI). 끄면 알리지 않는다(그래도 온 화면은 그린다).
    /// 키가 없거나 읽을 수 없는 값은 켬이다. 파일에서는 <see cref="A2uiStored"/> 로 읽고 쓴다.
    /// </summary>
    [JsonIgnore]
    public bool A2ui { get => !_a2uiOff; init => _a2uiOff = !value; }

    /// <summary>파일 칸(<c>a2ui</c>). 원본 생성 역직렬화는 파일에 없는 init 칸에도 <c>default</c>(끔)를 넣으므로 null 허용으로 받아 없음을 켬으로 읽는다.</summary>
    [JsonInclude]
    [JsonPropertyName("a2ui")]
    [JsonConverter(typeof(TolerantNullableBoolConverter))]
    internal bool? A2uiStored { get => A2ui; init => _a2uiOff = value == false; }

    private readonly bool _a2uiOff;

    /// <summary>AI 대화 입력칸의 높이(DIP). 대화 창의 손잡이로 끌어 정한다. null = 글에 맞춰 늘어난다(처음 값, 키가 없는 옛 파일).</summary>
    public double? ChatInputHeight { get; init; }

    /// <summary><see cref="ChatModel"/> 값: 대화 창에서 보내는 일은 늘 주 모델로.</summary>
    public const string ChatModelMain = "main";

    /// <summary><see cref="ChatModel"/> 값: 대화 창에서 보내는 일은 늘 가벼운 일 모델로(가벼운 일 모델이 없으면 주 모델).</summary>
    public const string ChatModelLight = "light";

    /// <summary>
    /// AI 대화의 작업 모델(대화 창 입력 줄의 「모델 ▾」 칩, 사용자 요청 2026-12-21). null·모르는 값 = 자동(명령마다 정한 등급),
    /// <see cref="ChatModelMain"/> = 늘 주 모델, <see cref="ChatModelLight"/> = 늘 가벼운 일 모델. 위키 차례는 이 값과 상관없이 주 모델이다.
    /// </summary>
    public string? ChatModel { get; init; }

    /// <summary><see cref="ChatModel"/> 이 정한 등급. 자동이면 null.</summary>
    [JsonIgnore]
    public AiTier? PinnedTier => ChatModel?.Trim().ToLowerInvariant() switch
    {
        ChatModelMain => AiTier.Main,
        ChatModelLight => AiTier.Light,
        _ => null,
    };

    /// <summary>위키 연결(<c>ai.wiki</c>, 설계 2026-12-10-llm-wiki-connection). 키가 없는 옛 파일·null = 기본값(등록 없음).</summary>
    [JsonConverter(typeof(Oranda.Core.Ai.Wiki.TolerantAiWikiSettingsConverter))]
    public Oranda.Core.Ai.Wiki.AiWikiSettings Wiki { get => _wiki; init => _wiki = value ?? new(); }

    private readonly Oranda.Core.Ai.Wiki.AiWikiSettings _wiki = new();

    /// <summary>
    /// 등급에 맞는 실행 대상 설정. <see cref="AiTier.Light"/> 이고 <see cref="Light"/> 가 대상을 골랐을 때만 주 모델 칸(프로필 id·시스템 CLI id·모델·노력)을 가벼운 일 모델 값으로 바꾼 사본을 돌려준다.
    /// 그 밖에는 이 객체 그대로다. 사본의 <see cref="Light"/> 는 null 이고, 나머지 칸(가림·프로필 목록·실행 파일 경로 등)은 그대로 둔다.
    /// </summary>
    public AiSettings ForTier(AiTier tier) =>
        tier == AiTier.Light && Light is { HasTarget: true } light
            ? this with { ActiveProfileId = light.ProfileId, SystemCliId = light.SystemCliId, Model = light.Model, Effort = light.Effort, Light = null }
            : this;

    /// <summary>읽을 수 없는 <c>systemCliId</c> 를 가리키는 id. 어떤 시스템 CLI 와도 겹치지 않는다.</summary>
    public const string UnreadableSystemCliId = "(unreadable)";

    /// <summary><c>claude --effort</c> 가 받는 값(낮은 것부터).</summary>
    public static IReadOnlyList<string> EffortLevels { get; } = ["low", "medium", "high", "xhigh", "max"];

    // 프로필 목록은 참조가 아니라 내용으로 비교한다(설정 구역별 변경 알림이 같은 값을 「바뀜」으로 보지 않게).
    public bool Equals(AiSettings? other) =>
        other is not null
        && Driver == other.Driver
        && Model == other.Model
        && Effort == other.Effort
        && ExecutablePath == other.ExecutablePath
        && MaskLiterals == other.MaskLiterals
        && MaskComments == other.MaskComments
        && A2ui == other.A2ui
        && BenchmarkTimeoutSeconds == other.BenchmarkTimeoutSeconds
        && JoinSyntax == other.JoinSyntax
        && ActiveProfileId == other.ActiveProfileId
        && string.Equals(SystemCliId, other.SystemCliId, StringComparison.Ordinal)
        && Profiles.SequenceEqual(other.Profiles)
        && CustomClis.SequenceEqual(other.CustomClis)
        && Equals(Light, other.Light)
        && Setup == other.Setup
        && Wiki == other.Wiki
        && string.Equals(ChatModel, other.ChatModel, StringComparison.Ordinal);

    public override int GetHashCode() => HashCode.Combine(Driver, Model, Effort, ExecutablePath, MaskLiterals, ActiveProfileId, Profiles.Count, HashCode.Combine(SystemCliId, BenchmarkTimeoutSeconds, JoinSyntax, CustomClis.Count, Light, Setup, MaskComments));
}

/// <summary>AI 연결 도우미 설정 칸(<c>ai.setup</c>). 화면은 도우미 창·첫 실행 묻기만 바꾼다.</summary>
public sealed record AiSetupSettings
{
    /// <summary>첫 실행 「AI 를 연결할까요?」 를 닫았다(도우미 열기·나중에 둘 다). 참이면 다시 묻지 않는다.</summary>
    public bool FirstRunPromptClosed { get; init; }

    /// <summary>마지막으로 고른 갈래(이어 하기). null = 고르기 전.</summary>
    public AiSetupPath? LastPath { get; init; }

    /// <summary>마지막에 있던 단계(이어 하기). null = 처음부터. 되살리기는 <see cref="AiSetupFlow.Restore"/>.</summary>
    public AiSetupStepId? LastStep { get; init; }

    /// <summary>갈래 B 에서 만든 프로필 id(이어 하기). null = 없음. 목록에 없는 id 면 단계가 다시 만들게 한다.</summary>
    public Guid? LastProfileId { get; init; }

    /// <summary>
    /// 마지막 연결 시험(도우미의 연결 시험 단계·설정 「AI」 탭의 「연결 시험」, ai-settings-one-place 2026-11-24). null = 아직 안 함.
    /// 설정 탭 맨 위 「연결 상태」 카드가 보인다. 비밀(키·주소)은 담지 않는다.
    /// </summary>
    public AiConnectionTestRecord? LastTest { get; init; }
}

/// <summary>연결 시험 한 번의 기록.</summary>
/// <param name="At">시험한 때.</param>
/// <param name="Succeeded">답을 받았다.</param>
/// <param name="Target">시험한 대상의 이름(Claude Code 또는 프로필 이름).</param>
/// <param name="ElapsedMs">답 시간(성공일 때).</param>
/// <param name="Error">실패 종류(실패일 때). 이 빌드가 모르는 이름은 <see cref="AiSetupErrorKind.Unknown"/> 으로 읽는다.</param>
public sealed record AiConnectionTestRecord(DateTimeOffset At, bool Succeeded, string Target, long ElapsedMs = 0, AiSetupErrorKind? Error = null);
