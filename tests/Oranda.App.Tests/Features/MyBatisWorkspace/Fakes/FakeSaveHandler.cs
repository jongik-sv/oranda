using Oranda.App.Features.MyBatisWorkspace.Hooks;
using Oranda.App.Features.SqlEditor;

namespace Oranda.App.Tests.Features.MyBatisWorkspace.Fakes;

/// <summary><see cref="IMyBatisSaveHandler"/> 가짜: 부른 작업 공간을 남기고 정해 둔 답을 돌려준다.</summary>
internal sealed class FakeSaveHandler : IMyBatisSaveHandler
{
    public List<SqlWorkspaceViewModel> Saved { get; } = [];

    public List<SqlWorkspaceViewModel> ConfirmClosed { get; } = [];

    public bool ConfirmClose { get; set; } = true;

    public Task<bool> SaveAsync(SqlWorkspaceViewModel workspace, CancellationToken ct)
    {
        Saved.Add(workspace);
        return Task.FromResult(true);
    }

    public Task<bool> ConfirmCloseAsync(SqlWorkspaceViewModel workspace, CancellationToken ct)
    {
        ConfirmClosed.Add(workspace);
        return Task.FromResult(ConfirmClose);
    }
}
