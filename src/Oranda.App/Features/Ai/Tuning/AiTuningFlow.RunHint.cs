using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Wiki;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Profiles;

namespace Oranda.App.Features.Ai.Tuning;

/// <summary>
/// 「쿼리 실행해서 엑셀로 만들어 줘」 같은 글이 위키 없이 앱 안 AI 로 갈 때의 안내(사용자 문제 제보 2026-12-21).
/// 앱 안 AI 도 새 탭에 SQL 을 쓰고 실행·저장 카드(사람이 누른다)로 결과를 파일로 만든다. 다만 업무 테이블·용어는 위키가 더 잘 알므로,
/// 위키가 등록돼 있는데 이 글이 위키로 가지 않으면 그 까닭과 켜는 곳을 대화당 한 번 알린다. 글은 그대로 AI 에게 보낸다.
/// </summary>
public sealed partial class AiTuningFlow
{
    /// <summary>위키가 등록돼 있지만 이 접속에서 고르지 않았다. {0} = 등록한 위키 이름.</summary>
    public const string RunHintNoWikiText = "이 요청은 앱 안 AI 가 받아 새 탭에 SQL 을 쓰고, 실행·저장은 대화의 카드를 눌러야 됩니다. 업무 테이블·용어로 쓰는 SQL 은 위키가 더 잘 압니다: 이 접속에는 위키가 켜져 있지 않으니, 입력 줄의 위키 칩(「위키 ▾」)에서 「{0}」 을(를) 고르면 위키가 답합니다.";

    /// <summary>이 접속에 위키가 켜져 있지만 명령·튜닝 대화에 이어 말하는 중이다. {0} = 켠 위키 이름.</summary>
    public const string RunHintCommandText = "이 대화는 AI 명령(SQL 설명·튜닝 등)에 이어 말하는 대화라 위키로 가지 않습니다. 업무 테이블·용어로 쓰는 SQL 은 위키 「{0}」 이(가) 더 잘 압니다: 「새 대화」 를 연 뒤 보내면 위키로 갑니다.";

    /// <summary>이 대화(대화 창의 ConversationGeneration)에서 안내를 이미 보였다.</summary>
    private int? _runHintShown;

    /// <summary>SQL 을 실행하거나 결과를 파일로 만들어 달라는 글인가(낱말 규칙).</summary>
    internal static bool AsksToRunOrSave(string? text) => !string.IsNullOrWhiteSpace(text) && RunOrSaveWords().IsMatch(text);

    [GeneratedRegex(@"실행(?!\s*계획)|돌려|엑셀|excel|xlsx|csv|파일로|파일을?\s*만들|파일\s*만들|저장|내보내|\brun\b|\bexecute\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RunOrSaveWords();

    /// <summary>
    /// 일반 대화로 보내기 직전: 실행·저장 요청이고, 위키가 등록돼 있으며 보낼 곳이 Claude Code 인데 이 접속(<paramref name="connectionId"/>)에 고른 위키가 없으면 한 번 알린다.
    /// </summary>
    private void OfferWikiForRun(string? text, Guid? connectionId)
    {
        if (!AsksToRunOrSave(text) || _runHintShown == chat.ConversationGeneration || settings?.Invoke() is not { } current
            || AiActiveProfile.Find(current, AiCommandTiers.General).Kind != AiActiveKind.ClaudeCode
            || WikiScopePlanner.Plan(current.Wiki, connectionId, _wikiDirectoryExists) is not null)
        {
            return;
        }

        var names = current.Wiki.Entries.Where(e => !WikiScopePlanner.IsAreaEntry(current.Wiki, e)).Select(e => e.Name).ToList();
        if (names.Count == 0)
        {
            return;
        }

        _runHintShown = chat.ConversationGeneration;
        chat.AddAssistantText(WikiText.F(RunHintNoWikiText, string.Join("」, 「", names)));
    }

    /// <summary>
    /// 명령·튜닝 대화에 이어 말할 때: 실행·저장 요청이면 접속을 읽어, 위키가 켜져 있으면 「새 대화로 보내라」, 등록만 돼 있으면 「칩에서 고르라」 를 한 번 알린다.
    /// </summary>
    private async Task OfferWikiForCommandRunAsync(string? text, CancellationToken ct)
    {
        if (!AsksToRunOrSave(text) || _runHintShown == chat.ConversationGeneration || generalContext is null
            || settings?.Invoke() is not { Wiki.Entries.Count: > 0 } current
            || AiActiveProfile.Find(current, AiCommandTiers.General).Kind != AiActiveKind.ClaudeCode)
        {
            return;
        }

        AiGeneralScope read;
        try
        {
            read = await generalContext(ct).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 안내일 뿐이다: 접속을 읽지 못하면 알리지 않고 그대로 보낸다
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            System.Diagnostics.Trace.TraceWarning("실행 안내: 접속을 읽지 못했다: {0}", ex.Message);
            return;
        }

        var connectionId = WikiScope(read).ConnectionId;
        if (WikiScopePlanner.Plan(current.Wiki, connectionId, _wikiDirectoryExists) is { } plan)
        {
            _runHintShown = chat.ConversationGeneration;
            chat.AddAssistantText(WikiText.F(RunHintCommandText, plan.Run.Name));
            return;
        }

        OfferWikiForRun(text, connectionId);
    }
}
