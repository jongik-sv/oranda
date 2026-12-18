using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Shell.Docking;
using Oranda.Core.Shell;

namespace Oranda.App.Shell;

/// <summary>
/// 메뉴(막대·시스템 메뉴·툴바·오른쪽 클릭)와 외부 연결(orandactl·MCP)이 쓰는 레지스트리: 명령은 사용자가 앞에서 보고 있는 것에만 쓴다.
/// <para>
/// 처리기는 대상을 앱이 기억하는 값(활성 SQL 탭·마지막으로 포커스를 받은 그리드·열린 모니터)에서 고르므로, 그대로 두면 PL/SQL 탭이나 다른 화면 뒤에 가려진 것에 쓴다.
/// 어느 명령이 무엇을 대상으로 삼는지는 <see cref="AssistantVisibleDocument"/> 의 표 하나가 안다. 여기서는 그 표로
/// 앞에 있는 것에 쓸 수 없으면 쓸 수 없다고 하고(<see cref="CanExecute"/> 거짓, 까닭은 <see cref="WhyNot"/>),
/// 쓸 수 있으면 활성 조건을 앞에 있는 것으로 보고(<see cref="AssistantVisibleDocument.FrontKeys"/>) 실행 바로 전에 처리기의 대상을 앞에 있는 것으로 맞춘다.
/// 앞으로 가져오거나 도구 창을 여는 일은 하지 않는다(그것은 앱 안 대화만 한다).
/// </para>
/// 단축키(<see cref="Keymaps.KeyDispatcher"/>)와 화면 안 단추(<see cref="ShellCommandRunner"/>)는 포커스가 있는 화면에 쓰므로 감싸지 않은 레지스트리를 쓴다. UI 스레드에서 부른다.
/// </summary>
/// <param name="inner">실제 레지스트리.</param>
/// <param name="docking">앞에 있는 문서를 아는 도킹.</param>
/// <param name="named">까닭에 탭을 제목으로 적는다(메뉴 툴팁). 아니면 종류로 적는다(밖으로 나가는 글에는 탭 이름을 싣지 않는다).</param>
internal sealed class FrontCommandRegistry(ICommandRegistry inner, DockWorkspace docking, bool named) : ICommandRegistry
{
    public ICommandRegistry Inner => inner;

    public IReadOnlyList<CommandDefinition> Commands => inner.Commands;

    public event EventHandler? CommandsChanged
    {
        add => inner.CommandsChanged += value;
        remove => inner.CommandsChanged -= value;
    }

    public CommandDefinition? Find(string idOrAlias) => inner.Find(idOrAlias);

    public IDisposable Register(CommandDefinition definition, ICommandHandler handler) => inner.Register(definition, handler);

    /// <summary>앞에 있는 것에 이 명령을 쓸 수 없는 까닭(화면 언어). 쓸 수 있거나, 문서와 상관없는 명령이거나, 모르는 명령이면 null.</summary>
    public string? WhyNot(string idOrAlias) => inner.Find(idOrAlias) is { } command ? WhyNot(command) : null;

    /// <inheritdoc cref="WhyNot(string)"/>
    public string? WhyNot(CommandDefinition command) => AssistantVisibleDocument.WhyNotInFront(command, docking, named);

    /// <summary>외부 연결의 거절에 실을 같은 까닭: 화면 언어와 상관없이 영어이고 탭 이름이 없다(<see cref="FrontRefusal"/>). 쓸 수 있거나 문서와 상관없는 명령이면 null.</summary>
    public FrontRefusal? WhyNotForAgent(CommandDefinition command) => AssistantVisibleDocument.WhyNotInFrontForAgent(command, docking);

    public bool CanExecute(string idOrAlias, IContextKeys keys) =>
        inner.Find(idOrAlias) is { } command && WhyNot(command) is null && inner.CanExecute(command.Id, KeysFor(command, keys));

    public Task<bool> ExecuteAsync(string idOrAlias, IContextKeys keys, object? parameter = null, CancellationToken cancellationToken = default)
    {
        // 메뉴는 열린 뒤 앞에 있는 문서가 바뀌어도 옛 활성 상태로 누를 수 있다: 실행할 때 다시 본다.
        if (inner.Find(idOrAlias) is not { } command || WhyNot(command) is not null)
        {
            return Task.FromResult(false);
        }

        AssistantVisibleDocument.AlignInFront(command, docking);
        return inner.ExecuteAsync(command.Id, KeysFor(command, keys), parameter, cancellationToken);
    }

    /// <summary>이 명령의 활성 조건을 볼 문맥 키: 앞에 있는 문서에 쓰는 명령이면 그 문서·결과로 답하는 키, 아니면 <paramref name="keys"/> 그대로(메뉴의 회색 까닭 툴팁도 이 키로 본다).</summary>
    public IContextKeys KeysFor(string idOrAlias, IContextKeys keys) => inner.Find(idOrAlias) is { } command ? KeysFor(command, keys) : keys;

    private IContextKeys KeysFor(CommandDefinition command, IContextKeys keys) =>
        AssistantVisibleDocument.TargetsDocument(command) ? AssistantVisibleDocument.FrontKeys(keys, docking) : keys;
}
