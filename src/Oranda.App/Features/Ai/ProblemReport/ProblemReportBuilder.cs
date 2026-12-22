using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.Ai.Chat;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using static Oranda.App.Features.Ai.ProblemReport.ProblemReportText;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>보고서에 넣을 부분(대화 상자의 체크 상자). 기본은 전부.</summary>
[Flags]
public enum ProblemReportSections
{
    None = 0,
    Conversation = 1,
    WikiPrompts = 2,
    WikiTools = 4,
    AppLog = 8,
    Environment = 16,
    All = Conversation | WikiPrompts | WikiTools | AppLog | Environment,
}

/// <summary>환경 요약(접속은 DBMS 와 환경 라벨만, 위키 폴더 경로는 그대로).</summary>
public sealed record ProblemReportEnvironment
{
    public string AppVersion { get; init; } = string.Empty;

    public string Os { get; init; } = string.Empty;

    public string DotNet { get; init; } = string.Empty;

    public string UiLanguage { get; init; } = string.Empty;

    /// <summary>보낼 곳(대화 창 제목 줄의 모델 이름: 프로필 이름 또는 Claude Code).</summary>
    public string AiTarget { get; init; } = string.Empty;

    public string? Model { get; init; }

    public string? Effort { get; init; }

    public bool MaskLiterals { get; init; }

    public int WikiTimeoutSeconds { get; init; } = AiWikiSettings.DefaultTimeoutSeconds;

    public IReadOnlyList<AiWikiEntry> Wikis { get; init; } = [];

    /// <summary>지금 접속의 DBMS. 접속이 없으면 null.</summary>
    public string? ConnectionDbms { get; init; }

    /// <summary>지금 접속의 환경 라벨(Development·Test·Production). 접속이 없으면 null.</summary>
    public string? ConnectionEnvironment { get; init; }

    /// <summary>지금 접속의 이름(사용자가 붙인 것). 가릴 값이 들어 있으면 그 부분만 가린다. 접속이 없으면 null.</summary>
    public string? ConnectionName { get; init; }

    /// <summary>지금 접속에서 질문이 갈 위키 이름(위키 칩). 위키 없이면 null.</summary>
    public string? ConnectionWiki { get; init; }

    /// <summary>위키를 쓸 수 없는 까닭(Claude Code 가 아님 등). 쓸 수 있으면 null.</summary>
    public string? WikiBlockedReason { get; init; }

    /// <summary>대화 종류: 명령·튜닝 대화(이어 친 글도 그 대화로 간다)면 참, 일반 대화면 거짓.</summary>
    public bool CommandConversation { get; init; }

    /// <summary>가벼운 일 모델(설정). 「주 모델과 같음」 이면 null.</summary>
    public string? LightModel { get; init; }

    /// <summary>대화 창의 작업 모델(「모델 ▾」 칩 글).</summary>
    public string? ChatModel { get; init; }
}

/// <summary>보고서 한 벌의 재료.</summary>
public sealed record ProblemReportInput
{
    public DateTimeOffset CreatedAt { get; init; }

    /// <summary>시각을 적을 시간대. null 이면 이 컴퓨터의 시간대.</summary>
    public TimeZoneInfo? TimeZone { get; init; }

    public ProblemReportSections Sections { get; init; } = ProblemReportSections.All;

    public string? Memo { get; init; }

    public ProblemReportEnvironment? Environment { get; init; }

    public IReadOnlyList<(DateTime AtUtc, ChatEntry Entry)> Conversation { get; init; } = [];

    public IReadOnlyList<WikiTurnRecord> WikiTurns { get; init; } = [];

    /// <summary>오늘 앱 로그에서 고른 줄(<see cref="ProblemReportLog"/>). 로그 파일이 없으면 null.</summary>
    public IReadOnlyList<string>? AppLog { get; init; }

    /// <summary>글자 그대로 가릴 값(접속 프로필의 사용자·호스트 등).</summary>
    public IReadOnlyList<string> Secrets { get; init; } = [];

    /// <summary>실행 환경(PATH·명령 위치·시작 방식). 「환경 요약」 을 넣을 때 함께 넣는다. 없으면 그 절을 쓰지 않는다.</summary>
    public ProblemReportRuntime? Runtime { get; init; }

    /// <summary>이 PC 사용자의 홈 폴더: 도구 출력·진단·실행 환경에서 <c>~</c> 로 바꾼다. null 이면 바꾸지 않는다.</summary>
    public string? HomeFolder { get; init; }
}

/// <summary>zip 에 넣을 파일들. 넣지 않는 부분은 null.</summary>
public sealed record ProblemReportFiles(string ReportMd, string? WikiTurnsJson, string? ToolsJson, string? AppLog)
{
    public const string ReportName = "report.md";
    public const string WikiTurnsName = "wiki-turns.json";
    public const string ToolsName = "tools.json";
    public const string AppLogName = "app-log.txt";

    /// <summary>zip 안의 (이름, 글) 목록.</summary>
    public IEnumerable<(string Name, string Text)> Entries()
    {
        yield return (ReportName, ReportMd);
        if (WikiTurnsJson is { } turns)
        {
            yield return (WikiTurnsName, turns);
        }

        if (ToolsJson is { } tools)
        {
            yield return (ToolsName, tools);
        }

        if (AppLog is { } log)
        {
            yield return (AppLogName, log);
        }
    }

    /// <summary>zip 으로 쓴다(UTF-8, BOM 없음).</summary>
    public void WriteZip(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var (name, text) in Entries())
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(text);
        }
    }

    /// <summary>zip 바이트.</summary>
    public byte[] ToZipBytes()
    {
        using var buffer = new MemoryStream();
        WriteZip(buffer);
        return buffer.ToArray();
    }
}

/// <summary>
/// 문제 보고서(report.md·wiki-turns.json·tools.json·app-log.txt)를 만든다. 모든 글은 <see cref="ProblemReportScrubber"/> 를 거친다
/// (환경 요약은 버전 번호가 IP 로 보이지 않게 글자 그대로의 값만 가린다). 체크하지 않은 부분은 report.md 에도 zip 에도 넣지 않는다.
/// 가리는 대화의 위키 차례는 보낸 그대로(가린 SQL)를 적고, 「Oranda 가 한 일」 의 바인드 값은 <see cref="Masked"/> 로 바꾼다(되살린 값이 들어갈 수 있다).
/// </summary>
public static partial class ProblemReportBuilder
{
    /// <summary>대화 줄 하나의 최대 길이.</summary>
    public const int MaxEntryLength = 20_000;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>기본 파일 이름: <c>oranda-report-yyyyMMdd-HHmmss.zip</c>.</summary>
    public static string SuggestName(DateTimeOffset at) => "oranda-report-" + at.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip";

    public static ProblemReportFiles Build(ProblemReportInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var scrubber = new ProblemReportScrubber(input.Secrets);
        var sections = input.Sections;
        var zone = input.TimeZone ?? TimeZoneInfo.Local;

        // 본문을 먼저 만들어 바꾼 곳 수를 센 뒤 머리를 붙인다.
        var body = new StringBuilder();
        AppendMemo(body, input, scrubber);
        if (sections.HasFlag(ProblemReportSections.Environment) && input.Environment is { } environment)
        {
            AppendEnvironment(body, environment, scrubber);
        }

        if (sections.HasFlag(ProblemReportSections.Environment) && input.Runtime is { } runtime)
        {
            AppendRuntime(body, runtime, scrubber, input.HomeFolder);
        }

        var maskedActions = MaskedActions(input.WikiTurns);
        if (sections.HasFlag(ProblemReportSections.Conversation))
        {
            AppendConversation(body, input.Conversation, maskedActions, scrubber, zone, input.HomeFolder);
        }

        if (sections.HasFlag(ProblemReportSections.WikiPrompts) || sections.HasFlag(ProblemReportSections.WikiTools))
        {
            AppendWikiTurns(body, input.WikiTurns, sections, scrubber, zone, input.HomeFolder);
        }

        string? appLog = null;
        if (sections.HasFlag(ProblemReportSections.AppLog))
        {
            appLog = input.AppLog is { } lines ? string.Join('\n', lines.Select(scrubber.Scrub)) + (lines.Count > 0 ? "\n" : string.Empty) : string.Empty;
            body.Append("## ").AppendLine(L(AppLogHeading)).AppendLine();
            body.AppendLine(input.AppLog is { } shown ? F(AppLogLines, shown.Count) : L(AppLogMissing)).AppendLine();
        }

        var wikiTurnsJson = sections.HasFlag(ProblemReportSections.WikiPrompts) ? WikiTurnsJson(input.WikiTurns, sections, scrubber, input.HomeFolder) : null;
        var toolsJson = sections.HasFlag(ProblemReportSections.WikiTools) ? ToolsJson(input.WikiTurns, scrubber, input.HomeFolder) : null;

        var head = new StringBuilder();
        head.Append("# ").AppendLine(L(ReportHeading)).AppendLine();
        head.Append("> ").AppendLine(F(RemovedLine, scrubber.Count));
        if (input.WikiTurns.Any(t => t.Masking))
        {
            head.Append("> ").AppendLine(L(MaskingLine));
        }

        head.AppendLine();
        head.AppendLine(F(CreatedAt, input.CreatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)));
        if (LeftOutText(sections) is { } leftOut)
        {
            head.AppendLine().AppendLine(F(LeftOut, leftOut));
        }

        head.AppendLine();
        return new ProblemReportFiles(head.ToString() + body, wikiTurnsJson, toolsJson, appLog);
    }

    private static string? LeftOutText(ProblemReportSections sections)
    {
        var names = new List<string>();
        Add(ProblemReportSections.Conversation, Conversation);
        Add(ProblemReportSections.WikiPrompts, WikiPrompts);
        Add(ProblemReportSections.WikiTools, WikiTools);
        Add(ProblemReportSections.AppLog, AppLog);
        Add(ProblemReportSections.Environment, ProblemReportText.Environment);
        return names.Count == 0 ? null : string.Join(", ", names);

        void Add(ProblemReportSections flag, string name)
        {
            if (!sections.HasFlag(flag))
            {
                names.Add(L(name));
            }
        }
    }

    private static void AppendMemo(StringBuilder sb, ProblemReportInput input, ProblemReportScrubber scrubber)
    {
        sb.Append("## ").AppendLine(L(MemoHeading)).AppendLine();
        sb.AppendLine(string.IsNullOrWhiteSpace(input.Memo) ? L(NoMemo) : scrubber.Scrub(input.Memo.Trim())).AppendLine();
    }

    private static void AppendEnvironment(StringBuilder sb, ProblemReportEnvironment env, ProblemReportScrubber scrubber)
    {
        sb.Append("## ").AppendLine(L(EnvironmentHeading)).AppendLine();
        var lines = new List<(string Key, string Value)>
        {
            (EnvVersion, env.AppVersion),
            (EnvOs, env.Os),
            (EnvDotNet, env.DotNet),
            (EnvLanguage, env.UiLanguage),
            (EnvTarget, env.AiTarget),
            (EnvModel, env.Model ?? L(Default)),
            (EnvEffort, env.Effort ?? L(Default)),
            (EnvMaskLiterals, L(env.MaskLiterals ? On : Off)),
            (EnvWikiTimeout, F(Seconds, env.WikiTimeoutSeconds)),
            (EnvLightModel, env.LightModel ?? L(EnvLightSameAsMain)),
            (EnvChatModel, env.ChatModel ?? L(Default)),
            (EnvConversationKind, L(env.CommandConversation ? EnvCommandConversation : EnvGeneralConversation)),
            (EnvConnection, env.ConnectionDbms is null ? L(EnvNoConnection)
                : env.ConnectionDbms + " · " + (env.ConnectionEnvironment ?? "?") + (string.IsNullOrWhiteSpace(env.ConnectionName) ? string.Empty : " · 「" + env.ConnectionName.Trim() + "」")),
            (EnvConnectionWiki, env.WikiBlockedReason is { } blocked ? F(EnvWikiBlocked, blocked) : env.ConnectionWiki ?? L(EnvNoConnectionWiki)),
        };
        foreach (var (key, value) in lines)
        {
            sb.Append("- ").Append(L(key)).Append(": ").AppendLine(scrubber.ScrubSecrets(value));
        }

        sb.Append("- ").Append(L(EnvWikis)).Append(": ").AppendLine(env.Wikis.Count == 0 ? L(EnvNoWikis) : string.Empty);
        foreach (var wiki in env.Wikis)
        {
            var line = F(WikiLine, wiki.Name, WikiModeText(wiki.Mode, wiki.SkillName, wiki.IndexPath), wiki.Agent, wiki.Folder);
            sb.Append("  - ").AppendLine(scrubber.ScrubSecrets(line));
        }

        sb.AppendLine();
    }

    /// <summary>
    /// 「실행 환경」: PATH 출처·시작 방식·앱 폴더·PATH 항목(없는 폴더 표시)·명령 위치·Python 인코딩 변수. 경로는 홈을 <c>~</c> 로 바꾸고 글자 그대로의 값만 가린다
    /// (모양 검사는 <c>python3.15.0.1</c> 같은 버전 폴더를 IP 로 볼 수 있다).
    /// </summary>
    private static void AppendRuntime(StringBuilder sb, ProblemReportRuntime runtime, ProblemReportScrubber scrubber, string? home)
    {
        sb.Append("## ").AppendLine(L(RuntimeHeading)).AppendLine();
        sb.Append("- ").Append(L(RuntimePathSource)).Append(": ").AppendLine(L(runtime.FromWikiRun ? RuntimeFromWiki : RuntimeFromProcess));
        if (runtime.LaunchHint is { } hint)
        {
            sb.Append("- ").Append(L(RuntimeLaunch)).Append(": ").AppendLine(hint);
        }

        if (runtime.AppFolder is { } folder)
        {
            sb.Append("- ").Append(L(RuntimeAppFolder)).Append(": ").AppendLine(Path(folder));
        }

        sb.Append("- ").Append(F(RuntimePathEntries, runtime.Entries.Count)).Append(':').AppendLine(runtime.Entries.Count == 0 ? " " + L(RuntimeNoPath) : string.Empty);
        foreach (var (entry, exists) in runtime.Entries)
        {
            sb.Append("  - ").Append(Path(entry)).AppendLine(exists ? string.Empty : " " + L(RuntimeMissingFolder));
        }

        sb.Append("- ").Append(L(RuntimeCommands)).AppendLine(":");
        foreach (var (command, resolved) in runtime.Commands)
        {
            sb.Append("  - ").Append(command).Append(": ").AppendLine(resolved is null ? L(RuntimeNotFound) : Path(resolved));
        }

        if (runtime.PythonEncoding.Count > 0)
        {
            sb.Append("- ").Append(L(RuntimePythonEncoding)).AppendLine(":");
            foreach (var variable in runtime.PythonEncoding)
            {
                sb.Append("  - ").Append(variable.Name).Append('=').Append(scrubber.ScrubSecrets(variable.Value))
                    .Append(" (").Append(L(variable.Inherited ? RuntimeVariableInherited : RuntimeVariableAdded)).AppendLine(")");
            }
        }

        sb.AppendLine();

        string Path(string value) => scrubber.ScrubSecrets(ProblemReportRuntime.Tilde(value, home));
    }

    /// <summary>도구 출력·진단 줄: 모양과 글자 그대로의 값을 가리고 홈을 <c>~</c> 로.</summary>
    private static string ScrubPath(ProblemReportScrubber scrubber, string text, string? home) => scrubber.Scrub(ProblemReportRuntime.Tilde(text, home));

    private static void AppendConversation(
        StringBuilder sb, IReadOnlyList<(DateTime AtUtc, ChatEntry Entry)> conversation, Dictionary<string, string> maskedActions, ProblemReportScrubber scrubber, TimeZoneInfo zone,
        string? home)
    {
        sb.Append("## ").AppendLine(L(ConversationHeading)).AppendLine();
        var any = false;
        foreach (var (at, entry) in conversation)
        {
            if (EntryLine(entry) is not { } line)
            {
                continue;
            }

            any = true;
            var text = line.Text;
            if (entry is ChatAssistantEntry && maskedActions.TryGetValue(text, out var masked))
            {
                text = masked;
            }

            text = entry is ChatCardEntry { Card: WikiDiagnosisCard } ? ScrubPath(scrubber, Cut(text), home) : scrubber.Scrub(Cut(text));
            sb.Append("- [").Append(Time(at, zone)).Append("] **").Append(L(line.Who)).Append("**: ");
            if (text.Contains('\n', StringComparison.Ordinal))
            {
                sb.AppendLine().AppendLine();
                AppendBlock(sb, text, "  ");
            }
            else
            {
                sb.AppendLine(text);
            }
        }

        if (!any)
        {
            sb.AppendLine(L(NoConversation));
        }

        sb.AppendLine();
    }

    private static (string Who, string Text)? EntryLine(ChatEntry entry) => entry switch
    {
        ChatUserEntry user => (User, user.Text + (user.HasImages ? " (+" + user.Images.Count.ToString(CultureInfo.InvariantCulture) + " img)" : string.Empty)
            + (user.HasFiles ? " (+ " + string.Join(", ", user.Files.Select(f => f.Name + " " + f.Attachment.Kind + " " + f.Attachment.SizeBytes.ToString(CultureInfo.InvariantCulture) + " B")) + ")" : string.Empty)), // 파일은 이름·종류·크기만
        ChatAssistantEntry assistant => (ProblemReportText.Assistant, assistant.PlainText),
        ChatModelEntry model => (Model, model.Label),
        ChatToolEntry tool => (Tool, tool.Name + (string.IsNullOrEmpty(tool.Arguments) ? string.Empty : " " + tool.Arguments) + " · " + tool.Verdict
            + (string.IsNullOrEmpty(tool.ResponseSize) ? string.Empty : " · " + tool.ResponseSize) + (string.IsNullOrEmpty(tool.Elapsed) ? string.Empty : " · " + tool.Elapsed)
            + (tool.Note is { Length: > 0 } note ? " · " + note : string.Empty)),
        ChatProposalEntry proposal => (Proposal, proposal.Label + " · " + proposal.Summary + (proposal.Change is { } change ? " · " + change : string.Empty)),
        ChatSetupEntry setup => (Setup, setup.Hint),
        ChatCardEntry { Card: WikiSqlRunCard card } => (Card, card.Title + (card.HasStatus ? " · " + card.Status : string.Empty)),
        ChatCardEntry { Card: WikiDiagnosisCard diagnosis } => (Card, diagnosis.Title + "\n" + string.Join("\n", diagnosis.ReportLines)),
        ChatCardEntry { Card: AssistantSettingCard setting } => (Card, setting.ReportLine),
        ChatCardEntry { Card: AssistantCommandCard command } => (Card, command.ReportLine),
        ChatCardEntry { Card: AssistantButtonCard button } => (Card, button.ReportLine),
        ChatCardEntry card => (Card, card.Card.GetType().Name),
        _ => null,
    };

    private static void AppendWikiTurns(
        StringBuilder sb, IReadOnlyList<WikiTurnRecord> turns, ProblemReportSections sections, ProblemReportScrubber scrubber, TimeZoneInfo zone, string? home)
    {
        sb.Append("## ").AppendLine(L(WikiTurnsHeading)).AppendLine();
        if (turns.Count == 0)
        {
            sb.AppendLine(L(NoWikiTurns)).AppendLine();
            return;
        }

        var prompts = sections.HasFlag(ProblemReportSections.WikiPrompts);
        var tools = sections.HasFlag(ProblemReportSections.WikiTools);
        foreach (var turn in turns)
        {
            sb.Append("### ").AppendLine(F(TurnHeading, turn.Number, Time(turn.StartedUtc, zone), scrubber.Scrub(OneLine(turn.Question)))).AppendLine();
            Item(TurnWiki, turn.WikiName + " · " + WikiModeText(turn.Mode, turn.SkillName, turn.IndexPath) + " · " + turn.Agent);
            Item(TurnResume, turn.ResumeId ?? L(TurnNewSession));
            Item(TurnSession, turn.SessionId ?? "-");
            Item(TurnDuration, turn.Duration is { } d ? F(Seconds, d.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)) : "-");
            Item(TurnOutcome, L(OutcomeText(turn.Outcome)));
            if (turn.ErrorCode is { } code)
            {
                Item(TurnErrorCode, code);
            }

            if (turn.ErrorMessage is { } message)
            {
                Item(TurnErrorMessage, OneLine(message));
            }

            Item(TurnAnswerKind, turn.AnswerKind ?? "-");
            foreach (var line in turn.Diagnosis)
            {
                sb.Append("- ").Append(L(TurnDiagnosis)).Append(": ").AppendLine(ScrubPath(scrubber, OneLine(line), home));
            }

            Item(TurnMasking, L(turn.Masking ? Yes : No));
            if (turn.ImageBytes.Count > 0)
            {
                Item(TurnImages, F(TurnImagesValue, turn.ImageBytes.Count, string.Join(", ", turn.ImageBytes.Select(b => b.ToString(CultureInfo.InvariantCulture)))));
            }

            if (turn.Files.Count > 0)
            {
                Item(TurnFiles, string.Join(", ", turn.Files.Select(f => f.Name + " (" + f.Kind + ", " + f.SizeBytes.ToString(CultureInfo.InvariantCulture) + " B)")));
            }

            if (turn.InputTokens is not null || turn.OutputTokens is not null)
            {
                Item(TurnTokens, (turn.InputTokens ?? 0).ToString(CultureInfo.InvariantCulture) + " / " + (turn.OutputTokens ?? 0).ToString(CultureInfo.InvariantCulture));
            }

            sb.AppendLine();
            if (prompts)
            {
                sb.Append("**").Append(L(TurnPrompt)).AppendLine("**").AppendLine();
                AppendBlock(sb, scrubber.Scrub(turn.Prompt), string.Empty);
                sb.Append("**").Append(L(TurnAnswer)).AppendLine("**").AppendLine();
                if (turn.RawAnswer is { } answer)
                {
                    AppendBlock(sb, scrubber.Scrub(answer), string.Empty);
                }
                else
                {
                    sb.AppendLine(L(TurnNoAnswer)).AppendLine();
                }
            }

            if (tools)
            {
                sb.Append("**").Append(L(TurnTools)).AppendLine("**").AppendLine();
                if (turn.Tools.Count == 0)
                {
                    sb.AppendLine(L(TurnNoTools));
                }

                foreach (var tool in turn.Tools)
                {
                    sb.Append("- ").Append(Time(tool.StartedUtc, zone)).Append(' ').Append(tool.Name);
                    if (tool.Arguments.Length > 0)
                    {
                        sb.Append(" `").Append(scrubber.Scrub(OneLine(tool.Arguments)).Replace('`', '\'')).Append('`');
                    }

                    sb.Append(" → ").Append(ToolResultText(tool.Result));
                    var details = new List<string>();
                    if (tool.Result is not null)
                    {
                        details.Add(tool.Size.ToString("N0", CultureInfo.InvariantCulture) + " chars");
                    }

                    if (tool.Duration is { } elapsed)
                    {
                        details.Add(F(Seconds, elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)));
                    }

                    if (tool.Note is { Length: > 0 } note)
                    {
                        details.Add(scrubber.Scrub(OneLine(note)));
                    }

                    sb.AppendLine(details.Count == 0 ? string.Empty : " (" + string.Join(", ", details) + ")");
                    if (tool.Output is { Length: > 0 } output)
                    {
                        sb.Append("  ").Append(L(TurnToolOutput)).AppendLine(":").AppendLine();
                        AppendBlock(sb, ScrubPath(scrubber, output, home), "  ");
                    }
                }

                sb.AppendLine();
            }

            sb.Append("**").Append(L(TurnActions)).AppendLine("**").AppendLine();
            var actions = ActionsOf(turn);
            if (actions.Count == 0)
            {
                sb.AppendLine(L(TurnNoActions));
            }

            foreach (var action in actions)
            {
                sb.Append("- ").AppendLine(scrubber.Scrub(OneLine(action)));
            }

            sb.AppendLine();
        }

        void Item(string key, string value) => sb.Append("- ").Append(L(key)).Append(": ").AppendLine(scrubber.Scrub(value));
    }

    private static string WikiTurnsJson(IReadOnlyList<WikiTurnRecord> turns, ProblemReportSections sections, ProblemReportScrubber scrubber, string? home)
    {
        var array = new JsonArray();
        foreach (var turn in turns)
        {
            var node = new JsonObject
            {
                ["number"] = turn.Number,
                ["startedAt"] = Iso(turn.StartedUtc),
                ["question"] = scrubber.Scrub(turn.Question),
                ["wiki"] = new JsonObject
                {
                    ["name"] = turn.WikiName,
                    ["mode"] = turn.Mode.ToString(),
                    ["skill"] = turn.SkillName,
                    ["indexPath"] = turn.IndexPath,
                    ["agent"] = turn.Agent,
                },
                ["prompt"] = scrubber.Scrub(turn.Prompt),
                ["resumeId"] = turn.ResumeId,
                ["sessionId"] = turn.SessionId,
                ["durationMs"] = turn.Duration is { } d ? (long)d.TotalMilliseconds : null,
                ["outcome"] = turn.Outcome.ToString(),
                ["errorCode"] = turn.ErrorCode,
                ["errorMessage"] = turn.ErrorMessage is null ? null : scrubber.Scrub(turn.ErrorMessage),
                ["answerKind"] = turn.AnswerKind,
                ["masking"] = turn.Masking,
                ["imageBytes"] = new JsonArray([.. turn.ImageBytes.Select(b => (JsonNode?)JsonValue.Create(b))]),
                ["files"] = new JsonArray([.. turn.Files.Select(f => (JsonNode?)new JsonObject { ["name"] = scrubber.Scrub(f.Name), ["kind"] = f.Kind, ["bytes"] = f.SizeBytes })]),
                ["inputTokens"] = turn.InputTokens,
                ["outputTokens"] = turn.OutputTokens,
                ["rawAnswer"] = turn.RawAnswer is null ? null : scrubber.Scrub(turn.RawAnswer),
                ["actions"] = new JsonArray([.. ActionsOf(turn).Select(a => (JsonNode?)JsonValue.Create(scrubber.Scrub(a)))]),
                ["diagnosis"] = new JsonArray([.. turn.Diagnosis.Select(d => (JsonNode?)JsonValue.Create(ScrubPath(scrubber, d, home)))]),
            };
            if (sections.HasFlag(ProblemReportSections.WikiTools))
            {
                node["tools"] = new JsonArray([.. turn.Tools.Select(t => (JsonNode?)ToolNode(turn, t, scrubber, home))]);
            }

            array.Add(node);
        }

        return array.ToJsonString(JsonOptions);
    }

    private static string ToolsJson(IReadOnlyList<WikiTurnRecord> turns, ProblemReportScrubber scrubber, string? home) =>
        new JsonArray([.. turns.SelectMany(turn => turn.Tools.Select(t => (JsonNode?)ToolNode(turn, t, scrubber, home)))]).ToJsonString(JsonOptions);

    private static JsonObject ToolNode(WikiTurnRecord turn, WikiToolRecord tool, ProblemReportScrubber scrubber, string? home) => new()
    {
        ["turn"] = turn.Number,
        ["callId"] = tool.CallId,
        ["name"] = tool.Name,
        ["arguments"] = scrubber.Scrub(tool.Arguments),
        ["result"] = ToolResultText(tool.Result),
        ["judgement"] = tool.Result?.ToString(),
        ["size"] = tool.Result is null ? null : tool.Size,
        ["note"] = tool.Note is null ? null : scrubber.Scrub(tool.Note),
        ["output"] = tool.Output is null ? null : ScrubPath(scrubber, tool.Output, home),
        ["startedAt"] = Iso(tool.StartedUtc),
        ["durationMs"] = tool.Duration is { } d ? (long)d.TotalMilliseconds : null,
    };

    /// <summary>결과 한 낱말: ok(허용·가림) · failed(실패·거부) · 결과가 오지 않았으면 pending.</summary>
    private static string ToolResultText(AiToolJudgement? judgement) => judgement switch
    {
        AiToolJudgement.Allowed or AiToolJudgement.Masked => "ok",
        null => "pending",
        _ => "failed",
    };

    private static string OutcomeText(WikiTurnOutcome outcome) => outcome switch
    {
        WikiTurnOutcome.Completed => OutcomeCompleted,
        WikiTurnOutcome.Error => OutcomeError,
        WikiTurnOutcome.Stopped => OutcomeStopped,
        _ => OutcomeRunning,
    };

    private static string WikiModeText(WikiMode mode, string? skill, string? indexPath) =>
        mode == WikiMode.Skill ? "① /" + (skill ?? string.Empty).Trim().TrimStart('/') : "② " + (indexPath ?? "index.md");

    /// <summary>「Oranda 가 한 일」: 가리는 대화면 바인드 값(<c>이름=값</c>)을 가린다.</summary>
    private static List<string> ActionsOf(WikiTurnRecord turn) => turn.Masking ? [.. turn.Actions.Select(MaskBindValues)] : [.. turn.Actions];

    /// <summary>가리는 차례의 「Oranda 가 한 일」 원래 글 → 바인드 값을 가린 글(대화 줄에도 같은 글이 있으면 바꿔 쓴다).</summary>
    private static Dictionary<string, string> MaskedActions(IReadOnlyList<WikiTurnRecord> turns)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var action in turns.Where(t => t.Masking).SelectMany(t => t.Actions))
        {
            map[action] = MaskBindValues(action);
        }

        return map;
    }

    private static string MaskBindValues(string text) => BindValue().Replace(text, m => m.Groups["name"].Value + "=" + L(Masked));

    [GeneratedRegex(@"(?<name>:?[A-Za-z_][\w$#]*)=(?<value>[^,\n]+)", RegexOptions.CultureInvariant)]
    private static partial Regex BindValue();

    private static void AppendBlock(StringBuilder sb, string text, string indent)
    {
        var longest = 0;
        foreach (Match m in Backticks().Matches(text))
        {
            longest = Math.Max(longest, m.Length);
        }

        var fence = new string('`', Math.Max(3, longest + 1));
        sb.Append(indent).Append(fence).AppendLine("text");
        foreach (var line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            sb.Append(indent).AppendLine(line);
        }

        sb.Append(indent).AppendLine(fence).AppendLine();
    }

    [GeneratedRegex("`+")]
    private static partial Regex Backticks();

    private static string Cut(string text) => text.Length <= MaxEntryLength ? text : text[..MaxEntryLength] + "\n" + F(TurnTruncated, MaxEntryLength);

    private static string OneLine(string text) => string.Join(' ', (text ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static string Time(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone).ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Iso(DateTime utc) => DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
