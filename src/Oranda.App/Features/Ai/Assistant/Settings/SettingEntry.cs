using Oranda.Core.Settings;

namespace Oranda.App.Features.Ai.Assistant.Settings;

/// <summary>값의 모양. 값은 <see cref="SettingEntry.Get"/>·<see cref="SettingEntry.Set"/> 에서 Toggle=bool, Integer=int, Number=double, Choice=<see cref="SettingChoice.Value"/>(string), Text=string 이다.</summary>
#pragma warning disable CA1720 // 「Integer」: 값의 모양을 부르는 이름이라 형식 이름과 겹쳐도 그대로 쓴다.
public enum SettingKind
{
    Toggle,
    Integer,
    Number,
    Choice,
    Text,
}
#pragma warning restore CA1720

/// <summary>Now = 바로 바꾸고 「되돌리기」 카드를 보인다. Confirm = 사용자가 「바꾸기」 를 눌러야 바뀐다(설계 3.4).</summary>
public enum SettingGrade
{
    Now,
    Confirm,
}

/// <summary>고르는 값 하나. <paramref name="Value"/> 는 파일·도구에 쓰는 이름, <paramref name="Label"/> 은 설정 창의 한국어 글자, <paramref name="Words"/> 는 사용자가 흔히 하는 말.</summary>
/// <param name="LabelKey">현재 언어로 글자를 찾을 리소스 키(<c>Shell.settings.*</c>). 한국어 글자는 이 키의 값으로 시작한다.</param>
public sealed record SettingChoice(string Value, string Label, IReadOnlyList<string> Words, string? LabelKey = null);

/// <summary>
/// 채팅이 바꿀 수 있는 설정 한 항목(설계 3.4). <see cref="Key"/> 는 <c>settings.json</c> 경로(camelCase)와 같다.
/// 화면에 보이는 값과 파일 값이 다른 항목(화면 글자 배율은 파일에는 배수, 여기서는 퍼센트)은 화면에 보이는 쪽으로 주고받는다.
/// </summary>
/// <param name="Label">설정 창의 한국어 글자(<paramref name="LabelKey"/> 의 한국어 값으로 시작한다).</param>
/// <param name="Tab">설정 창 탭 이름(한국어). 매뉴얼 <c>settings/options.md</c> 의 h3 제목과 같다.</param>
/// <param name="Get">설정에서 지금 값. Nullable 항목은 null 일 수 있다.</param>
/// <param name="Set">검증된 값을 넣은 새 설정. 범위·선택지는 <see cref="SettingValueParser"/> 가 먼저 본다.</param>
/// <param name="Nullable">비움(null)이 뜻이 있는 값이다(글꼴 = 기본, 패널 글자 = 자동).</param>
/// <param name="LabelKey">현재 언어로 <see cref="Label"/> 을 찾을 리소스 키.</param>
/// <param name="TabKey">현재 언어로 <see cref="Tab"/> 을 찾을 리소스 키.</param>
/// <param name="LowerWarningKey">값을 낮추면 지금 있는 기록이 지워지고 설정을 되돌려도 돌아오지 않는 항목의 경고 글 리소스 키. 확인 카드가 새 값이 지금보다 낮을 때 보인다.</param>
/// <param name="AppliesKey">저장해도 바로 쓰이지 않는 항목(다음 실행부터, 재시작 뒤 등)의 안내 글 리소스 키. null 이면 저장하면 바로 쓰인다. 카드와 AI 가 사용자에게 알린다.</param>
/// <param name="Unit">숫자가 쓰는 단위(<c>percent</c>·<c>pt</c>·<c>sec</c>·<c>day</c>·<c>row</c>·<c>count</c>·<c>mb</c>·<c>byte</c>·<c>col</c>). 말한 글의 단위가 이것과 다르면 오류다. null 은 단위 없는 숫자.</param>
public sealed record SettingEntry(
    string Key,
    string Label,
    string Tab,
    SettingKind Kind,
    SettingGrade Grade,
    IReadOnlyList<string> Words,
    Func<AppSettings, object?> Get,
    Func<AppSettings, object?, AppSettings> Set,
    decimal? Min = null,
    decimal? Max = null,
    IReadOnlyList<SettingChoice>? Choices = null,
    bool Nullable = false,
    string? LabelKey = null,
    string? TabKey = null,
    string? LowerWarningKey = null,
    string? Unit = null,
    string? AppliesKey = null)
{
    /// <summary>매뉴얼 안에서 이 항목이 든 절(탭 이름).</summary>
    public string Section => Tab;

    /// <summary>항목을 설명하는 매뉴얼 쪽. 명령 카드와 같은 모양(<c>Section</c>·<c>Page</c>)으로 읽히도록 인스턴스 속성으로 둔다.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "명령 설명과 같은 모양으로 읽는다.")]
    public string Page => "settings/options";
}
