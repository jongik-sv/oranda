using System.Text.Json.Nodes;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Commands;
using Oranda.App.Features.Ai.Assistant.Open;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Connection;

namespace Oranda.App.Tests.Features.Ai.Assistant.OpenWith;

/// <summary><c>open_with</c> 시험의 바탕: 대화 하나(카드를 받는다)와 그 실행.</summary>
internal sealed class OpenWithRig : IServiceProvider
{
    public const string Run = "run-open";

    public OpenWithRig()
    {
        _attachment = Host.Attach(Run, Cards.Add);
    }

    private readonly IDisposable _attachment;

    public AssistantCardHost Host { get; } = new();

    public List<object> Cards { get; } = [];

    /// <summary>시험이 더 넣는 서비스(형 → 값).</summary>
    public Dictionary<Type, object> Extra { get; } = [];

    public object? GetService(Type serviceType) =>
        serviceType == typeof(AssistantCardHost) ? Host : Extra.GetValueOrDefault(serviceType);

    /// <summary>카드를 받는 대화를 닫는다(카드를 넣지 못하게).</summary>
    public void CloseChat() => _attachment.Dispose();

    public static ConnectionProfile Dev(string name = "dev", AiAccessLevel? level = null, bool? explain = null) =>
        new(name, "scott", "h/s", Environment: ConnectionEnvironment.Development, AiAccess: level, AllowExplainPlan: explain, Id: Guid.NewGuid());

    public static ConnectionProfile Prod(string name = "prod", AiAccessLevel? level = null) =>
        new(name, "scott", "h/p", Environment: ConnectionEnvironment.Production, AiAccess: level, Id: Guid.NewGuid());

    public static AgentSession Session(ConnectionProfile profile, LiteralVault? vault = null, bool masks = false, bool localAi = false) =>
        new(new AgentRunScope(Run, profile, new AiContext(profile.Name, profile.Environment, AiAccessPolicy.Effective(profile), LocalAi: localAi))
        {
            Literals = vault,
            MaskLiteralsRequired = masks,
        });

    public static Task<AgentToolOutput> CallAsync(IOpenWithForm form, AgentSession session, JsonObject args) =>
        new OpenWithHandler([form]).ExecuteAsync(new AssistantToolInvocation(session, args), default).AsTask();

    public static string? Text(AgentToolOutput output, string name) => output.Result?[name]?.GetValue<string>();

    public AssistantCommandCard Card() => Assert.IsType<AssistantCommandCard>(Assert.Single(Cards));
}
