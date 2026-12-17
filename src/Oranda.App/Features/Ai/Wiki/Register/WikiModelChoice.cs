using CommunityToolkit.Mvvm.ComponentModel;
using Oranda.App.Features.Ai.Settings;
using Oranda.Core.Ai;

namespace Oranda.App.Features.Ai.Wiki.Register;

/// <summary>
/// 쿼리 등록에 쓸 모델 고르기(사용자 요청 2026-12-17): 목록에서 고르거나 이름을 직접 적는다. 비우면 설정의 AI 모델을 쓴다.
/// 자동 등록 창·등록 창·「내 위키 쿼리」 가 같은 값(<c>AiWikiSettings.RegisterModel</c>)을 보고, AI 를 돌리기 직전에 저장한다.
/// </summary>
public sealed partial class WikiModelChoice : ObservableObject
{
    private readonly Func<string?, CancellationToken, Task>? _save;

    /// <param name="current">저장된 모델. 없으면 null.</param>
    /// <param name="main">설정의 AI 모델(비웠을 때 쓰는 것). 없으면 null.</param>
    /// <param name="save">고른 모델을 저장한다(null = 설정의 모델).</param>
    public WikiModelChoice(string? current, string? main, Func<string?, CancellationToken, Task>? save = null)
    {
        _save = save;
        var saved = AiModelName.Clean(current);
        _text = saved ?? "";
        var name = AiModelName.Clean(main);
        Placeholder = name is null ? WikiText.L(MainModel) : WikiText.F(MainModelNamed, name);
        Models = saved is null || AiModelSettingsPage.KnownModels.Contains(saved, StringComparer.OrdinalIgnoreCase)
            ? AiModelSettingsPage.KnownModels
            : [.. AiModelSettingsPage.KnownModels, saved];
    }

    internal const string MainModel = "설정의 AI 모델";
    internal const string MainModelNamed = "설정의 모델 ({0})";
    internal const string BadName = "모델 이름에는 영문자·숫자와 . _ : / [ ] @ - 만 쓸 수 있습니다";

    /// <summary>목록에 보일 모델(직접 적을 수도 있다).</summary>
    public IReadOnlyList<string> Models { get; }

    /// <summary>비웠을 때 보이는 글: 설정의 모델.</summary>
    public string Placeholder { get; }

    /// <summary>적거나 고른 글.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid), nameof(Error), nameof(HasError))]
    private string? _text;

    /// <summary>쓸 모델. 비웠거나 쓸 수 없는 이름이면 null(설정의 모델).</summary>
    public string? Value => AiModelName.Clean(Text);

    public bool IsValid => string.IsNullOrWhiteSpace(Text) || Value is not null;

    public string Error => IsValid ? "" : WikiText.L(BadName);

    public bool HasError => !IsValid;

    /// <summary>
    /// 지금 보이는 모델을 저장한다. 쓸 수 없는 이름이면 저장하지 않는다. 이 창에서 바꾸지 않았어도 저장한다:
    /// 그 사이 다른 창이 모델을 바꿨으면 보이는 것과 다른 모델로 돌게 된다.
    /// </summary>
    public Task SaveAsync(CancellationToken ct) => IsValid && _save is not null ? _save(Value, ct) : Task.CompletedTask;
}
