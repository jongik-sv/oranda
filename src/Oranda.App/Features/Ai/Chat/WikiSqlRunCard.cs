using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Oranda.App.Features.Localization;

namespace Oranda.App.Features.Ai.Chat;

/// <summary>
/// 위키 답의 조회 SQL 을 새 탭에 열기만 했을 때 대화 창에 남기는 「실행」 카드(사용자 결정 2026-12-11). 단추를 누르면 그 탭에서 「문장 실행」 과 같은 길로 실행한다.
/// 누를 때 탭을 다시 찾는다(카드를 남긴 뒤 탭을 닫았을 수 있다). 모양은 <c>AiChatView.axaml</c> 의 DataTemplate.
/// </summary>
public sealed partial class WikiSqlRunCard : ObservableObject
{
    private readonly Func<CancellationToken, Task<bool?>> _run;

    /// <param name="title">탭 제목(카드 머리에 보인다).</param>
    /// <param name="run">그 탭에서 실행한다. 실행했으면 true, 실행하지 못했으면 false, 탭이 닫혔으면 null.</param>
    public WikiSqlRunCard(string title, Func<CancellationToken, Task<bool?>> run)
    {
        _run = run ?? throw new ArgumentNullException(nameof(run));
        Title = WikiChatText.F(WikiChatText.CardTitle, title);
    }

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

    /// <summary>답이 준 바인드 값 한 줄: 「바인드: FR_DD=20261201, TO_DD=20261210」.</summary>
    public const string BindsUsed = "바인드: {0}";

    /// <summary>값을 받지 못한 바인드 이름 한 줄.</summary>
    public const string BindsMissing = "값이 없는 바인드: {0} — 「바인드 변수」 창에 값을 넣은 뒤 실행하세요.";

    /// <summary>시험이 영어 표를 확인하는 글 전부.</summary>
    public static IReadOnlyList<string> All { get; } = [CardTitle, CardRan, CardNotRun, CardTabClosed, BindsUsed, BindsMissing];

    /// <summary>영어 화면이면 표의 영어로, 아니면(또는 표에 없으면) 그대로.</summary>
    public static string L(string korean) =>
        LiteralTranslator.IsEnglish && LiteralTranslator.Table.TryGetValue(korean, out var english) ? english : korean;

    /// <summary>틀(<c>{0}</c>)을 언어에 맞게 고른 뒤 값을 채운다.</summary>
    public static string F(string template, params object?[] args) => string.Format(CultureInfo.CurrentCulture, L(template), args);
}
