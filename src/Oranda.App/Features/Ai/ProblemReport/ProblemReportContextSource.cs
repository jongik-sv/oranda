using Oranda.App.Features.Execution;
using Oranda.Core.Connection;
using Oranda.Core.Events;
using Oranda.Core.Storage;

namespace Oranda.App.Features.Ai.ProblemReport;

/// <summary>보고서가 접속에서 읽는 것: 지금 접속의 DBMS·환경 라벨(그것만 보고서에 적는다)과 가릴 값(저장한 모든 접속의 사용자·호스트 등).</summary>
/// <param name="Dbms">지금 접속의 DBMS 이름. 접속이 없으면 null.</param>
/// <param name="Environment">지금 접속의 환경 라벨. 접속이 없으면 null.</param>
/// <param name="Secrets">글자 그대로 가릴 값(<see cref="ProblemReportScrubber.SecretsOf"/>).</param>
public sealed record ProblemReportConnection(string? Dbms, string? Environment, IReadOnlyList<string> Secrets, string? Name = null)
{
    public static ProblemReportConnection None { get; } = new(null, null, []);
}

/// <summary>
/// 셸 서비스에서 <see cref="ProblemReportConnection"/> 을 읽는다: 보이는 접속(<see cref="ExecutionState.ShownProfile"/>)과 접속 저장소의 모든 프로필.
/// 저장소를 읽지 못하면 보이는 접속의 값만 가린다(보고서는 그래도 만든다).
/// </summary>
public sealed class ProblemReportContextSource(IServiceProvider services)
{
    public async Task<ProblemReportConnection> ReadAsync(CancellationToken ct)
    {
        var shown = services.GetService(typeof(IEventBus)) is IEventBus bus ? ExecutionState.For(bus).ShownProfile : null;
        var secrets = new List<string>();
        var current = shown;
        if (shown is not null)
        {
            secrets.AddRange(ProblemReportScrubber.SecretsOf(shown));
        }

        if (services.GetService(typeof(IConnectionStore)) is IConnectionStore store)
        {
            try
            {
                var document = await store.LoadAsync(ct).ConfigureAwait(true);
                foreach (var profile in document.Value.Profiles)
                {
                    secrets.AddRange(ProblemReportScrubber.SecretsOf(profile));
                }

                current = shown is null ? null : document.Value.Profiles.FirstOrDefault(p => p.Id == shown.Id) ?? shown;
            }
#pragma warning disable CA1031 // 저장소를 못 읽어도 보고서는 만든다(보이는 접속의 값은 이미 가릴 값에 넣었다).
            catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
            {
                System.Diagnostics.Trace.TraceWarning("문제 보고서: 접속 저장소를 읽지 못했습니다: {0}", ex.Message);
            }
        }

        return new ProblemReportConnection(current?.Dbms.ToString(), current?.Environment.ToString(), secrets, current?.Name);
    }
}
