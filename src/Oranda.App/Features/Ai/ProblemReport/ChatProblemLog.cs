using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Runtime.CompilerServices;
using System.Text;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Assistant.Settings;
using Oranda.App.Features.Ai.Chat;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>
/// 문제 보고서 재료를 대화 하나 동안 메모리에만 모은다(파일로 남기지 않는다). 대화 창이 하나 갖고, 새 대화가 열리면 <see cref="Clear"/> 로 비운다.
/// <list type="bullet">
/// <item>대화 줄마다 처음 보인 때(스트리밍으로 마지막 줄이 바뀌어도 처음 때를 둔다).</item>
/// <item>위키 차례마다 보낸 프롬프트·이어 간 세션 id·받은 세션 id·걸린 시간·결과·오류 코드·원답·도구 부름(<see cref="Watch"/>)과
/// 답을 반영한 뒤 대화 창에 남은 줄(<see cref="FinishWiki"/>: 새 탭·바인드·실행 안내).</item>
/// </list>
/// 최근 <see cref="MaxTurns"/> 차례만 두고, 글은 <see cref="MaxTextLength"/> 자, 도구는 차례당 <see cref="MaxToolsPerTurn"/> 개까지 둔다.
/// </summary>
public sealed class ChatProblemLog
{
    /// <summary>남겨 두는 위키 차례 수(넘으면 오래된 것부터 버린다).</summary>
    public const int MaxTurns = 50;

    /// <summary>프롬프트·원답 같은 글 하나의 최대 길이(넘으면 자르고 잘랐다고 적는다).</summary>
    public const int MaxTextLength = 64_000;

    /// <summary>차례 하나에 남기는 도구 부름 수.</summary>
    public const int MaxToolsPerTurn = 200;

    private readonly ObservableCollection<ChatEntry> _entries;
    private readonly Func<DateTime> _utcNow;
    private readonly List<DateTime> _stamps = [];
    private readonly List<WikiTurnRecord> _turns = [];
    private int _number;
    private int _epoch;

    public ChatProblemLog(ObservableCollection<ChatEntry> entries, Func<DateTime> utcNow)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(utcNow);
        _entries = entries;
        _utcNow = utcNow;
        Restamp();
        entries.CollectionChanged += OnEntriesChanged;
    }

    /// <summary>남아 있는 위키 차례(오래된 것부터).</summary>
    public IReadOnlyList<WikiTurnRecord> WikiTurns => _turns;

    /// <summary>
    /// 마지막 위키 실행이 자식 프로세스(claude)에 넘긴 PATH(<see cref="IWikiRunEnvironment.LastChildPath"/>). 문제 보고서의 「실행 환경」 에 쓴다.
    /// 아직 위키를 실행하지 않았으면 null(보고서는 Oranda 프로세스의 PATH 를 쓴다). 새 대화에도 남는다(이 PC 의 값이다).
    /// </summary>
    public string? LastChildPath { get; set; }

    /// <summary>
    /// 마지막 위키 차례에 진단 줄(<see cref="Oranda.App.Features.Ai.Chat.WikiDiagnosisCard.ReportLines"/>)을 남긴다. 새 대화로 바뀌었거나 진행한 차례가 없으면 아무것도 하지 않는다.
    /// </summary>
    public void AddDiagnosis(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (_turns.Count == 0 || _turns[^1] is not { } record || record.Epoch != _epoch)
        {
            return;
        }

        record.Diagnosis.Clear();
        record.Diagnosis.AddRange(lines.Select(Cap));
    }

    /// <summary>대화 줄과 그 줄이 처음 보인 때(UTC), 대화 창 순서대로.</summary>
    public IReadOnlyList<(DateTime AtUtc, ChatEntry Entry)> Conversation() =>
        [.. _entries.Select((e, i) => (i < _stamps.Count ? _stamps[i] : _utcNow(), e))];

    /// <summary>새 대화: 위키 차례를 버린다(진행 중인 차례가 끝나도 새 대화에 섞이지 않는다).</summary>
    public void Clear()
    {
        _epoch++;
        _turns.Clear();
        _number = 0;
        Restamp();
    }

    /// <summary>
    /// 위키 실행기의 사건을 그대로 넘기면서 이 차례를 기록한다(프롬프트·세션 id·도구 부름과 걸린 시간·원답·오류). 답이나 오류 없이 끝나면(멈춤·취소) 멈춤으로 적는다.
    /// 원답은 받은 그대로다(가리는 대화면 되살리기 전의 글).
    /// </summary>
    /// <param name="events">위키 실행기의 사건.</param>
    /// <param name="question">사용자가 물은 글.</param>
    /// <param name="wiki">보낸 위키.</param>
    /// <param name="request">보낸 요청(프롬프트·이어 갈 세션 id).</param>
    /// <param name="masking">가리는 대화였다.</param>
    /// <param name="ct">취소.</param>
    public async IAsyncEnumerable<AiEvent> Watch(
        IAsyncEnumerable<AiEvent> events, string question, AiWikiEntry wiki, WikiRunRequest request, bool masking, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(wiki);
        ArgumentNullException.ThrowIfNull(request);
        var record = Begin(question, wiki, request, masking);
        var streamed = new StringBuilder();
        try
        {
            await foreach (var e in events.WithCancellation(ct).ConfigureAwait(true))
            {
                Observe(record, e, streamed);
                yield return e;
            }
        }
        finally
        {
            if (record.Outcome == WikiTurnOutcome.Running)
            {
                record.Outcome = WikiTurnOutcome.Stopped;
                if (streamed.Length > 0)
                {
                    record.RawAnswer = Cap(streamed.ToString());
                }
            }

            record.Duration = _utcNow() - record.StartedUtc;
            record.ActionsFrom = _entries.Count;
        }
    }

    /// <summary>
    /// 답을 반영한 뒤 부른다: 이 차례의 답 종류를 적고, 차례가 끝난 뒤 대화 창에 남은 줄(새 탭·바인드·실행 안내·실행 카드)을 「Oranda 가 한 일」 로 남긴다.
    /// 새 대화로 바뀌었거나 진행한 차례가 없으면 아무것도 하지 않는다.
    /// </summary>
    public void FinishWiki(string answerKind)
    {
        if (_turns.Count == 0 || _turns[^1] is not { ActionsFrom: >= 0 } record || record.Epoch != _epoch)
        {
            return;
        }

        record.AnswerKind = answerKind;
        record.Actions.Clear();
        for (var i = Math.Min(record.ActionsFrom, _entries.Count); i < _entries.Count; i++)
        {
            var text = _entries[i] switch
            {
                ChatAssistantEntry assistant => assistant.PlainText,
                ChatCardEntry { Card: WikiSqlRunCard card } => "[" + ProblemReportText.L(ProblemReportText.Card) + "] " + card.Title,
                ChatCardEntry { Card: WikiDiagnosisCard diagnosis } => "[" + ProblemReportText.L(ProblemReportText.Card) + "] " + diagnosis.Title + " · " + string.Join(" / ", diagnosis.ReportLines),
                ChatCardEntry { Card: AssistantSettingCard setting } => "[" + ProblemReportText.L(ProblemReportText.Card) + "] " + setting.ReportLine,
                ChatCardEntry { Card: AssistantCommandCard command } => "[" + ProblemReportText.L(ProblemReportText.Card) + "] " + command.ReportLine,
                ChatCardEntry { Card: AssistantButtonCard button } => "[" + ProblemReportText.L(ProblemReportText.Card) + "] " + button.ReportLine,
                ChatCardEntry card => "[" + ProblemReportText.L(ProblemReportText.Card) + "] " + card.Card.GetType().Name,
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(text))
            {
                record.Actions.Add(Cap(text));
            }
        }
    }

    private WikiTurnRecord Begin(string question, AiWikiEntry wiki, WikiRunRequest request, bool masking)
    {
        var record = new WikiTurnRecord
        {
            Number = ++_number,
            Epoch = _epoch,
            StartedUtc = _utcNow(),
            Question = Cap(question ?? string.Empty),
            WikiName = wiki.Name,
            Mode = wiki.Mode,
            SkillName = wiki.SkillName,
            IndexPath = wiki.IndexPath,
            Agent = wiki.Agent.ToString(),
            Prompt = Cap(request.Prompt ?? string.Empty),
            ResumeId = request.ResumeId,
            Masking = masking,
            ImageBytes = [.. (request.Images ?? []).Select(i => (long)(i.Data?.Length ?? 0))], // 장수·크기만 남긴다(이미지는 남기지 않는다)
            Files = [.. (request.Files ?? []).Select(f => new WikiFileRecord(f.Name, f.SizeBytes, f.Kind.ToString()))], // 이름·크기·종류만(내용은 남기지 않는다)
        };
        _turns.Add(record);
        while (_turns.Count > MaxTurns)
        {
            _turns.RemoveAt(0);
        }

        return record;
    }

    private void Observe(WikiTurnRecord record, AiEvent e, StringBuilder streamed)
    {
        switch (e)
        {
            case AiStarted started:
                record.SessionId = started.ResumeId ?? record.SessionId;
                break;
            case AiTextDelta delta when streamed.Length < MaxTextLength + 1:
                streamed.Append(delta.Text);
                break;
            case AiToolCall call when record.Tools.Count < MaxToolsPerTurn:
                record.Tools.Add(new WikiToolRecord
                {
                    CallId = call.CallId,
                    Name = call.ToolName,
                    Arguments = Cap(call.ArgumentsSummary ?? string.Empty),
                    StartedUtc = _utcNow(),
                });
                break;
            case AiToolResult result:
                if (record.Tools.LastOrDefault(t => t.CallId == result.CallId && t.Result is null) is { } tool)
                {
                    tool.Result = result.Judgement;
                    tool.Size = result.Size;
                    tool.Note = result.Note is null ? null : Cap(result.Note);
                    tool.Output = result.Output is null ? null : Cap(result.Output);
                    tool.Duration = _utcNow() - tool.StartedUtc;
                }

                break;
            case AiUsage usage:
                record.InputTokens = (record.InputTokens ?? 0) + usage.InputTokens;
                record.OutputTokens = (record.OutputTokens ?? 0) + usage.OutputTokens;
                break;
            case AiFinal final:
                record.SessionId = final.ResumeId ?? record.SessionId;
                record.RawAnswer = Cap(string.IsNullOrEmpty(final.Text) ? streamed.ToString() : final.Text);
                record.Outcome = WikiTurnOutcome.Completed;
                break;
            case AiError error:
                record.ErrorCode = error.Code;
                record.ErrorMessage = Cap(error.Message ?? string.Empty);
                record.RawAnswer = streamed.Length > 0 ? Cap(streamed.ToString()) : null;
                record.Outcome = WikiTurnOutcome.Error;
                break;
        }
    }

    /// <summary>글을 <see cref="MaxTextLength"/> 자로 자른다(잘랐으면 끝에 적는다).</summary>
    internal static string Cap(string text) =>
        text.Length <= MaxTextLength ? text : text[..MaxTextLength] + "\n" + ProblemReportText.F(ProblemReportText.TurnTruncated, MaxTextLength);

    private void Restamp()
    {
        _stamps.Clear();
        var now = _utcNow();
        for (var i = 0; i < _entries.Count; i++)
        {
            _stamps.Add(now);
        }
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var now = _utcNow();
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add when e.NewItems is { } added && e.NewStartingIndex >= 0 && e.NewStartingIndex <= _stamps.Count:
                _stamps.InsertRange(e.NewStartingIndex, Enumerable.Repeat(now, added.Count));
                break;
            case NotifyCollectionChangedAction.Remove when e.OldItems is { } removed && e.OldStartingIndex >= 0 && e.OldStartingIndex + removed.Count <= _stamps.Count:
                _stamps.RemoveRange(e.OldStartingIndex, removed.Count);
                break;
            case NotifyCollectionChangedAction.Replace:
                break; // 스트리밍이 마지막 줄을 바꾼다: 처음 보인 때를 둔다
            default:
                Restamp();
                break;
        }

        // 어긋났으면(알 수 없는 바뀜) 모자란 칸만 지금 때로 채운다.
        while (_stamps.Count < _entries.Count)
        {
            _stamps.Add(now);
        }

        if (_stamps.Count > _entries.Count)
        {
            _stamps.RemoveRange(_entries.Count, _stamps.Count - _entries.Count);
        }
    }
}

/// <summary>위키 차례의 결과.</summary>
public enum WikiTurnOutcome
{
    /// <summary>아직 진행 중이다.</summary>
    Running,

    /// <summary>답(<see cref="AiFinal"/>)을 받았다.</summary>
    Completed,

    /// <summary>오류(<see cref="AiError"/>)로 끝났다(시간 초과 포함).</summary>
    Error,

    /// <summary>답이나 오류 없이 끝났다(멈춤·취소).</summary>
    Stopped,
}

/// <summary>위키 차례 하나의 기록(<see cref="ChatProblemLog"/>).</summary>
/// <summary>위키 차례에 보낸 파일 하나(문제 보고서용: 이름·원래 크기·종류만).</summary>
public sealed record WikiFileRecord(string Name, long SizeBytes, string Kind);

public sealed class WikiTurnRecord
{
    public int Number { get; init; }

    internal int Epoch { get; init; }

    public DateTime StartedUtc { get; init; }

    public string Question { get; init; } = string.Empty;

    public string WikiName { get; init; } = string.Empty;

    public WikiMode Mode { get; init; }

    public string? SkillName { get; init; }

    public string? IndexPath { get; init; }

    public string Agent { get; init; } = string.Empty;

    /// <summary>보낸 프롬프트(보낸 그대로).</summary>
    public string Prompt { get; init; } = string.Empty;

    /// <summary>이어 간 세션 id. 새 세션이면 null.</summary>
    public string? ResumeId { get; init; }

    /// <summary>실행기가 알려 준 세션 id.</summary>
    public string? SessionId { get; set; }

    public bool Masking { get; init; }

    /// <summary>이 차례에 함께 보낸 이미지마다 보낸 크기(바이트). 이미지가 없으면 비어 있다. 이미지 자체는 남기지 않는다.</summary>
    public IReadOnlyList<long> ImageBytes { get; init; } = [];

    /// <summary>이 차례에 함께 보낸 파일(이름·크기·종류). 내용은 남기지 않는다.</summary>
    public IReadOnlyList<WikiFileRecord> Files { get; init; } = [];

    public TimeSpan? Duration { get; set; }

    public WikiTurnOutcome Outcome { get; set; }

    public string? ErrorCode { get; set; }

    public string? ErrorMessage { get; set; }

    /// <summary>받은 답 전체 글(받은 그대로). 없으면 null.</summary>
    public string? RawAnswer { get; set; }

    /// <summary>답을 읽은 종류(<c>WikiAnswerKind</c> 이름). 반영하지 않았으면 null.</summary>
    public string? AnswerKind { get; set; }

    public long? InputTokens { get; set; }

    public long? OutputTokens { get; set; }

    public List<WikiToolRecord> Tools { get; } = [];

    /// <summary>답을 반영한 뒤 대화 창에 남은 줄(새 탭·바인드·실행 안내).</summary>
    public List<string> Actions { get; } = [];

    /// <summary>진단 카드가 찾은 문제(문제마다 한 줄, 받은 그대로). 없으면 빈 목록.</summary>
    public List<string> Diagnosis { get; } = [];

    /// <summary>사건 흐름이 끝났을 때의 대화 줄 수(그 뒤 줄이 「Oranda 가 한 일」). 아직 끝나지 않았으면 -1.</summary>
    internal int ActionsFrom { get; set; } = -1;
}

/// <summary>위키 도구 부름 하나.</summary>
public sealed class WikiToolRecord
{
    public string CallId { get; init; } = string.Empty;

    public string Name { get; init; } = string.Empty;

    /// <summary>인자 요약(실행기가 준 그대로).</summary>
    public string Arguments { get; init; } = string.Empty;

    public DateTime StartedUtc { get; init; }

    public TimeSpan? Duration { get; set; }

    /// <summary>결과 판단. 결과가 오지 않았으면 null.</summary>
    public AiToolJudgement? Result { get; set; }

    public int Size { get; set; }

    public string? Note { get; set; }

    /// <summary>결과 글의 끝부분 발췌(<see cref="AiToolResult.Output"/>, 실패했거나 오류처럼 보이는 결과만). 받은 그대로. 없으면 null.</summary>
    public string? Output { get; set; }
}
