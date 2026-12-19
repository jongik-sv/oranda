using System.IO;
using System.Text;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Connection;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>AI 채우기 한 번: 업무 SQL 위키 폴더에서 에이전트를 돌려 질문·설명·개념을 받는다.</summary>
public sealed partial class WikiRegisterFlow
{
    /// <summary>
    /// AI 채우기를 시작한다(창 여는 것을 막지 않는다). 채울 수 없으면(<see cref="CanFill"/>) 아무것도 하지 않는다(띠도 비운 채).
    /// 돌려주는 작업은 예외를 내지 않는다. 창을 닫으면(취소) 모델을 건드리지 않는다.
    /// </summary>
    private Task StartFill(WikiRegisterViewModel model, WikiRegisterSource source, SqlWikiArea area, SqlWikiConfig config, ConnectionProfile? profile, bool known, CancellationToken ct)
    {
        if (!CanFill(profile))
        {
            return Task.CompletedTask;
        }

        model.BeginFill();
        return ApplyFillAsync(model, FillAsync(area, config, source, model.Tables, profile, known, ct), ct);
    }

    private static async Task ApplyFillAsync(WikiRegisterViewModel model, Task<WikiFillOutcome> filling, CancellationToken ct)
    {
        SqlFillResult? result;
        try
        {
            result = (await filling.ConfigureAwait(true)).Result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return; // 창을 닫았다: 모델을 건드리지 않는다
        }

        if (!ct.IsCancellationRequested)
        {
            model.ApplyFill(result);
        }
    }

    /// <summary>AI 채우기를 할 수 있다: 실행기가 있고, AI 를 쓸 수 있고(<see cref="WikiAttachFlow.BlockedReason"/>), 접속의 AI 허용이 「끔」 이 아니다.</summary>
    private bool CanFill(ConnectionProfile? profile) =>
        _runner is not null && WikiAttachFlow.BlockedReason(_settings.Current.Ai, "") is null && !WikiAiGate.AccessOff(profile);

    /// <summary>
    /// AI 채우기 한 번(한 건 등록·여러 건 자동 등록이 같이 쓴다). 업무 SQL 위키 폴더(<see cref="SqlWikiArea.SqlFolder"/>)에서 ② index.md 방식·읽기 전용 도구로 돌리고,
    /// 주 위키(팀)는 설정의 위키 항목으로 이미 붙인 있는 폴더일 때만(<see cref="MainWikiFolder"/>) 읽기 폴더(<c>--add-dir</c>)로 더한다.
    /// 값을 가리는 대화(일반 대화·위키와 같은 판단: 운영 접속·가림 설정, 알 수 없는 접속은 가리는 쪽)면 SQL 을 가려 싣고 원본(<paramref name="from"/>)의 제목·설명은 빼며(파일·탭 이름만 준다), 가릴 수 없으면 실행하지 않는다.
    /// 채울 수 없거나(<see cref="CanFill"/>) 답을 읽지 못하면 결과가 null, 실행이 실패하면(시간 초과·실행 오류) 까닭도 든다. <paramref name="ct"/> 취소는 <see cref="OperationCanceledException"/> 로 낸다.
    /// </summary>
    private async Task<WikiFillOutcome> FillAsync(
        SqlWikiArea area, SqlWikiConfig config, WikiRegisterSource source, IReadOnlyList<string> tables, ConnectionProfile? profile, bool known, CancellationToken ct,
        WikiFillRequest? from = null)
    {
        if (!CanFill(profile) || _runner is not { } runner)
        {
            return new WikiFillOutcome(null);
        }

        var mask = MaskApplies(profile, known);
        var sql = mask ? MaskSql(source.Sql, _settings.Current.Ai.MaskComments) : source.Sql;
        if (sql is null)
        {
            return new WikiFillOutcome(null); // 값을 가릴 수 없다: 원래 글을 보내지 않는다
        }

        var main = MainWikiFolder(config.MainWikiFolder);
        var prompt = SqlWikiPrompts.Fill(new SqlFillInput(sql, tables, config.Modules, source.Db, main, source.WikiQuestion, mask || from?.Title is null ? from?.Origin : from.Origin + " · " + from.Title, mask ? null : from?.Note,
            from?.Previous)); // 앞의 질문·설명은 정리할 때 어차피 AI 가 읽는 위키 글이다
        var timeout = TimeSpan.FromSeconds(config.TimeoutSeconds > 0 ? config.TimeoutSeconds : AiWikiSettings.DefaultTimeoutSeconds);
        var request = new WikiRunRequest(area.SqlFolder, WikiMode.Index, prompt, null, timeout, WikiAgentKind.ClaudeCode,
            Profile: WikiToolProfile.ReadOnly, ReadDirectories: main is null ? null : [main], Model: Current.RegisterModel);
        var (answer, error) = await AskAsync(runner, request, ct).ConfigureAwait(true);
        return error is null ? new WikiFillOutcome(SqlFillAnswer.Read(answer, config.Modules)) : new WikiFillOutcome(null, error);
    }

    /// <summary>화면 스레드 밖에서 제한 시간까지 한 번 돌린다. 실행이 실패하면(시간 초과 포함) 까닭을 돌려주고, <paramref name="ct"/> 취소는 예외로 낸다.</summary>
    private static async Task<(string? Answer, string? Error)> AskAsync(IWikiAgentRunner runner, WikiRunRequest request, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(request.Timeout);
        try
        {
            return await Task.Run(() => AnswerAsync(runner, request, timer.Token), timer.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return (null, WikiText.F(RegisterText.TimedOut, (int)request.Timeout.TotalSeconds));
        }
#pragma warning disable CA1031 // 실행기의 어떤 실패든(실행 파일 없음 등) 까닭으로 돌려준다.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// 채우기에 읽기 폴더로 더할 주 위키 폴더: 있는 폴더이고 설정의 위키 항목(사용자가 붙인 위키) 가운데 같은 폴더가 있을 때만.
    /// 손으로 고친 <c>oranda-wiki.json</c> 이 아무 폴더나 AI 에 열지 못하게 한다. 아니면 null(프롬프트에도 적지 않는다).
    /// </summary>
    private string? MainWikiFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return null;
        }

        return Current.Entries.Any(e => WikiNames.SameFolder(e.Folder, folder)) ? folder : null;
    }

    /// <summary>실행기의 마지막 답 글. 오류면 까닭.</summary>
    private static async Task<(string? Answer, string? Error)> AnswerAsync(IWikiAgentRunner runner, WikiRunRequest request, CancellationToken ct)
    {
        var deltas = new StringBuilder();
        await foreach (var e in runner.RunAsync(request, ct).ConfigureAwait(false))
        {
            switch (e)
            {
                case AiError error:
                    return (null, error.Message);
                case AiTextDelta delta:
                    deltas.Append(delta.Text);
                    break;
                case AiFinal final:
                    return (string.IsNullOrEmpty(final.Text) ? deltas.ToString() : final.Text, null);
            }
        }

        return deltas.Length > 0 ? (deltas.ToString(), null) : (null, WikiText.L(RegisterText.NoFinal));
    }

    /// <summary>일반 대화·튜닝과 같은 가림으로 SQL 의 값(설정에 따라 주석도)을 가린다. 가림이 없거나 실패하면 null.</summary>
    private string? MaskSql(string sql, bool maskComments)
    {
        if (_masker is null)
        {
            return null;
        }

        try
        {
            var vault = _masker.CreateVault(sql, maskComments);
            var masked = _masker.Mask(sql, vault);
            return masked.Succeeded ? masked.Text : null;
        }
#pragma warning disable CA1031 // 가림 구현의 어떤 실패든 원래 글을 보내는 쪽으로 이어지면 안 된다.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return null;
        }
    }
}
