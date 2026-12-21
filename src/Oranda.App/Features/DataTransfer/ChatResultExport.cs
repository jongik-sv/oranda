using System;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Chat;
using Oranda.Core.Transfer;

namespace Oranda.App.Features.DataTransfer;

/// <summary>
/// AI 대화의 결과 저장 요청을 내보내기 대화상자로 넘긴다(<see cref="IChatResultExport"/>): 활성 SQL 탭의 결과로, 형식과 대상(이 결과 / 모든 결과)을 골라 둔 채 연다.
/// 저장 위치를 고르고 「내보내기」 를 누르는 것은 사람이다(앱 안 AI 의 저장 카드도 경로는 사람이 저장 대화상자에서 고른다).
/// </summary>
internal sealed class ChatResultExport(IServiceProvider services) : IChatResultExport
{
    private readonly IServiceProvider _services = services ?? throw new ArgumentNullException(nameof(services));

    public int CountResults() => DataTransferCommands.ActiveTabResults(_services).Count;

    public Task<bool> OpenAsync(TransferFormat? format, bool all, CancellationToken ct) => DataTransferCommands.ShowChatExportAsync(_services, format, all, ct);
}
