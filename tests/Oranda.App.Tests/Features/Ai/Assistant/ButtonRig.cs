using System.Text.Json.Nodes;
using Avalonia.Controls;
using Oranda.App.Features.Ai.Assistant;
using Oranda.App.Features.Ai.Assistant.Buttons;
using Oranda.App.Shell;
using Oranda.App.Tests.Features.Ai.External.Commands;
using Oranda.App.Tests.Shell.Headless;
using Oranda.Core.Ai.Access;
using Oranda.Core.Ai.Contracts;
using Oranda.Core.Ai.Gate;
using Oranda.Core.Ai.Schemas;
using Oranda.Core.Connection;
using Oranda.Core.Shell;

namespace Oranda.App.Tests.Features.Ai.Assistant;

/// <summary>
/// 단추 도구 시험 장비: 제목에 접속 이름이 든 주 창, 대화 카드 자리, 실제 명령 레지스트리. 도구는 UI 스레드에서 바로 부른다.
/// 데이터 글(<see cref="Data"/>)은 어느 결과에도 나가면 안 된다.
/// </summary>
internal sealed class ButtonRig : IServiceProvider, IDisposable
{
    public const string RunId = "run-buttons";

    /// <summary>시험에 넣는 데이터 글(접속 이름·파일 이름·탭 제목). 모델로 나가는 글에 들면 안 된다.</summary>
    public static readonly string[] Data = ["SCOTT", "ORCL", "EMP_LIST", "DEV-DB"];

    private readonly IDisposable _chat;
    private readonly List<Window> _opened = [];

    public ButtonRig(string title = "Oranda — SCOTT@ORCL")
    {
        Main = new Window { Title = title, Width = 640, Height = 480, Content = Panel };
        Main.Show();
        _chat = CardHost.Attach(RunId, Cards.Add);
        HeadlessHost.Pump(4);
    }

    public CommandFixture Commands { get; } = new();

    public AssistantCardHost CardHost { get; } = new();

    public List<object> Cards { get; } = [];

    public StackPanel Panel { get; } = new() { Spacing = 4 };

    public Window Main { get; }

    /// <summary>소유자 없는 창(떼어 낸 도구 창처럼).</summary>
    public List<Window> Unowned { get; } = [];

    public ScreenWindows Screen => new(() => Main, () => Unowned);

    /// <summary>지금까지 도구가 낸 모든 글(성공·오류). 누출 검사가 본다.</summary>
    public List<string> Outputs { get; } = [];

    public object? GetService(Type type) =>
        type == typeof(AssistantCardHost) ? CardHost
        : type == typeof(ICommandRegistry) ? Commands.Registry
        : type == typeof(IShellText) ? Commands.Text
        : type == typeof(IContextKeys) ? Commands.Keys
        : null;

    /// <summary>글 내용의 단추를 넣는다. 누른 횟수는 <see cref="Clicks"/>.</summary>
    public Button Add(string content, Panel? into = null)
    {
        var button = new Button { Content = content };
        button.Click += (_, _) => Clicks[button] = Clicks.GetValueOrDefault(button) + 1;
        (into ?? Panel).Children.Add(button);
        return button;
    }

    public Dictionary<Button, int> Clicks { get; } = [];

    public int ClicksOf(Button button) => Clicks.GetValueOrDefault(button);

    /// <summary>창을 띄운다: 소유자가 없으면 떠 있는 창, 있으면 그 창의 모달 또는 소유 창.</summary>
    public Window Open(string title, Window? owner, bool modal, params Control[] children)
    {
        var panel = new StackPanel();
        panel.Children.AddRange(children);
        var window = new Window { Title = title, Width = 320, Height = 200, Content = panel };
        if (owner is null)
        {
            window.Show();
            Unowned.Add(window);
        }
        else if (modal)
        {
            _ = window.ShowDialog(owner);
        }
        else
        {
            window.Show(owner);
        }

        _opened.Add(window);
        HeadlessHost.Pump(4);
        return window;
    }

    public ListButtonsHandler ListHandler => new(this) { Screen = Screen, OnUiThread = body => body() };

    public PressButtonHandler PressHandler => new(this) { Screen = Screen, OnUiThread = body => body(), OpenWait = TimeSpan.FromMilliseconds(60) };

    public async Task<AgentToolOutput> List(string? window = null)
    {
        var args = new JsonObject();
        if (window is not null)
        {
            args[AssistantFields.Window] = window;
        }

        return Record(await ListHandler.ExecuteAsync(new AssistantToolInvocation(Session(), args), CancellationToken.None));
    }

    public async Task<AgentToolOutput> Press(string button, string? window = null)
    {
        var args = new JsonObject { [AssistantFields.Button] = button };
        if (window is not null)
        {
            args[AssistantFields.Window] = window;
        }

        var output = Record(await PressHandler.ExecuteAsync(new AssistantToolInvocation(Session(), args), CancellationToken.None));
        HeadlessHost.Pump(4);
        return output;
    }

    private AgentToolOutput Record(AgentToolOutput output)
    {
        Outputs.Add(Text(output));
        return output;
    }

    public static string Text(AgentToolOutput output) =>
        output.IsError ? output.ErrorCode + " " + output.ErrorMessage : output.Result!.ToJsonString();

    public static AgentSession Session() =>
        new(new AgentRunScope(RunId, new ConnectionProfile("SCOTT@ORCL", "scott", "h/s"), new AiContext("SCOTT@ORCL", ConnectionEnvironment.Development, AiAccessLevel.Off)) { Assistant = true });

    /// <summary>목록의 단추 이름.</summary>
    public static List<string> Names(AgentToolOutput output) =>
        [.. output.Result!["buttons"]!.AsArray().Select(b => b!["name"]!.GetValue<string>())];

    public static List<string> WindowNames(AgentToolOutput output) =>
        [.. output.Result!["windows"]!.AsArray().Select(w => w!["name"]!.GetValue<string>())];

    public static string Field(AgentToolOutput output, string name) => output.Result![name]!.GetValue<string>();

    /// <summary>도구가 낸 어느 글에도 데이터 글이 없다.</summary>
    public void AssertNoDataLeft()
    {
        Assert.NotEmpty(Outputs);
        foreach (var text in Outputs)
        {
            foreach (var data in Data)
            {
                Assert.DoesNotContain(data, text, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public void Dispose()
    {
        foreach (var window in Enumerable.Reverse(_opened))
        {
            window.Close();
        }

        foreach (var window in Main.OwnedWindows.ToList())
        {
            window.Close();
        }

        Main.Close();
        _chat.Dispose();
        HeadlessHost.Pump(2);
    }
}
