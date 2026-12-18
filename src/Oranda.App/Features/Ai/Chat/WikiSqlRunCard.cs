using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 위키 답의 조회 SQL 을 새 탭에 열었을 때 대화 창에 남기는 카드(사용자 결정 2026-12-11). 「실행」 을 누르면 그 탭에서 「문장 실행」 과 같은 길로 실행하고,
/// 「위키에 등록」 을 누르면 그 탭을 활성으로 만들어 「위키에 등록…」 을 연다(2c 작업 6: 질문이 미리 찬다). 탭이 닫히면 「위키에 등록」 은 꺼진다.
/// 누를 때 탭을 다시 찾는다(카드를 남긴 뒤 탭을 닫았을 수 있다). 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
public sealed partial class WikiSqlRunCard : ObservableObject
{
    private readonly Func<CancellationToken, Task<bool?>> _run;
    private readonly Func<CancellationToken, Task<bool?>>? _register;

    /// <param name="title">탭 제목(카드 머리에 보인다).</param>
    /// <param name="run">그 탭에서 실행한다. 실행했으면 true, 실행하지 못했으면 false, 탭이 닫혔으면 null.</param>
    /// <param name="register">그 탭에서 「위키에 등록…」 을 연다. 열었으면 true, 열 수 없으면 false, 탭이 닫혔으면 null. 없으면 단추를 보이지 않는다.</param>
    public WikiSqlRunCard(string title, Func<CancellationToken, Task<bool?>> run, Func<CancellationToken, Task<bool?>>? register = null)
    {
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _register = register;
        Title = WikiChatText.F(WikiChatText.CardTitle, title);
    }

    /// <summary>「위키에 등록」 단추를 보이는가.</summary>
    public bool HasRegister => _register is not null;

    /// <summary>탭이 아직 열려 있는가(닫히면 「위키에 등록」 을 끈다).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RegisterCommand))]
    private bool _tabOpen = true;

    /// <summary>탭이 닫혔다: 「위키에 등록」 을 끈다.</summary>
    public void MarkTabClosed() => TabOpen = false;

    /// <summary>카드 머리 한 줄: 「새 탭 「제목」 의 SQL」.</summary>
    public string Title { get; }

    /// <summary>단추를 누른 뒤의 알림. 없으면 빈 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _status = string.Empty;

    public bool HasStatus => Status.Length > 0;

    [RelayCommand]
    private async Task RunAsync(CancellationToken ct)
    {
        Status = await _run(ct).ConfigureAwait(true) switch
        {
            true => WikiChatText.L(WikiChatText.CardRan),
            false => WikiChatText.L(WikiChatText.CardNotRun),
            null => WikiChatText.L(WikiChatText.CardTabClosed),
        };
    }

    private bool CanRegister() => _register is not null && TabOpen;

    [RelayCommand(CanExecute = nameof(CanRegister))]
    private async Task RegisterAsync(CancellationToken ct)
    {
        switch (await _register!(ct).ConfigureAwait(true))
        {
            case null:
                TabOpen = false;
                Status = WikiChatText.L(WikiChatText.CardRegisterTabClosed);
                break;
            case false:
                Status = WikiChatText.L(WikiChatText.CardRegisterFailed); // 취소·예외·등록 흐름 없음: 아무 말 없이 끝나지 않게
                break;
            case true:
                Status = string.Empty; // 열었다(앞의 실패 알림을 지운다)
                break;
        }
    }
}

/// <summary>
/// 위키 새 탭 카드·값이 들어가는 안내 글. 바인딩으로 보이거나 값이 섞여 문구 표의 글과 같지 않으므로 <see cref="LiteralTranslator"/> 가 바꾸지 않는다:
/// 영어 화면이면 만들 때 문구 표(literals-en.json)의 영어를 쓴다. 값이 들어가는 글은 <c>{0}</c> 자리가 있는 틀을 표에 둔다.
/// </summary>
public static class WikiChatText
{
    public const string CardTitle = "새 탭 「{0}」 의 SQL";
    public const string CardRan = "실행했습니다. 결과는 그 탭에서 보세요.";
    public const string CardNotRun = "실행하지 않았습니다(취소했거나 바인드 값이 모자라거나 실행할 수 없습니다). 그 탭의 메시지를 보세요.";
    public const string CardTabClosed = "탭이 닫혀 실행할 수 없습니다.";

    /// <summary>「위키에 등록」 을 눌렀는데 탭이 닫혔다.</summary>
    public const string CardRegisterTabClosed = "탭이 닫혀 위키에 등록할 수 없습니다.";

    /// <summary>「위키에 등록」 을 눌렀는데 등록 창을 열지 못했다(등록 흐름이 없거나 실패).</summary>
    public const string CardRegisterFailed = "등록 창을 열 수 없습니다";

    /// <summary>답이 준 바인드 값 한 줄: 「바인드: FR_DD=20261201, TO_DD=20261210」.</summary>
    public const string BindsUsed = "바인드: {0}";

    /// <summary>값을 받지 못한 바인드 이름 한 줄.</summary>
    public const string BindsMissing = "값이 없는 바인드: {0} — 「바인드 변수」 창에 값을 넣은 뒤 실행하세요.";

    /// <summary>직전 위키 탭의 바인드를 바꿨다(설계 결정 13): {0} = 탭 제목, {1} = 「이름=값, …」.</summary>
    public const string LastTabBindsChanged = "직전 탭 「{0}」 의 바인드를 바꿨습니다: {1}";

    /// <summary>바인드 값이 왔지만 직전 위키 탭 글에 그 이름이 없거나 형식에 맞지 않는다.</summary>
    public const string LastTabNoMatchingBinds = "직전 탭 「{0}」 에 맞는 바인드가 없어 값을 넣지 않았습니다: {1}";

    /// <summary>직전 위키 탭이 닫혔다.</summary>
    public const string LastTabClosed = "직전 탭 「{0}」 이 닫혀 바인드 값을 넣지 못했습니다: {1}";

    /// <summary>이 대화에서 위키가 연 탭이 없다.</summary>
    public const string NoLastTab = "위키가 연 탭이 없어 바인드 값을 넣지 못했습니다: {0}";

    /// <summary>직전 위키 탭을 실행했다.</summary>
    public const string LastTabRan = "직전 탭 「{0}」 을 실행했습니다.";

    /// <summary>직전 위키 탭을 실행하려 했지만 멈췄다.</summary>
    public const string LastTabRunStopped = "직전 탭 「{0}」 을 실행하지 못했습니다(취소했거나 바인드 값이 모자라거나 실행할 수 없습니다). 그 탭의 메시지를 보세요.";

    /// <summary>답의 SQL 이 직전 위키 탭과 같고 바인드 값도 없다.</summary>
    public const string LastTabSameSql = "직전 탭 「{0}」 과 같은 SQL 이라 새 탭을 열지 않았습니다.";

    /// <summary>프롬프트에 실은 편집기 탭은 그대로 두고 새 탭에 열었다.</summary>
    public const string BasedOn = "「{0}」 탭의 SQL 은 그대로 두고 새 탭에 열었습니다.";

    /// <summary>가린 대화: 답의 SQL 에 이 대화가 만들지 않은 자리표시가 있어 그대로 두었다({0} = 자리표시들, 사용자 문제 제보 2026-12-11).</summary>
    public const string UnknownPlaceholders = "답의 SQL 에 모르는 자리표시 {0} 가 있어 그대로 두었습니다. 탭에서 알맞은 값으로 바꾸세요.";

    /// <summary>가린 대화: 답의 SQL 의 자리표시를 되돌리지 못해 받은 그대로 넣었다.</summary>
    public const string RestoreFailed = "답의 SQL 의 자리표시를 원래 값으로 되돌리지 못해 받은 그대로 넣었습니다. 탭에서 값을 확인하세요.";

    /// <summary>「앱 명령으로 다시 보내기」 카드 머리(사용자 결정 2026-12-18).</summary>
    public const string AppResendTitle = "창 열기·설정 바꾸기 같은 앱에 대한 부탁이었다면 앱 명령으로 다시 보낼 수 있습니다.";

    /// <summary>「앱 명령으로 다시 보내기」 단추.</summary>
    public const string AppResendButton = "앱 명령으로 다시 보내기";

    /// <summary>다른 답을 기다리는 중에 눌렀다.</summary>
    public const string AppResendBusy = "다른 답을 기다리는 중입니다. 끝난 뒤 다시 누르세요.";

    /// <summary>새 대화로 바뀐 뒤에 눌렀다.</summary>
    public const string AppResendStale = "대화가 바뀌어 다시 보낼 수 없습니다. 입력칸에 다시 적어 보내세요.";

    /// <summary>시험이 영어 표를 확인하는 글 전부.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        CardTitle, CardRan, CardNotRun, CardTabClosed, CardRegisterTabClosed, CardRegisterFailed, BindsUsed, BindsMissing,
        LastTabBindsChanged, LastTabNoMatchingBinds, LastTabClosed, NoLastTab, LastTabRan, LastTabRunStopped, LastTabSameSql, BasedOn,
        UnknownPlaceholders, RestoreFailed, AppResendTitle, AppResendButton, AppResendBusy, AppResendStale,
    ];

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}
