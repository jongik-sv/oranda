using Oranda.App.Features.Update;
using Oranda.App.Shell;
using Oranda.Core.Shell;

namespace Oranda.App.Features.Help;

/// <summary>
/// 도움말 &gt; 다른 버전 설치…: 이전 버전을 골라 설치하는 창을 연다(이미 열려 있으면 앞으로 가져온다).
/// 창을 열기만 한다: 실제 설치는 창에서 확인을 받은 뒤 닫기 흐름을 지나야 일어난다.
/// </summary>
[OrandaCommand("oranda.help.installVersion", CommandCategory.Help, Placements = ["menu:help/installVersion@895"])]
public sealed class InstallVersionCommandHandler(UpdateService service, ShellController shell) : ICommandHandler
{
    public Task ExecuteAsync(CommandContext context, CancellationToken cancellationToken)
    {
        InstallVersionWindow.ShowFor(service, shell);
        return Task.CompletedTask;
    }
}
