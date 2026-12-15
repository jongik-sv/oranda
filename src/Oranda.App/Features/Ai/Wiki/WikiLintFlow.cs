using System.IO;
using System.Text;
using Oranda.App.Features.Ai.Tuning;
using Oranda.App.Shell.Settings;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Wiki;
using Oranda.Core.Ai.Wiki.Register;
using Oranda.Core.Composition;
using Oranda.Core.Storage;
using Oranda.Language.Ai.Wiki.Register;

namespace Oranda.App.Features.Ai.Wiki;

/// <summary>위키 점검 한 번의 결과.</summary>
/// <param name="Ran">점검을 돌렸다(실행기를 불렀다). 거짓이면 <paramref name="Text"/> 가 돌지 않은 까닭.</param>
/// <param name="Text">대화에 붙일 글: 점검 보고, 실패 까닭 또는 돌지 않은 까닭.</param>
public sealed record WikiLintResult(bool Ran, string Text)
{
    /// <summary>돌렸지만 보고를 받지 못했다(실행 오류·시간 초과).</summary>
    public bool Failed { get; init; }
}

/// <summary>
/// 「위키 점검」(설계 2c Task 5): 접속의 기본 업무(<see cref="AiWikiSettings.AreaFor"/>) SQL 위키 폴더에서 그 위키 항목의 방식으로
/// sql-lint 점검(<see cref="SqlWikiPrompts.Lint"/>)을 읽기 전용 도구로 돌리고 보고 글을 돌려준다. 파일은 고치지 않는다(고치기는 사용자가 따로).
/// AI 차단(<see cref="WikiAttachFlow.BlockedReason"/>)·AI 허용 끔(<see cref="WikiAiGate.AccessOff"/>)·업무 없음·폴더 없음·항목 없음·확인 거절이면 돌지 않는다.
/// 확인 창은 맨 끝에만 띄운다(돌지 않을 점검에 묻지 않는다).
/// </summary>
[OrandaService(typeof(WikiLintFlow))]
public sealed class WikiLintFlow
{
    private readonly SettingsService _settings;
    private readonly IWikiAgentRunner? _runner;
    private readonly IConnectionStore? _connections;
    private readonly IWikiConsentGate? _consent;
    private readonly Func<string, bool> _directoryExists;

    /// <summary>
    /// 실행기가 없으면 점검하지 않는다. 확인 창(<paramref name="consent"/>)이 없으면 확인을 받지 못한 것으로 본다.
    /// 접속 저장소가 없으면 접속을 알 수 없는 쪽(AI 허용 끔이 아님)으로 다룬다(등록과 같다). <paramref name="directoryExists"/> 는 시험용(기본 <see cref="Directory.Exists(string)"/>).
    /// </summary>
    public WikiLintFlow(
        SettingsService settings,
        IWikiAgentRunner? runner = null,
        IConnectionStore? connections = null,
        IWikiConsentGate? consent = null,
        Func<string, bool>? directoryExists = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _runner = runner;
        _connections = connections;
        _consent = consent;
        _directoryExists = directoryExists ?? Directory.Exists;
    }

    /// <summary>조립 시험용: 선택 인자가 컨테이너에서 들어왔는가(실행기·접속 저장소·위키 사용 확인).</summary>
    internal (bool Runner, bool Connections, bool Consent) Wiring => (_runner is not null, _connections is not null, _consent is not null);

    /// <summary>메뉴의 「위키 점검」 을 누를 수 있다: 이 접속의 기본 업무가 있고, 그 SQL 위키 폴더가 있으며, 그 폴더의 위키 항목이 있다.</summary>
    public bool CanRun(AiWikiSettings wiki, Guid? connectionId)
    {
        ArgumentNullException.ThrowIfNull(wiki);
        return Target(wiki, connectionId, out _) is not null;
    }

    /// <summary>
    /// 점검할 곳: 접속에 정해 둔 기본 업무(<see cref="AiWikiSettings.ExplicitAreaFor"/>)와 그 SQL 위키 폴더의 위키 항목(<see cref="WikiAiGate.EntryFor"/>). 없으면 null 과 까닭.
    /// </summary>
    private (SqlWikiArea Area, AiWikiEntry Entry)? Target(AiWikiSettings wiki, Guid? connectionId, out string reason)
    {
        if (wiki.ExplicitAreaFor(connectionId) is not { } area)
        {
            reason = WikiText.L(WikiText.LintNoArea);
            return null;
        }

        if (!_directoryExists(area.SqlFolder))
        {
            reason = WikiText.F(WikiText.LintNoFolder, area.SqlFolder);
            return null;
        }

        if (WikiAiGate.EntryFor(wiki, area) is not { } entry)
        {
            reason = WikiText.L(WikiText.LintNoEntry);
            return null;
        }

        reason = string.Empty;
        return (area, entry);
    }

    /// <summary>
    /// 점검 한 번. 돌지 않으면 <see cref="WikiLintResult.Ran"/> 거짓과 까닭, 돌렸으면 보고 글(실패면 <see cref="WikiLintResult.Failed"/> 와 까닭).
    /// <paramref name="ct"/> 취소(대화 창의 「멈춤」)는 <see cref="OperationCanceledException"/> 로 낸다. 다른 예외는 내지 않는다.
    /// </summary>
    public async Task<WikiLintResult> RunAsync(Guid? connectionId, CancellationToken ct)
    {
        var ai = _settings.Current.Ai;
        if (WikiAttachFlow.BlockedReason(ai, "") is { } blocked)
        {
            return new WikiLintResult(false, blocked);
        }

        var (profile, _) = await WikiAiGate.ProfileAsync(_connections, connectionId, ct).ConfigureAwait(true);
        if (WikiAiGate.AccessOff(profile))
        {
            return new WikiLintResult(false, WikiText.L(WikiText.LintAccessOff));
        }

        if (Target(ai.Wiki, connectionId, out var reason) is not var (area, entry))
        {
            return new WikiLintResult(false, reason);
        }

        if (_runner is not { } runner)
        {
            return new WikiLintResult(false, WikiText.L(WikiText.LintNoRunner));
        }

        if (!await ConsentAsync(entry, ct).ConfigureAwait(true))
        {
            return new WikiLintResult(false, WikiText.L(WikiText.LintConsentRefused));
        }

        var seconds = ai.Wiki.TimeoutSeconds > 0 ? ai.Wiki.TimeoutSeconds : AiWikiSettings.DefaultTimeoutSeconds;
        var timeout = TimeSpan.FromSeconds(seconds);
        var request = new WikiRunRequest(area.SqlFolder, entry.Mode, SqlWikiPrompts.Lint(entry.Mode), null, timeout, entry.Agent, Profile: WikiToolProfile.ReadOnly);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);
        try
        {
            var (answer, error) = await Task.Run(() => AnswerAsync(runner, request, timer.Token), timer.Token).ConfigureAwait(true);
            if (error is not null)
            {
                return new WikiLintResult(true, WikiText.F(WikiText.LintFailed, error)) { Failed = true };
            }

            return string.IsNullOrWhiteSpace(answer)
                ? new WikiLintResult(true, WikiText.L(WikiText.LintEmpty)) { Failed = true }
                : new WikiLintResult(true, answer);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new WikiLintResult(true, WikiText.F(WikiText.TimeoutStopped, WikiText.Timeout(seconds))) { Failed = true };
        }
#pragma warning disable CA1031 // 실행 오류는 대화에 까닭으로 보인다(메뉴 처리 밖으로 내지 않는다).
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return new WikiLintResult(true, WikiText.F(WikiText.LintFailed, ex.Message)) { Failed = true };
        }
    }

    /// <summary>위키 사용 확인(채팅의 위키 실행·등록과 같은 <see cref="IWikiConsentGate"/>). 확인 창이 없거나 거절·실패면 false.</summary>
    private async Task<bool> ConsentAsync(AiWikiEntry entry, CancellationToken ct)
    {
        if (_consent is null)
        {
            return false;
        }

        try
        {
            return await _consent.EnsureConsentAsync(entry, ct).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return false; // 확인을 저장하지 못했다: 받지 못한 것으로 본다
        }
    }

    /// <summary>실행기의 마지막 답 글과 오류 까닭(오류가 아니면 null).</summary>
    private static async Task<(string? Answer, string? Error)> AnswerAsync(IWikiAgentRunner runner, WikiRunRequest request, CancellationToken ct)
    {
        var deltas = new StringBuilder();
        await foreach (var e in runner.RunAsync(request, ct).ConfigureAwait(false))
        {
            switch (e)
            {
                case AiError error:
                    return (null, Oranda.App.Features.Ai.Chat.AiErrorText.Describe(error));
                case AiTextDelta delta:
                    deltas.Append(delta.Text);
                    break;
                case AiFinal final:
                    return (string.IsNullOrEmpty(final.Text) ? deltas.ToString() : final.Text, null);
            }
        }

        return (deltas.ToString(), null);
    }
}
