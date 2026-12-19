using System;
using System.Globalization;
using System.IO;
using Oranda.App.Shell;
using Oranda.Core.Ai.Contracts;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>한 차례의 진행: 사용자 줄, 도구 카드, AI 글, 드라이버 사건 옮기기, 끝과 진행 표시.</summary>
public sealed partial class AiChatViewModel
{
    /// <summary>한 번의 실행을 시작한다. <paramref name="userText"/> 를 사용자 줄로 보이고, <paramref name="images"/> 가 있으면 그 줄에 축소 이미지를 함께 보인다.</summary>
    public void BeginTurn(string userText, IReadOnlyList<ChatImage>? images = null, IReadOnlyList<ChatFile>? files = null)
    {
        Entries.Add(new ChatUserEntry(userText) { Images = images ?? [], Files = files ?? [] });
        _openGroup = null;
        _turnStart = _lastEventUtc = UtcNow();
        _turnToolCount = 0;
        _writingAnswer = false;
        _turnStopped = false;
        _turnFailed = false;
        ClearResult();
        IsRunning = true;
        RefreshProgress();
    }

    public void AddToolCall(string name, string responseSize, string verdict, bool done = true, string? callId = null, string arguments = "")
        => AddToolCard(new ChatToolEntry(name, responseSize, verdict, done, callId) { Arguments = arguments });

    /// <summary>카드를 넣는다. 바로 앞이 지금 묶음의 머리 줄·카드가 아니면(차례 시작, 사이에 AI 글) 새 묶음 머리 줄부터 넣는다.</summary>
    private void AddToolCard(ChatToolEntry card)
    {
        var continues = _openGroup is { } open && Entries.Count > 0
            && (Entries[^1] is ChatToolEntry last && last.Group == open || Entries[^1] is ChatToolGroupEntry head && head.Group == open);
        if (!continues)
        {
            _openGroup = new ChatToolGroup { IsExpanded = IsRunning };
            Entries.Add(new ChatToolGroupEntry(_openGroup));
        }

        Entries.Add(card with { Group = _openGroup });
        _turnToolCount++;
        UpdateGroup(_openGroup!);
        RefreshProgress();
    }

    private void UpdateGroup(ChatToolGroup group) => group.Update(Entries.OfType<ChatToolEntry>().Where(c => c.Group == group).ToList());

    public void AddAssistantText(string text) => Entries.Add(new ChatAssistantEntry(text));

    /// <summary>
    /// 지금 차례의 AI 글을 화면에서 되돌릴 사전(가리는 일반 대화가 차례 동안 둔다). 드라이버 사건으로 생긴 AI 글·선택지·도구 인자에만 쓰고, 앱 안내 글에는 쓰지 않는다.
    /// 글 줄마다 붙여 두므로 대화가 바뀐 뒤에도 앞 줄은 자기 사전으로 되돌린다.
    /// </summary>
    public Oranda.Core.Ai.Gate.LiteralVault? DisplayVault { get; set; }

    /// <summary>지금 차례의 AI 글 SQL 코드 블록에 붙일 단추(일반 대화가 차례 동안 둔다). null 이면 단추가 없다.</summary>
    public IChatSqlActions? SqlActions { get; set; }

    /// <summary>드라이버가 보낸 AI 글 한 줄(이 차례의 사전·단추를 붙인다).</summary>
    private ChatAssistantEntry ModelText(string text) => WithSurfaces(new(text) { Vault = DisplayVault, SqlActions = SqlActions });

    /// <summary>
    /// 제안 카드를 남긴다. <paramref name="reopen"/> 은 같은 제안의 비교 창을 다시 여는 호출 쪽 동작, <paramref name="change"/> 는 벤치마크 변화율(없으면 null),
    /// <paramref name="note"/> 는 카드에 붙일 기준 한 줄(없으면 null).
    /// </summary>
    public void AddProposal(string label, string summary, bool applied, Func<Task<bool?>> reopen, string? change = null, Func<Task>? view = null, string? note = null)
        => Entries.Add(new ChatProposalEntry(label, summary, applied) { Reopen = reopen, Change = change, View = view, Note = note });

    /// <summary>앞 대화를 잇는 id(<see cref="AiStarted"/>·<see cref="AiFinal"/> 이 알려 준다). 이어 말하기를 보낼 때 호출 쪽이 읽어 요청에 싣는다.</summary>
    public string? ResumeId { get; private set; }

    /// <summary>앞 대화를 잇는 id 를 잊는다(다음 보내기가 새 대화가 된다). 줄은 그대로 둔다: 보낼 곳이 바뀐 일반 대화가 새 모델로 앞 대화를 보내지 않게 한다.</summary>
    public void ForgetResume()
    {
        ConversationGeneration++;
        ResumeId = null;
        NewConversationCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// 드라이버 사건 하나를 화면에 옮긴다(UI 스레드). 도구 부름은 진행 중 카드로 두었다가 같은 호출 id 의 결과가 오면 크기·게이트 판단으로 바꾼다.
    /// 글 조각은 마지막 AI 글 줄에 이어 붙이고, 끝·오류가 오면 실행을 끝낸다.
    /// </summary>
    public void Apply(AiEvent e)
    {
        ArgumentNullException.ThrowIfNull(e);
        _lastEventUtc = UtcNow();
        switch (e)
        {
            case AiStarted started:
                ResumeId = started.ResumeId ?? ResumeId;
                break;
            case AiTextDelta delta:
                _writingAnswer = true;
                if (Entries.Count > 0 && Entries[^1] is ChatAssistantEntry { Ui: { IsCompleted: false } ui })
                {
                    ui.Append(delta.Text);
                }
                else if (Entries.Count > 0 && Entries[^1] is ChatAssistantEntry { Ui: null } last)
                {
                    // 받은 글 전체를 이어 붙인 뒤 되돌린다(:v 와 1 이 다른 조각으로 와도 맞게). 앞 줄의 사전·단추는 그대로 둔다.
                    Entries[^1] = WithSurfaces(last with { Text = last.Text + delta.Text, Vault = last.Vault ?? DisplayVault, SqlActions = last.SqlActions ?? SqlActions });
                }
                else
                {
                    Entries.Add(ModelText(delta.Text));
                }

                break;
            case AiToolCall call:
                _writingAnswer = false;
                AddToolCard(new ChatToolEntry(call.ToolName, string.Empty, "실행 중", Done: false, call.CallId) { Arguments = call.ArgumentsSummary, Vault = DisplayVault, StartedUtc = DateTime.UtcNow });
                break;
            case AiToolResult result:
                _writingAnswer = false;
                CompleteToolCall(result);
                break;
            case AiModelChosen chosen when !string.IsNullOrWhiteSpace(chosen.Label):
                Entries.Add(new ChatModelEntry(chosen.Label.Trim())); // 이 턴에 답한 모델(설계 §1.2 「표시」): 머리의 모델 이름은 주 모델이라 턴마다 따로 적는다
                break;
            case AiNeedsChoice choice:
                Entries.Add(ModelText($"{choice.Question}\n" + string.Join('\n', choice.Options.Select((o, i) => string.Create(CultureInfo.InvariantCulture, $"{i + 1}) {o}")))));
                EndTurn();
                break;
            case AiFinal final:
                ResumeId = final.ResumeId ?? ResumeId;
                if (!string.IsNullOrEmpty(final.Text) && !(Entries.Count > 0 && Entries[^1] is ChatAssistantEntry))
                {
                    Entries.Add(ModelText(final.Text));
                }

                EndTurn();
                break;
            case AiError error:
                _turnFailed = true;
                AddAssistantText("오류: " + AiErrorText.Describe(error));
                OfferSetup(error.Code);
                EndTurn();
                break;
        }

        RefreshProgress();
    }

    /// <summary>드라이버가 내는 사건 흐름을 끝까지 화면에 옮긴다. 흐름이 끝나거나 취소·예외로 멈추면 실행 중 표시를 내린다.</summary>
    public async Task RunAsync(IAsyncEnumerable<AiEvent> events, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(events);
        try
        {
            await foreach (var e in events.WithCancellation(ct).ConfigureAwait(true))
            {
                Apply(e);
            }
        }
        catch (OperationCanceledException)
        {
            // 멈춤: 아래 finally 가 실행 중 표시를 내린다.
            _turnStopped = true;
        }
        finally
        {
            EndTurn();
        }
    }

    private void CompleteToolCall(AiToolResult result)
    {
        for (var i = Entries.Count - 1; i >= 0; i--)
        {
            if (Entries[i] is ChatToolEntry { Done: false } card && card.CallId == result.CallId)
            {
                var seconds = SecondsSince(card.StartedUtc);
                Entries[i] = card with
                {
                    ResponseSize = SizeText(result.Size), Verdict = VerdictText(result), Done = true, Note = result.Note,
                    Elapsed = ElapsedText(seconds), Seconds = seconds, Output = result.Output,
                };
                if (card.Group is { } group)
                {
                    UpdateGroup(group);
                }

                return;
            }
        }

        AddToolCard(new ChatToolEntry(result.ToolName, SizeText(result.Size), VerdictText(result), true, result.CallId) { Note = result.Note, Output = result.Output, Vault = DisplayVault });
    }

    private static string SizeText(int size) => string.Create(CultureInfo.CurrentCulture, $"{size:N0} 자");

    private static double SecondsSince(DateTime startedUtc) => startedUtc == default ? 0 : Math.Max(0, (DateTime.UtcNow - startedUtc).TotalSeconds);

    private static string ElapsedText(double seconds) =>
        seconds < 0.1 ? string.Empty : string.Create(CultureInfo.CurrentCulture, $"{seconds:0.0} 초");

    private static string VerdictText(AiToolResult result) => result.Judgement switch
    {
        AiToolJudgement.Allowed => ToolCardText.ActionVerdict(ToolCardText.ActionOf(result.ToolName, result.Note)) ?? "허용",
        AiToolJudgement.Masked => "가림",
        AiToolJudgement.Denied => "거부",
        AiToolJudgement.Failed => "실패",
        _ => result.Judgement.ToString(),
    };

    /// <summary>실행이 끝났거나 멈췄다.</summary>
    public void EndTurn()
    {
        var wasRunning = IsRunning;
        CompleteSurfaces();
        IsRunning = false;
        MarkUnfinishedToolsInterrupted();
        foreach (var group in Entries.OfType<ChatToolGroupEntry>())
        {
            group.Group.IsExpanded = false; // 끝난 차례의 도구 카드는 한 줄 요약으로 접는다
        }

        if (wasRunning)
        {
            ShowResult();
        }

        RefreshProgress();
    }

    // 결과가 오지 않은 카드는 차례가 끝나면 더 돌지 않는다.
    private void MarkUnfinishedToolsInterrupted()
    {
        for (var i = 0; i < Entries.Count; i++)
        {
            if (Entries[i] is ChatToolEntry { IsSpinning: true } card)
            {
                Entries[i] = card with { Interrupted = true, Verdict = "중단" };
                if (card.Group is { } group)
                {
                    UpdateGroup(group);
                }
            }
        }
    }

    private void ShowResult()
    {
        var tail = string.Create(CultureInfo.CurrentCulture, $"{DurationText(UtcNow() - _turnStart)} · 도구 {_turnToolCount}개");
        (ResultMark, ResultText) = _turnStopped ? ("■", "멈춤 · " + tail)
            : _turnFailed ? ("!", "오류로 끝남 · " + tail)
            : ("✓", "완료 · " + tail);
        ResultIsCompleted = !_turnStopped && !_turnFailed;
        ResultIsFailed = !_turnStopped && _turnFailed;
    }

    private void ClearResult()
    {
        ResultText = string.Empty;
        ResultMark = string.Empty;
        ResultIsCompleted = false;
        ResultIsFailed = false;
    }

    /// <summary>진행 줄을 지금 상태로 다시 계산한다. 사건이 없어도 초가 흐르도록 화면이 1초마다 부른다.</summary>
    public void RefreshProgress()
    {
        if (!IsRunning)
        {
            ProgressText = string.Empty;
            ProgressElapsed = string.Empty;
            IsProgressSlow = false;
            return;
        }

        var now = UtcNow();
        var tool = Entries.OfType<ChatToolEntry>().LastOrDefault(c => c.IsSpinning);
        var slowAfter = tool is null ? SlowAfter : SlowToolAfter;
        ProgressElapsed = DurationText(now - _turnStart);
        IsProgressSlow = now - _lastEventUtc >= slowAfter;
        ProgressText = IsProgressSlow ? string.Create(CultureInfo.CurrentCulture, $"AI 작업 중 · {slowAfter.TotalMinutes:0}분 넘게 새 소식 없음")
            : tool is not null ? "AI 작업 중 · " + ToolCardText.Describe(tool.Name, tool.DisplayArguments).Title
            : _writingAnswer ? "답변 작성 중"
            : "AI 응답을 기다리는 중";
    }

    /// <summary>「14초」, 「1분 12초」, 「2분」.</summary>
    private static string DurationText(TimeSpan elapsed)
    {
        var total = (int)Math.Max(0, elapsed.TotalSeconds);
        var (minutes, seconds) = (total / 60, total % 60);
        return minutes == 0 ? string.Create(CultureInfo.CurrentCulture, $"{seconds}초")
            : seconds == 0 ? string.Create(CultureInfo.CurrentCulture, $"{minutes}분")
            : string.Create(CultureInfo.CurrentCulture, $"{minutes}분 {seconds}초");
    }
}
